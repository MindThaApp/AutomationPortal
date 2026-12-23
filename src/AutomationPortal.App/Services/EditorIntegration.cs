using System.Windows;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Integration;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Shell;
using AutomationPortal.Core;
using AutomationPortal.Editor;

namespace AutomationPortal.App.Services;

/// <summary>Opens the real shortcut editor (AutomationPortal.Editor) and its icon picker.</summary>
public sealed class EditorLauncher : IShortcutEditorLauncher
{
    private readonly AppHost _host;
    private EditorContext? _context;

    public EditorLauncher(AppHost host) { _host = host; }

    private EditorContext Context => _context ??= new EditorContext(_host.Services, _host.Actions, new EditorHost(_host));

    private static Window? ActiveWindow() =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);

    public void Open(Guid shortcutId)
    {
        if (!SaysReadOnly(shortcutId)) ShortcutEditor.Open(shortcutId, Context, _host.MainWindowOwner());
    }

    /// <summary>A shortcut from a newer version can't be saved here, so the editor isn't opened for it: the reason shows instead.</summary>
    private bool SaysReadOnly(Guid shortcutId)
    {
        if (_host.Library.GetById(shortcutId) is not { } s || JsonShortcutLibrary.WhyReadOnly(s) is not { } why) return false;
        _ = Prompts.MessageAsync(ActiveWindow(), s.Name, why);
        return true;
    }

    public bool OpenAtStep(Guid shortcutId, string? stepUid)
    {
        if (SaysReadOnly(shortcutId)) return false;
        ShortcutEditor.OpenAtStep(shortcutId, stepUid, Context, out var found, _host.MainWindowOwner());
        return found;
    }

    public void OpenNew(Guid? folderId, EditorOpenOptions? options = null, string? name = null) => OpenNewWindow(folderId, options, name);

    /// <summary>
    /// Opens a new, unsaved shortcut and returns its editor window. Every "new shortcut" path (the New button, the palette, the
    /// gallery's Create, Quick Run, Record, ap new) comes through here. Null when the plan has no room: the upgrade window shows instead.
    /// </summary>
    public Window? OpenNewWindow(Guid? folderId, EditorOpenOptions? options = null, string? wantedName = null)
    {
        // Nothing made there could be saved: say why before the person starts.
        if (_host.Library.WhyReadOnly(LibraryChange.Shortcuts) is { } why)
        {
            _ = Prompts.MessageAsync(ActiveWindow(), Strings.Get("EditorIntegration_NewShortcut"), why);
            return null;
        }
        if (!_host.AllowNewShortcut(ActiveWindow())) return null;
        var library = _host.Library;
        var name = NameClash.Unique(string.IsNullOrWhiteSpace(wantedName) ? Strings.Get("EditorIntegration_NewShortcut") : wantedName, n => library.IsNameTaken(n));
        var order = library.All.Count == 0 ? 0 : library.All.Max(s => s.SortOrder) + 1;
        return ShortcutEditor.Open(new Shortcut { Name = name, FolderId = folderId, SortOrder = order }, Context, _host.MainWindowOwner(), options);
    }

    /// <summary>Opens an AI-suggested fix as a new unsaved draft; the original shortcut is never changed.</summary>
    public Window? OpenSuggestedFix(Shortcut original, AiDraftResult fix) => ShortcutEditor.OpenSuggestedFix(original, fix, Context, _host.MainWindowOwner());

    public Task<IconChoice?> PickIconAsync(Window owner, string icon, string color)
    {
        var pick = IconPickerDialog.Show(owner, icon, color);
        return Task.FromResult(pick is { } p ? new IconChoice(p.Icon, p.Color) : null);
    }
}

/// <summary>What the editor needs from the app around it.</summary>
public sealed class EditorHost : IEditorHost
{
    private readonly AppHost _host;

    public EditorHost(AppHost host) { _host = host; }

