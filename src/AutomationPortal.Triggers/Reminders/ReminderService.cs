using System.Globalization;
using AutomationPortal.Core;

namespace AutomationPortal.Triggers;

/// <summary>
/// Reminders: stores them with Core's persistence, shows a notification when one is due and optionally runs a shortcut.
/// A reminder that came due while the PC was off or asleep fires once when Automation Portal starts, marked "(missed)". Its shortcut only
/// runs up to an hour late.
/// Give this to <c>AutomationPortalServices.Reminders</c> so the Remind Me actions use it.
/// </summary>
public sealed class ReminderService : IReminderService, IDisposable
{
    /// <summary>A reminder this much later than planned counts as missed.</summary>
    public static readonly TimeSpan MissedAfter = TimeSpan.FromMinutes(2);

    /// <summary>
    /// A shortcut is never run later than this after its reminder was due, whether the library was away or the app closed: "shut down the PC"
    /// is a bad surprise a week later. The reminder is still shown.
    /// </summary>
    public static readonly TimeSpan RunWithin = TimeSpan.FromHours(1);

    /// <summary>How soon a reminder that waits for the library is looked at again.</summary>
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromMinutes(1);

    private readonly AutomationPortalServices _services;
    private readonly IReminderService _store;
    private readonly Func<DateTimeOffset> _clock;
    private bool _started, _disposed;

    /// <param name="store">Where reminders live. Pass <c>new ReminderStore(paths)</c> (Core's file-backed store).</param>
    public ReminderService(AutomationPortalServices services, IReminderService store, Func<DateTimeOffset>? clock = null)
    {
        _services = services;
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>Raised after a due reminder was shown (and its shortcut started). For refreshing lists; don't show another notification.</summary>
    public event EventHandler<Reminder>? Due;
    /// <summary>Raised when the notification for a reminder was shown. The flag says whether it was missed.</summary>
    public event EventHandler<(Reminder Reminder, bool Missed)>? Fired;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _store.Due += OnStoreDue;
        (_store as ReminderStore)?.Start();
    }

    public Reminder Schedule(Reminder reminder) => _store.Schedule(reminder);
    public bool Cancel(Guid id) => _store.Cancel(id);
    public IReadOnlyList<Reminder> List() => _store.List();

    private void OnStoreDue(object? sender, Reminder reminder)
    {
        try { Handle(reminder); }
        catch (Exception ex) { TriggerLog.Write("Reminder failed: " + ex.Message); }
    }

    internal void Handle(Reminder reminder)
    {
        var due = reminder.FirstDue ?? reminder.When;
        var late = _clock() - due;
        var missed = late > MissedAfter;
        var tooLate = late > RunWithin;
        var title = string.IsNullOrWhiteSpace(reminder.Title) ? Strings.Get("ReminderService_DefaultTitle") : reminder.Title;
        var body = reminder.Body ?? "";
        if (!tooLate && Waits(reminder, due) is { } reason)
        {
            if (reminder.FirstDue is not null) return;   // said the first time
            Show(title, (body.Length > 0 ? body + "\n" : "") + reason, reminder);
            Fired?.Invoke(this, (reminder, false));
            Due?.Invoke(this, reminder);
            return;
        }
        if (missed)
        {
            title = Strings.Format("ReminderService_MissedTitle", title);
            body = (body.Length > 0 ? body + "\n" : "") + Strings.Format("ReminderService_WasDue", due.LocalDateTime.ToString("f", CultureInfo.CurrentCulture));
        }

        Guid? shortcutId = reminder.ShortcutIdToRun;
        if (shortcutId is { } id)
        {
            var shortcut = _services.Library.GetById(id);
            // A newer version may have put limits on it that this one doesn't know, as with automations: say so instead of running it.
            var why = reminder.SchemaVersion > Reminder.CurrentSchemaVersion ? Strings.Get("ReminderService_NewerNotRun")
                : tooLate ? Strings.Get("ReminderService_TooLate")
                // While the library folder is missing nothing can be said about the shortcut itself.
                : shortcut is null ? _services.Library.WhyReadOnly(LibraryChange.Shortcuts) ?? Strings.Get("ReminderService_ShortcutDeleted") : null;
            if (why is not null)
            {
                body = (body.Length > 0 ? body + "\n" : "") + why;
                shortcutId = null;
                RecordNotRun(id, shortcut?.Name ?? title, why);
            }
        }

        Show(title, body, reminder);

        if (shortcutId is { } run)
        {
            _ = Task.Run(async () =>
            {
                try { await _services.Runner.RunAsync(run, ContentValue.Text(reminder.Title ?? ""), new RunOptions { Source = RunSource.Reminder }); }
                catch (Exception ex) { TriggerLog.Write("Reminder shortcut failed: " + ex.Message); }
            });
        }

        Fired?.Invoke(this, (reminder, missed));
        Due?.Invoke(this, reminder);
    }

    private void Show(string title, string body, Reminder reminder)
    {
        try { _services.Notifications.Show(title, body, null, null, silent: !reminder.Sound); }
        catch (Exception ex) { TriggerLog.Write("Couldn't show a reminder: " + ex.Message); }
    }

    /// <summary>
    /// While the library can't be used it isn't known whether the shortcut is still there: the reminder is saved again for later, so it isn't
    /// used up, for at most <see cref="RunWithin"/>. Returns what to tell; null when it doesn't have to wait, or can't be saved (then it is reported as not run).
    /// </summary>
    private string? Waits(Reminder reminder, DateTimeOffset due)
    {
        if (reminder.ShortcutIdToRun is not { } id || reminder.SchemaVersion > Reminder.CurrentSchemaVersion || _services.Library.GetById(id) is not null) return null;
        if (_services.Library.WhyReadOnly(LibraryChange.Shortcuts) is not { } why) return null;
        var later = AutomationPortalJson.Clone(reminder);
        later.FirstDue = due;
        // Never before it was due, also when the clock was put back meanwhile: it would run early.
        later.When = (_clock() > due ? _clock() : due) + LookAgainAfter;
        try { _store.Schedule(later); }
        catch (Exception ex) { TriggerLog.Write("Couldn't keep a reminder for later: " + ex.Message); return null; }
        return why + " " + Strings.Get("ReminderService_WaitsForLibrary");
    }

    /// <summary>Leaves a line in Run History for a shortcut that a reminder should have run and didn't.</summary>
    private void RecordNotRun(Guid shortcutId, string name, string why)
    {
        try
        {
            _services.HistoryOrNull?.Add(new RunRecord
            {
                RunId = Guid.NewGuid().ToString("N"), ShortcutId = shortcutId, ShortcutName = name, Source = RunSource.Reminder,
                Started = _clock(), Status = RunStatus.Failed, ErrorMessage = why,
            });
        }
        catch (Exception ex) { TriggerLog.Write("Couldn't add a reminder to the history: " + ex.Message); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.Due -= OnStoreDue;
        (_store as IDisposable)?.Dispose();
    }
}