    private static Window? ActiveWindow() =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);

    public IReadOnlyList<AutomationSummary> GetAutomationsFor(Guid shortcutId) =>
        _host.Library.Automations.Where(a => a.ShortcutId == shortcutId).OrderBy(a => a.CreatedAt)
            .Select(a =>
            {
                var model = AutomationSentence.Build(a, _host.Triggers, _host.Conditions, _host.Library);
                var sentence = string.Concat(model.Parts.TakeWhile(p => p.Kind != SentencePartKind.Plain || !p.Text.Contains('→')).Select(p => p.Text)).Trim();
                if (model.ConditionsText.Length > 0) sentence += ". " + model.ConditionsText;
                var nextRun = a.Enabled ? NextRunText.For(a.Trigger.TriggerId, a.Trigger.Parameters, DateTime.Now) : null;
                return new AutomationSummary(a.Id, sentence, a.Enabled, nextRun);
            }).ToList();

    public void AddTrigger(Guid shortcutId) => _ = AutomationWizardWindow.ShowAsync(_host, ActiveWindow(), shortcutId);

    public void EditAutomation(Guid id)
    {
        if (_host.Library.Automations.FirstOrDefault(a => a.Id == id) is { } automation)
            _ = AutomationWizardWindow.ShowAsync(_host, ActiveWindow(), null, automation);
    }

    public void AddToDesktop(Shortcut shortcut) => Shell(() => _host.Shell.AddToDesktop(shortcut), Strings.Get("EditorIntegration_CouldntAddToDesktop"));
    public void AddToStartMenu(Shortcut shortcut) => Shell(() => _host.Shell.AddToStartMenu(shortcut), Strings.Get("EditorIntegration_CouldntAddToStartMenu"));

    private async void Shell(Action add, string errorTitle)
    {
        try { await Task.Run(add); }   // the link is written off the UI thread
        catch (NotSupportedException ex) { _ = Prompts.MessageAsync(ActiveWindow(), Strings.Get("LibraryPage_NotAvailableYet"), ex.Message); }
        catch (Exception ex) { _ = Prompts.MessageAsync(ActiveWindow(), errorTitle, ex.Message); }
    }

    public void Export(Shortcut shortcut) => _host.ExportShortcut(shortcut, ActiveWindow());

    public bool CanDescribeWithAi => AutomationPortal.Actions.Documents.ShortcutAiService.IsReady(_host.Services);

    public void OpenAiSettings() => _host.OpenAiSettings();

    public Task<AiDraftResult> DescribeWithAiAsync(string description, Shortcut? current, CancellationToken ct = default) =>
        AutomationPortal.Actions.Documents.ShortcutAiService.RunAsync(_host.Services, _host.Actions, _host.Triggers, description, current, ct);

    public Task<IReadOnlyList<AiQuestion>> ClarifyWithAiAsync(string description, CancellationToken ct = default) =>
        AutomationPortal.Actions.Documents.ShortcutAiService.ClarifyAsync(_host.Services, _host.Actions, _host.Triggers, description, ct);

    public string AiDescribePrivacyLine => AutomationPortal.Actions.Documents.ShortcutAiService.DescribePrivacyLine(_host.Services);

    public string AiPrivacyLine => AutomationPortal.Actions.Documents.ShortcutAiService.PrivacyLine(_host.Services);

    public string AiFixPrivacyLine => AutomationPortal.Actions.Documents.ShortcutAiService.PrivacyLine(_host.Services, forFix: true);

    public async Task<AiExplanation> ExplainRunAsync(Shortcut shortcut, RunResult run, CancellationToken ct = default)
    {
        var r = await AutomationPortal.Actions.Documents.ShortcutAiService.ExplainErrorAsync(_host.Services, _host.Actions, _host.Triggers, shortcut, run.ToRecord(), ct);
        return new AiExplanation(r.Text, r.Error, r.NeedsSetup);
    }

    public Task<AiDraftResult> FixRunAsync(Shortcut shortcut, RunResult run, CancellationToken ct = default) =>
        AutomationPortal.Actions.Documents.ShortcutAiService.FixAsync(_host.Services, _host.Actions, _host.Triggers, shortcut, run.ToRecord(), ct);

    public async Task<AiExplanation> ExplainShortcutAsync(Shortcut shortcut, CancellationToken ct = default)
    {
        var r = await AutomationPortal.Actions.Documents.ShortcutAiService.ExplainShortcutAsync(_host.Services, _host.Actions, _host.Triggers, shortcut, ct);
        return new AiExplanation(r.Text, r.Error, r.NeedsSetup);
    }

    public void AddSuggestedAutomation(Guid shortcutId, SuggestedAutomation suggestion) =>
        _ = AutomationWizardWindow.ShowAsync(_host, ActiveWindow(), shortcutId, null, suggestion.TriggerId, suggestion.Options);

    private sealed class ActiveRecording
    {
        public required RecordingSession Session { get; init; }
        public required RecordingBarWindow Bar { get; init; }
        public required IMacroRecorderSource Source { get; init; }
        public required CancellationTokenSource CountdownCts { get; init; }
        public CancellationTokenSource? ReviewCts { get; set; }
        public AutomationPortal.Core.AppControl.RecordingReview? Review { get; set; }
        public bool StoppedOnClose { get; set; }
    }

    private readonly Dictionary<Window, ActiveRecording> _activeRecordings = new();

    public bool CanRecord => true;

    public bool IsRecordingReviewOpen(Window editor) =>
        _activeRecordings.TryGetValue(editor, out var active) && active.Review is not null;

    /// <summary>
    /// Record and repeat: pick the app, count down, record the user's clicks and typing in it, then review the steps in plain words.
    /// Returns the steps to insert, an empty list when nothing was recorded, or null when the user cancelled or discarded.
    /// </summary>
    public async Task<IReadOnlyList<ActionInstance>?> RecordMacroAsync(Window editor)
    {
        var picked = await RecordAppPicker.PickAsync(editor);
        if (picked is null) return null;
        var target = new AutomationPortal.Triggers.RecordTarget(picked.ProcessId, picked.AppName, picked.Title);
        var source = _host.RecorderSourceFactory(target);
        var session = new RecordingSession(source);
        var bar = new RecordingBarWindow(session, picked.AppName);
        var countdownCts = new CancellationTokenSource();
        var active = new ActiveRecording { Session = session, Bar = bar, Source = source, CountdownCts = countdownCts };
        _activeRecordings[editor] = active;
        var previous = editor.WindowState;
        IReadOnlyList<ActionInstance> steps;
        try
        {
            try
            {
                editor.WindowState = WindowState.Minimized;
                try { AutomationPortal.Actions.Windows.Apps.RecordableWindows.Activate(picked); } catch { }
                bar.Show();
                if (!await bar.CountdownAsync(3, countdownCts.Token) || active.StoppedOnClose)
                {
                    if (bar.IsVisible) bar.Close();
                    return null;
                }
                if (!session.Start())
                {
                    bar.Close();
                    await Prompts.MessageAsync(editor, Strings.Get("EditorIntegration_CouldntStartRecording"), session.StartError ?? Strings.Get("EditorIntegration_WindowsWouldntLetAutomation"));
                    return null;
                }
                steps = await session.Finished;
            }
            finally
            {
                countdownCts.Dispose();
                if (bar.IsVisible) bar.Close();
                if (!active.StoppedOnClose)
                {
                    if (editor.WindowState == WindowState.Minimized) editor.WindowState = previous == WindowState.Minimized ? WindowState.Normal : previous;
                    WindowActivation.Run(() => editor.Activate());
                }
                (source as IDisposable)?.Dispose();
            }
            if (active.StoppedOnClose) return null;
            if (steps.Count == 0 && session.LeftOut.Count == 0) return steps;
            var review = new AutomationPortal.Core.AppControl.RecordingReview(steps, session.LeftOut);
            var reviewCts = new CancellationTokenSource();
            active.Review = review;
            active.ReviewCts = reviewCts;
            try
            {
                return await RecordingReviewDialog.ShowAsync(editor, review, picked.AppName, session.Elapsed, reviewCts.Token);
            }
            catch (OperationCanceledException) when (active.StoppedOnClose)
            {
                return null;
            }
        }
        finally
        {
            _activeRecordings.Remove(editor);
            active.ReviewCts?.Dispose();
        }
    }

    public IReadOnlyList<ActionInstance> StopRecording(Window editor)
    {
        if (!_activeRecordings.TryGetValue(editor, out var active)) return Array.Empty<ActionInstance>();
        active.StoppedOnClose = true;
        if (active.Review is { } review)
        {
            var reviewed = review.Result();
            try { active.ReviewCts?.Cancel(); } catch (ObjectDisposedException) { }
            return reviewed;
        }
        try { active.CountdownCts.Cancel(); } catch (ObjectDisposedException) { }
        var steps = active.Session.StopAndGetSteps();
        if (active.Bar.IsVisible) active.Bar.Close();
        (active.Source as IDisposable)?.Dispose();
        return steps;
    }

    public void ShowRunDetails(string runId) => _host.OpenRunHistory(runId);
    public bool CanUndoRun(string runId) => RunUndo.CanUndo(_host.Paths, runId);
    public LinkMode? LinksMode(Guid shortcutId) => LinkPolicy.ModeFor(_host.Settings.Current, shortcutId);
    public void SetLinksMode(Guid shortcutId, LinkMode mode) => LinkPolicy.SetMode(_host.Settings, shortcutId, mode);
    public bool LinksRunWithoutAsking(Guid shortcutId) => LinkPolicy.IsTrustedFor(_host.Settings.Current, shortcutId, StepsHashOf(shortcutId));
    /// <summary>Trusts the shortcut's saved steps; after its steps change, links ask again.</summary>
    public void SetLinksRunWithoutAsking(Guid shortcutId, bool on) => LinkPolicy.SetTrusted(_host.Settings, shortcutId, on, StepsHashOf(shortcutId));
    private string? StepsHashOf(Guid shortcutId) => _host.Library.GetById(shortcutId) is { } saved ? LinkPolicy.StepsHash(saved) : null;
    public Task<bool> UndoRunAsync(string runId, Window? owner) => RunUndo.RunAsync(owner ?? ActiveWindow(), _host.Paths, runId);

    public string? HotkeyProblem(string hotkey, Guid shortcutId) => _host.HotkeyProblemFor(hotkey, shortcutId);

    public bool AllowNewShortcut(Window? owner) => _host.AllowNewShortcut(owner);
}
