using AutomationPortal.Core;

namespace AutomationPortal.Triggers;

/// <summary>What the automations page shows next to an automation.</summary>
/// <param name="IsRunning">The trigger is being watched right now.</param>
/// <param name="Error">A plain-English problem to show ("The shortcut was deleted", "Another app already uses Ctrl+Alt+M") or null.</param>
/// <param name="LastSkipReason">Why the last trigger didn't run the shortcut (cooldown, conditions, skipped by the user) or null.</param>
public sealed record AutomationStatus(bool IsRunning, string? Error, string? LastSkipReason);

public sealed class AutomationRanEventArgs : EventArgs
{
    public required Guid AutomationId { get; init; }
    public required Guid ShortcutId { get; init; }
    public string ShortcutName { get; init; } = "";
    /// <summary>What happened, e.g. "Spotify opened".</summary>
    public string? Description { get; init; }
    public RunResult? Result { get; init; }
    public bool IsTest { get; init; }
}

/// <summary>
/// Offered by the engine's sinks: whether the automation's shortcut is running right now or finished within <c>grace</c>.
/// The folder trigger uses it to ignore the changes the automation's own run made, so it can't trigger itself in a loop.
/// </summary>
internal interface ITriggerSinkRunWindow
{
    bool IsOwnRunRecent(TimeSpan grace);
    /// <summary>True when one of the automation's recent runs made or moved this very file into place (same size and time), or took it away and nothing is there now.</summary>
    bool WasTouchedByOwnRun(string path) => false;
    /// <summary>How long until the automation may run again (its cooldown), or zero.</summary>
    TimeSpan CooldownRemaining() => TimeSpan.Zero;
    /// <summary>A folder watch hands over its queue, so the engine can report what became of each file a run was handed.</summary>
    void UseQueue(IFileQueueFeedback queue) { }
    /// <summary>Adds a line to the automation's activity about files the trigger had to leave out.</summary>
    void NoteLeftOut(string text) { }
    /// <summary>True while the engine handles a fire for this automation (checking its conditions, asking first, running).</summary>
    bool IsBusy() => false;
}

/// <summary>Marker for triggers that watch files. The engine gives their automations a minimum cooldown so a run's own output can't start a loop.</summary>
internal interface IFileWatchTrigger { }

/// <summary>Tells one file from another at the same path: a new file that reuses a name has a different size or times.</summary>
internal readonly record struct FileStamp(long Size, DateTime CreatedUtc, DateTime WrittenUtc)
{
    /// <summary>How the file at <paramref name="path"/> looks now, or null when there is no file there.</summary>
    public static FileStamp? Of(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? new FileStamp(f.Length, f.CreationTimeUtc, f.LastWriteTimeUtc) : null;
        }
        // Can't look: something may be there, so it matches nothing the run made or took away (it counts as a new file).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return Unknown; }
    }

    /// <summary>A file that couldn't be looked at: equal to no stamp a run recorded.</summary>
    public static readonly FileStamp Unknown = new(-1, DateTime.MinValue, DateTime.MinValue);
}

/// <summary>The result of one trigger firing.</summary>
internal sealed record AutomationOutcome(bool Ran, RunResult? Result, string? SkipReason)
{
    /// <summary>The run never started because the automation was busy or cooling down: a folder watch keeps the files waiting.</summary>
    public bool PutBack { get; init; }
    public ContentValue? Output => Ran && Result is { Status: RunStatus.Succeeded } r ? r.Output : null;
}

/// <summary>
/// Loads automations from the library, starts their trigger providers, and when a trigger fires checks pause, cooldown and
/// conditions, optionally asks first, then runs the shortcut with the trigger's output as input.
/// One broken provider never affects the others: problems are caught, logged and shown as an error on that automation.
/// </summary>
public sealed class AutomationEngine : IDisposable
{
    private sealed class Active
    {
        public required string Signature { get; init; }
        public IDisposable? Handle { get; set; }
    }

    private readonly AutomationPortalServices _services;
    private readonly TriggerRegistry _triggers;
    private readonly ConditionRegistry _conditions;
    private readonly TriggerEnvironment? _env;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Active> _active = new();
    private readonly Dictionary<Guid, string> _errors = new();
    private readonly Dictionary<Guid, string> _skips = new();
    private readonly Dictionary<Guid, DateTimeOffset> _lastRun = new();
    private readonly HashSet<Guid> _busy = new();
    private readonly HashSet<Guid> _running = new();
    private readonly Dictionary<Guid, DateTimeOffset> _runEnded = new();
    private readonly Dictionary<Guid, TouchedSet> _touched = new();
    private readonly Dictionary<Guid, IFileQueueFeedback> _queues = new();
    /// <summary>How long what a run made is remembered, across runs, so late file events for it never start a new run.</summary>
    internal static readonly TimeSpan TouchedKeepFor = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Files a run made or moved into place, each with its size and write time when the run ended, plus paths a run took away
    /// (moved, renamed, deleted). Each is remembered for <see cref="TouchedKeepFor"/>. A file only counts as the run's own while
    /// it is still that same file: a new download or scan that reuses the name is never mistaken for it.
    /// </summary>
    internal sealed class TouchedSet
    {
        private readonly Dictionary<string, (FileStamp? Stamp, DateTimeOffset At)> _at = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The run made or moved this file into place; it looks like <paramref name="stamp"/> now.</summary>
        public void AddMade(string path, FileStamp stamp, DateTimeOffset now) => _at[path] = (stamp, now);
        /// <summary>The run took the file at this path away.</summary>
        public void AddTakenAway(string path, DateTimeOffset now) => _at[path] = (null, now);
        public void Prune(DateTimeOffset now) { foreach (var k in _at.Where(e => now - e.Value.At > TouchedKeepFor).Select(e => e.Key).ToList()) _at.Remove(k); }
        /// <summary><paramref name="current"/>: how the path looks on disk now (null: nothing there).</summary>
        public bool IsOwn(string path, FileStamp? current, DateTimeOffset now) =>
            _at.TryGetValue(path, out var e) && now - e.At <= TouchedKeepFor && e.Stamp == current;
    }

    /// <summary>How a file looks right now: null when there is no file at the path. Replaced in tests.</summary>
    internal Func<string, FileStamp?> FileStamps { get; set; } = FileStamp.Of;
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _recentRuns = new();
    /// <summary>Automations the runaway breaker paused although that couldn't be saved yet, with what they were then: they don't run until the person changes them.</summary>
    private readonly Dictionary<Guid, string> _pausedUnsaved = new();
    private readonly CancellationTokenSource _cts = new();
    private Timer? _reload;
    private bool _started, _disposed, _firstLoad = true;
    private bool _wasPaused;
    private DateTimeOffset? _pauseEndedAt;
    private readonly Dictionary<Guid, DateTimeOffset> _caughtUp = new();
    private readonly SemaphoreSlim _catchUpGate = new(1, 1);
    private Action? _resumedHandler;

    /// <summary>How long after start or wake the engine waits before catching up missed times, so the network and the PC settle first.</summary>
    internal TimeSpan CatchUpDelay { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Automations with a file-watching trigger never run more often than this, even when their cooldown is 0.</summary>
    internal const int MinimumFileWatchCooldownSeconds = 5;

    /// <summary>
    /// Runaway breaker: an automation that runs more than this many times within <see cref="RunawayWindow"/> is paused and the
    /// user is told, unless it is set to <see cref="Automation.AllowFrequentRuns"/>. That stops loops the per-run checks can't
    /// see: two automations triggering each other, a command that writes new files into the watched folder, or one that sets
    /// the clipboard a "When I copy" automation watches. Hotkeys and typed text are pressed by the user, so they never count.
    /// </summary>
    internal const int RunawayRuns = 60;
    internal static readonly TimeSpan RunawayWindow = TimeSpan.FromMinutes(10);
    private static readonly HashSet<string> UserPressedTriggers = new(StringComparer.OrdinalIgnoreCase) { "key.shortcut", "key.typed" };
    /// <summary>What <see cref="Automation.PausedReason"/> says after the breaker paused an automation.</summary>
    public const string RanTooOften = "ran too often";

    public AutomationEngine(AutomationPortalServices services, TriggerRegistry triggers, ConditionRegistry conditions, Func<DateTimeOffset>? clock = null)
        : this(services, triggers, conditions, null, clock) { }

    internal AutomationEngine(AutomationPortalServices services, TriggerRegistry triggers, ConditionRegistry conditions, TriggerEnvironment? env, Func<DateTimeOffset>? clock = null)
    {
        _services = services;
        _triggers = triggers;
        _conditions = conditions;
        _env = env;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>An automation ran (or was tested). Raised on a worker thread.</summary>
    public event EventHandler<AutomationRanEventArgs>? AutomationRan;
    /// <summary>An automation's status (running, error, last skip) changed. Raised on a worker thread.</summary>
    public event EventHandler<Guid>? StatusChanged;

    /// <summary>Recent trigger events of every automation, in memory only (since the app started).</summary>
    public AutomationActivityLog Activity { get; } = new();

    public bool IsPaused => _services.Settings.Current.AutomationsPaused;

    public AutomationStatus GetStatus(Guid automationId)
    {
        lock (_gate)
            return new AutomationStatus(_active.TryGetValue(automationId, out var a) && a.Handle is not null, _errors.GetValueOrDefault(automationId), _skips.GetValueOrDefault(automationId));
    }

    // ---- lifecycle ---------------------------------------------------------------------------

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        _services.Library.Changed += OnLibraryChanged;
        _services.Settings.Changed += OnSettingsChanged;
        Reload();
        ScheduleCatchUp();
        if (_env is not null)
        {
            _resumedHandler = ScheduleCatchUp;
            _env.Hub.Resumed += _resumedHandler;
        }
    }

    private void ScheduleCatchUp() => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(CatchUpDelay, _cts.Token).ConfigureAwait(false);
            await CatchUpMissedAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TriggerLog.Write("Catching up missed times failed: " + ex.Message); }
    });

    /// <summary>
    /// For each automation set to "If missed, run…" whose schedule had a time since it last ran (never older than 24 hours, never
    /// before the last pause ended), runs it once. Does nothing while automations are paused. Returns how many were run.
    /// </summary>
    internal async Task<int> CatchUpMissedAsync()
    {
        await _catchUpGate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var ran = 0;
            foreach (var automation in _services.Library.Automations.Where(a => a.Enabled && a.RunIfMissed).ToList())
            {
                if (_disposed || IsPaused) break;
                var provider = _triggers.Get(automation.Trigger.TriggerId);
                if (provider is null) continue;
                var now = _clock();
                var since = now - MissedSchedule.MaxAge;
                DateTimeOffset? last;
                lock (_gate)
                {
                    last = _pauseEndedAt;
                    if (_caughtUp.TryGetValue(automation.Id, out var c) && (last is null || c > last)) last = c;
                    if (_busy.Contains(automation.Id)) continue;
                }
                foreach (var candidate in new[] { LastRunOf(automation), automation.CreatedAt, last })
                    if (candidate is { } d && d > since) since = d;

                DateTime? missed;
                try { missed = MissedSchedule.LatestMissed(provider, automation.Trigger, since, now); }
                catch (Exception ex) { TriggerLog.Write($"Couldn't work out missed times for {automation.Id}: {ex.Message}"); continue; }
                if (missed is null) continue;

                lock (_gate) _caughtUp[automation.Id] = now;
                var outcome = await HandleFireAsync(automation.Id, ContentValue.Date(now), "a scheduled time was missed", catchUp: true).ConfigureAwait(false);
                if (outcome.Ran) ran++;
            }
            return ran;
        }
        finally { _catchUpGate.Release(); }
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if ((e.What & (LibraryChange.Automations | LibraryChange.Shortcuts)) == 0) return;
        ScheduleReload();
    }

    private void OnSettingsChanged(object? sender, AppSettings e) => ScheduleReload();

    private void ScheduleReload()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _reload?.Dispose();
            _reload = new Timer(_ => TriggerLog.Guard(Reload, "Automation reload"), null, 250, Timeout.Infinite);
        }
    }

    /// <summary>Re-reads the library: starts new automations, stops removed or changed ones, honours the global pause.</summary>
    public void Reload()
    {
        var changed = new List<Guid>();
        lock (_gate)
        {
            if (_disposed) return;
            var paused = IsPaused;
            foreach (var (id, then) in _pausedUnsaved.ToList())
            {
                // Turned off, deleted or changed since: the pause is over (or saved after all), and so is its message.
                if (_services.Library.Automations.FirstOrDefault(a => a.Id == id) is { Enabled: true } a && Setup(a) == then) continue;
                _pausedUnsaved.Remove(id);
                if (_errors.Remove(id)) changed.Add(id);
            }
            if (_wasPaused && !paused) _pauseEndedAt = _clock();
            _wasPaused = paused;
            var wanted = paused ? new List<Automation>() : _services.Library.Automations.Where(a => a.Enabled).ToList();
            var wantedIds = wanted.Select(a => a.Id).ToHashSet();

            foreach (var id in _active.Keys.Where(id => !wantedIds.Contains(id)).ToList())
            {
                StopLocked(id);
                changed.Add(id);
            }
            if (_env is not null) _env.IsInitialLoad = _firstLoad;
            foreach (var a in wanted)
            {
                var signature = Signature(a);
                if (_active.TryGetValue(a.Id, out var current))
                {
                    if (current.Signature == signature) continue;
                    StopLocked(a.Id);
                }
                StartLocked(a, signature);
                changed.Add(a.Id);
            }
            foreach (var id in _errors.Keys.Where(id => !_active.ContainsKey(id)).ToList()) _errors.Remove(id);
            _firstLoad = false;
            if (_env is not null) _env.IsInitialLoad = false;
        }
        foreach (var id in changed) RaiseStatus(id);
    }

    private string Signature(Automation a) =>
        AutomationPortalJson.Serialize(a.Trigger) + "|" + (_services.Library.GetById(a.ShortcutId) is null ? "missing" : "ok");

    private void StartLocked(Automation a, string signature)
    {
        _errors.Remove(a.Id);
        var entry = new Active { Signature = signature };
        _active[a.Id] = entry;

        if (_services.Library.GetById(a.ShortcutId) is null)
        {
            _errors[a.Id] = "The shortcut this automation runs was deleted. Choose another shortcut for it.";
            return;
        }
        var provider = _triggers.Get(a.Trigger.TriggerId);
        if (provider is null)
        {
            _errors[a.Id] = "This trigger isn't available in this version of Automation Portal.";
            return;
        }
        try
        {
            var config = TriggerConfig.From(a.Trigger, provider.Descriptor.Parameters);
            entry.Handle = provider.Start(config, new AutomationSink(this, a.Id));
        }
        catch (Exception ex)
        {
            TriggerLog.Write($"Trigger '{a.Trigger.TriggerId}' couldn't start: {ex}");
            _errors[a.Id] = ex is InvalidOperationException or ActionException or LibraryException
                ? ex.Message
                : $"Automation Portal couldn't start this trigger. {ex.Message}";
        }
    }

    private void StopLocked(Guid id)
    {
        if (!_active.Remove(id, out var entry)) return;
        lock (_gate) _queues.Remove(id);   // the watch's queue goes with it
        try { entry.Handle?.Dispose(); }
        catch (Exception ex) { TriggerLog.Write("A trigger didn't stop cleanly: " + ex.Message); }
    }

    private void RaiseStatus(Guid id)
    {
        try { StatusChanged?.Invoke(this, id); } catch (Exception ex) { TriggerLog.Write("StatusChanged handler failed: " + ex.Message); }
    }

    internal void ReportProblem(Guid id, string? message)
    {
        lock (_gate)
        {
            if (!_active.ContainsKey(id)) return;
            if (message is null) { if (!_errors.Remove(id)) return; }
            else if (_errors.TryGetValue(id, out var old) && old == message) return;
            else _errors[id] = message;
        }
        RaiseStatus(id);
    }

    private void SetSkip(Guid id, string? reason)
    {
        lock (_gate)
        {
            if (reason is null) _skips.Remove(id); else _skips[id] = $"{_clock().LocalDateTime:t}: {reason}";
        }
        RaiseStatus(id);
    }

    // ---- firing ------------------------------------------------------------------------------

    private sealed class AutomationSink : ITriggerSink, ITriggerSinkExtras, ITriggerSinkRunWindow
    {
        private readonly AutomationEngine _engine;
        private readonly Guid _id;
        public AutomationSink(AutomationEngine engine, Guid id) { _engine = engine; _id = id; }
        // Always hop to the thread pool: providers fire from hook and window threads that must never wait on the engine.
        public void Fire(ContentValue output, string? description = null) =>
            _ = Task.Run(async () => _engine.FireEnded(_id, output, await _engine.HandleFireAsync(_id, output, description)));
        public void ReportProblem(string? message) => _engine.ReportProblem(_id, message);
        public bool IsOwnRunRecent(TimeSpan grace) => _engine.IsOwnRunRecent(_id, grace);
        public bool WasTouchedByOwnRun(string path) => _engine.WasTouchedByOwnRun(_id, path);
        public TimeSpan CooldownRemaining() => _engine.CooldownRemaining(_id);
        public void UseQueue(IFileQueueFeedback queue) { lock (_engine._gate) _engine._queues[_id] = queue; }
        public void NoteLeftOut(string text) => _engine.Note(_id, ActivityKind.Skipped, text);
        public bool IsBusy() { lock (_engine._gate) return _engine._busy.Contains(_id); }
        public async Task<ContentValue?> FireAndWaitAsync(ContentValue output, string? description)
        {
            var outcome = await Task.Run(() => _engine.HandleFireAsync(_id, output, description));
            _engine.FireEnded(_id, output, outcome);
            return outcome.Output;
        }
    }

    /// <summary>The whole pipeline for one trigger firing. Never throws.</summary>
    internal async Task<AutomationOutcome> HandleFireAsync(Guid automationId, ContentValue output, string? description, bool catchUp = false)
    {
        Note(automationId, ActivityKind.Fired, description is { Length: > 0 } ? description : "Its trigger fired.");
        try
        {
            if (_disposed) return Skip("Automation Portal is closing.");
            if (IsPaused)
                return Skip(null, _services.Settings.Current.AutomationsPausedUntil is { } until
                    ? $"Automations are paused until {until.LocalDateTime:t}." : "Automations are paused.");
            var automation = _services.Library.Automations.FirstOrDefault(a => a.Id == automationId);
            if (automation is null || !automation.Enabled) return Skip(null, "This automation is off.");
            if (IsPausedUnsaved(automation))
            {
                if (TrySavePause(automation)) lock (_gate) _pausedUnsaved.Remove(automationId);
                return Skip("It ran too often, which looks like a loop, so Automation Portal paused it.");
            }

            var shortcut = _services.Library.GetById(automation.ShortcutId);
            if (shortcut is null)
            {
                ReportProblem(automationId, "The shortcut this automation runs was deleted. Choose another shortcut for it.");
                return Skip("The shortcut was deleted.");
            }

            lock (_gate)
            {
                if (!_busy.Add(automationId)) return Skip("It was still busy with the last trigger.") with { PutBack = true };
            }
            try
            {
                var now = _clock();
                if (CooldownLeft(automation, now) > TimeSpan.Zero)
                    return Skip($"It ran less than {DescribeSeconds(EffectiveCooldown(automation))} ago.") with { PutBack = true };

                if (!await ConditionsMetAsync(automation))
                    return Skip("The \"Only if…\" conditions weren't met.");

                if (automation.RunMode == RunMode.AskFirst)
                {
                    var yes = await _services.Notifications.AskToRunAsync(shortcut.Name, description ?? "something you set up happened");
                    if (!yes) return Skip("You chose to skip it.");
                    // The question may have been open for a long time: go by how things are now, not when it was asked.
                    if (Current(automationId) is not { } asked) return Skip(null, "This automation was turned off or deleted before you answered.");
                    automation = asked;
                    shortcut = _services.Library.GetById(automation.ShortcutId);
                    if (shortcut is null) return Skip("The shortcut was deleted.");
                }
                else if (TripsRunawayBreaker(automation, now))
                {
                    SwitchOffRunaway(automation, shortcut.Name);
                    return Skip("It ran too often, which looks like a loop, so Automation Portal paused it.");
                }

                // "Pause all" may have been pressed while the conditions were checked or the question was open.
                if (IsPaused) return Skip(null, "Automations are paused.");
                SetSkip(automationId, null);
                // Saving also brings in what another PC changed: it may have been deleted or turned off there.
                if (!RecordRun(automation, now)) return Skip(null, "This automation was turned off or deleted.");
                RunResult result;
                TouchedSet touched;
                lock (_gate)
                {
                    // What earlier runs made stays remembered (for a while): their late file events must not start this automation again.
                    // The files the run is handed are not remembered: only what it makes or moves into place counts as its own.
                    if (!_touched.TryGetValue(automationId, out touched!)) _touched[automationId] = touched = new TouchedSet();
                    touched.Prune(now);
                    _running.Add(automationId);
                }
                try { result = await RunAsync(shortcut, output, automation, description, isTest: false, touched); }
                finally
                {
                    lock (_gate)
                    {
                        _running.Remove(automationId);
                        _runEnded[automationId] = _clock();
                    }
                }
                if (_services.Library.Automations.FirstOrDefault(a => a.Id == automationId) is { } latest
                    && _triggers.Get(latest.Trigger.TriggerId) is IOneShotTrigger)
                    DisableAfterOneShot(latest);
                Note(automationId, ActivityKind.Ran, !catchUp ? DescribeResult(result)
                    : "ran (catching up a missed time)" + (result.Status == RunStatus.Succeeded ? "" : " - " + DescribeResult(result)));
                return new AutomationOutcome(true, result, null);
            }
            finally { lock (_gate) _busy.Remove(automationId); }
        }
        catch (Exception ex)
        {
            TriggerLog.Write($"Automation {automationId} failed to run: {ex}");
            Note(automationId, ActivityKind.Skipped, "Something went wrong: " + ex.Message);
            return new AutomationOutcome(false, null, ex.Message);
        }

        AutomationOutcome Skip(string? reason, string? silent = null)
        {
            Note(automationId, ActivityKind.Skipped, reason ?? silent ?? "Skipped.");
            if (reason is not null) SetSkip(automationId, reason);
            TriggerLog.Write($"Automation {automationId} skipped: {reason ?? silent}");
            return new AutomationOutcome(false, null, reason ?? silent);
        }
    }

    private void Note(Guid id, ActivityKind kind, string text) => Activity.Add(new ActivityEntry(_clock(), id, kind, text));

    private static string DescribeResult(RunResult r) => r.Status switch
    {
        RunStatus.Succeeded => $"Ran and finished in {r.Duration.TotalSeconds:0.#} s.",
        RunStatus.Failed => "Ran but didn't finish: " + (r.ErrorMessage ?? "something went wrong."),
        RunStatus.Cancelled => "Ran but was stopped before it finished.",
        _ => "Ran and stopped itself.",
    };

    /// <summary>True while the automation's shortcut is running, and for <paramref name="grace"/> after it finished.</summary>
    internal bool IsOwnRunRecent(Guid automationId, TimeSpan grace)
    {
        lock (_gate)
            return _running.Contains(automationId)
                || _runEnded.TryGetValue(automationId, out var end) && _clock() - end < grace;
    }

    /// <summary>Names of the shortcuts currently running from triggered automations.</summary>
    public IReadOnlyList<string> RunningShortcutNames() =>
        RunningShortcutItems().Select(x => x.Name).ToList();

    /// <summary>Active triggered automation runs as (automation id, shortcut name).</summary>
    public IReadOnlyList<(Guid Id, string Name)> RunningShortcutItems()
    {
        List<Guid> ids;
        lock (_gate) ids = _running.ToList();
        if (ids.Count == 0) return Array.Empty<(Guid, string)>();
        var automations = new Dictionary<Guid, Automation>();
        foreach (var a in _services.Library.Automations)
            automations.TryAdd(a.Id, a);
        var items = new List<(Guid, string)>(ids.Count);
        foreach (var id in ids)
        {
            var name = automations.TryGetValue(id, out var a)
                ? _services.Library.GetById(a.ShortcutId)?.Name
                : null;
            items.Add((id, string.IsNullOrWhiteSpace(name) ? Strings.Get("AutomationEngine_DefaultName") : name));
        }
        return items;
    }

    internal bool WasTouchedByOwnRun(Guid automationId, string path)
    {
        lock (_gate)
            return _touched.TryGetValue(automationId, out var set) && set.IsOwn(NormalizePath(path), FileStamps(path), _clock());
    }

    /// <summary>A fire is over: tells the automation's folder watch, if it has one, what became of the files it handed over.</summary>
    internal void FireEnded(Guid automationId, ContentValue output, AutomationOutcome outcome)
    {
        IFileQueueFeedback? queue;
        lock (_gate) queue = _queues.GetValueOrDefault(automationId);
        if (queue is null) return;
        var paths = output.OfType<PathItem>().Select(p => p.Path).ToList();
        if (paths.Count == 0) return;
        try { queue.RunEnded(paths, outcome.PutBack); }
        catch (Exception ex) { TriggerLog.Write("Folder queue: " + ex.Message); }
    }

    internal TimeSpan CooldownRemaining(Guid automationId)
    {
        var automation = _services.Library.Automations.FirstOrDefault(a => a.Id == automationId);
        return automation is null ? TimeSpan.Zero : CooldownLeft(automation, _clock());
    }

    private int EffectiveCooldown(Automation automation) =>
        _triggers.Get(automation.Trigger.TriggerId) is IFileWatchTrigger
            ? Math.Max(automation.CooldownSeconds, MinimumFileWatchCooldownSeconds)
            : automation.CooldownSeconds;

    private TimeSpan CooldownLeft(Automation automation, DateTimeOffset now)
    {
        var cooldown = EffectiveCooldown(automation);
        if (cooldown <= 0) return TimeSpan.Zero;
        var last = LastRunOf(automation);
        if (_triggers.Get(automation.Trigger.TriggerId) is IFileWatchTrigger)
        {
            // Count from the end of a long run too, so files the run itself wrote can't start the next one.
            DateTimeOffset? ended;
            lock (_gate) ended = _runEnded.TryGetValue(automation.Id, out var e) ? e : null;
            if (ended is { } en && (last is null || en > last)) last = en;
        }
        if (last is not { } l) return TimeSpan.Zero;
        var left = TimeSpan.FromSeconds(cooldown) - (now - l);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>Counts this run; true when it would be one run too many inside the runaway window.</summary>
    private bool TripsRunawayBreaker(Automation automation, DateTimeOffset now)
    {
        if (automation.AllowFrequentRuns || UserPressedTriggers.Contains(automation.Trigger.TriggerId)) return false;
        lock (_gate)
        {
            if (!_recentRuns.TryGetValue(automation.Id, out var runs)) _recentRuns[automation.Id] = runs = new Queue<DateTimeOffset>();
            while (runs.Count > 0 && now - runs.Peek() >= RunawayWindow) runs.Dequeue();
            if (runs.Count >= RunawayRuns)
            {
                // A fresh start once the user resumes it.
                runs.Clear();
                return true;
            }
            runs.Enqueue(now);
            return false;
        }
    }

    private void SwitchOffRunaway(Automation a, string shortcutName)
    {
        TriggerLog.Write($"Automation {a.Id} ran too often; paused.");
        var saved = TrySavePause(a);
        if (!saved)
        {
            lock (_gate) _pausedUnsaved[a.Id] = Setup(a);
            ReportProblem(a.Id, Strings.Get("Runaway_NotSaved"));
        }
        try
        {
            _services.Notifications.Show($"Automation Portal paused an automation that runs \"{shortcutName}\"",
                "It ran too often, which looks like a loop (for example two automations setting each other off, or a command that keeps "
                + "adding files to the watched folder or changing the clipboard). Check what it changes, then press Resume in Automations. "
                + "If it is meant to run that often, turn on \"Don't pause this automation when it runs often\" in its settings." + (saved ? "" : " " + Strings.Get("Runaway_NotSaved")));
        }
        catch (Exception ex) { TriggerLog.Write("Notification failed: " + ex.Message); }
    }

    /// <summary>Saves the pause. True also when there is nothing to pause any more: it was deleted or turned off meanwhile.</summary>
    private bool TrySavePause(Automation a)
    {
        try { SaveChange(a, copy => { copy.Enabled = false; copy.PausedReason = RanTooOften; }); return true; }
        catch (Exception ex) { TriggerLog.Write("Couldn't save the pause of a runaway automation: " + ex.Message); return false; }
    }

    /// <summary>Everything the person can set, so a change to it counts as "try again".</summary>
    private static string Setup(Automation a) { var c = a.Clone(); c.LastRun = null; return AutomationPortalJson.Serialize(c); }

    /// <summary>True while a pause that couldn't be saved still holds. Turning the automation off and on again, or changing it, ends it.</summary>
    private bool IsPausedUnsaved(Automation a)
    {
        lock (_gate)
        {
            if (!_pausedUnsaved.TryGetValue(a.Id, out var then)) return false;
            if (then == Setup(a)) return true;
            _pausedUnsaved.Remove(a.Id);
            return false;
        }
    }

    private static string NormalizePath(string path) => path.Trim().TrimEnd('\\', '/');

    /// <summary>
    /// Collects what the run records in its file journal: files it made or moved into place, and paths it took away. When the run
    /// ends, each made file is remembered with its size and time, so the folder trigger can tell the run's own output from a new
    /// file, even one with the same name. Files a step leaves alone are passed to the folder watch, which may offer them again.
    /// </summary>
    private sealed class TouchedPathsObserver : IRunObserver
    {
        private readonly TouchedSet _set;
        private readonly object _gate;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<string, FileStamp?> _stamps;
        private readonly Func<string, bool> _offerAgain;
        // Last thing the run did at each path: true = made or moved it there, false = took it away.
        private readonly Dictionary<string, bool> _recorded = new(StringComparer.OrdinalIgnoreCase);
        public TouchedPathsObserver(TouchedSet set, object gate, Func<DateTimeOffset> clock, Func<string, FileStamp?> stamps, Func<string, bool> offerAgain)
        { _set = set; _gate = gate; _clock = clock; _stamps = stamps; _offerAgain = offerAgain; }

        public bool OnFileNotHandled(string path) => _offerAgain(path);

        public void OnFileRecorded(FileChangeKind kind, string path, string? from)
        {
            lock (_recorded)
            {
                switch (kind)
                {
                    case FileChangeKind.Created or FileChangeKind.Replaced or FileChangeKind.Changed or FileChangeKind.MovedPartly:
                        _recorded[NormalizePath(path)] = true; break;
                    case FileChangeKind.Moved or FileChangeKind.Renamed:
                        if (from is not null) _recorded[NormalizePath(from)] = false;
                        _recorded[NormalizePath(path)] = true; break;
                    case FileChangeKind.Recycled or FileChangeKind.Deleted or FileChangeKind.GoneUnconfirmed or FileChangeKind.RecycleUnfinished:
                        _recorded[NormalizePath(path)] = false; break;
                }
            }
        }

        /// <summary>The run is over: remember what it made as it looks now, and what it took away.</summary>
        public void Commit()
        {
            KeyValuePair<string, bool>[] items;
            lock (_recorded) { items = _recorded.ToArray(); _recorded.Clear(); }
            var stamped = items.Select(e => (Path: e.Key, Made: e.Value, Stamp: e.Value ? _stamps(e.Key) : null)).ToList();
            lock (_gate)
            {
                var now = _clock();
                foreach (var (path, made, stamp) in stamped)
                {
                    if (!made) _set.AddTakenAway(path, now);
                    else if (stamp is { } st && st != FileStamp.Unknown) _set.AddMade(path, st, now);
                    // Made, then gone again by the end of the run: nothing of it is left to mistake for a new file.
                }
            }
        }

        public void OnStepStarted(string uid) { }
        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error) { }
        public void OnVariableSet(string name, ContentValue value) { }
        public void OnLog(string message) { }
    }

    private DateTimeOffset? LastRunOf(Automation a)
    {
        DateTimeOffset? mem;
        lock (_gate) mem = _lastRun.TryGetValue(a.Id, out var m) ? m : null;
        return mem is null ? a.LastRun : a.LastRun is { } l && l > mem ? l : mem;
    }

    /// <summary>The automation as it is in the library now; null when it is gone or off.</summary>
    private Automation? Current(Guid id) => _services.Library.Automations.FirstOrDefault(x => x.Id == id) is { Enabled: true } a ? a : null;

    /// <summary>Notes the run. False when the automation turned out to be gone or off, so it must not run.</summary>
    private bool RecordRun(Automation a, DateTimeOffset now)
    {
        try
        {
            if (!SaveChange(a, copy => copy.LastRun = now)) return false;
        }
        catch (Exception ex)
        {
            TriggerLog.Write("Couldn't save the last run time: " + ex.Message);
            if (Current(a.Id) is null) return false;
        }
        lock (_gate) _lastRun[a.Id] = now;
        return true;
    }

    /// <summary>
    /// Changes the automation as it is in the library now, and only while it is there and on: one that was deleted never comes back.
    /// Tried twice: when another PC changed it meanwhile, the first try only brings that in. False when there was nothing to change.
    /// </summary>
    private bool SaveChange(Automation a, Action<Automation> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (Current(a.Id) is not { } latest) return false;
            var copy = latest.Clone();
            change(copy);
            try { _services.Library.SaveAutomation(copy, basedOn: latest, keepOther: false); return true; }
            catch (LibraryException) when (attempt == 1) { }
        }
    }

    private void DisableAfterOneShot(Automation a)
    {
        try
        {
            SaveChange(a, copy => copy.Enabled = false);
        }
        catch (Exception ex) { TriggerLog.Write("Couldn't switch off a one-time automation: " + ex.Message); }
    }

    private async Task<bool> ConditionsMetAsync(Automation automation)
    {
        foreach (var c in automation.Conditions)
        {
            var provider = _conditions.Get(c.ConditionId);
            if (provider is null)
            {
                TriggerLog.Write($"Unknown condition '{c.ConditionId}'");
                return false;
            }
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                if (!await provider.IsMetAsync(TriggerConfig.From(c, provider.Descriptor.Parameters), timeout.Token)) return false;
            }
            catch (Exception ex)
            {
                TriggerLog.Write($"Condition '{c.ConditionId}' failed: {ex.Message}");
                return false;
            }
        }
        return true;
    }

    private async Task<RunResult> RunAsync(Shortcut shortcut, ContentValue input, Automation automation, string? description, bool isTest,
        TouchedSet? touched = null)
    {
        RunResult result;
        var observer = touched is null ? null : new TouchedPathsObserver(touched, _gate, _clock, FileStamps, p =>
        {
            IFileQueueFeedback? queue;
            lock (_gate) queue = _queues.GetValueOrDefault(automation.Id);
            return queue?.OfferAgain(p) == true;
        });
        try
        {
            result = await _services.Runner.RunAsync(shortcut.Id, input, new RunOptions { Source = RunSource.Automation, CancellationToken = _cts.Token, Observer = observer });
        }
        catch (Exception ex)
        {
            TriggerLog.Write($"Running '{shortcut.Name}' threw: {ex}");
            result = new RunResult { ShortcutId = shortcut.Id, ShortcutName = shortcut.Name, Source = RunSource.Automation, Status = RunStatus.Failed, ErrorMessage = ex.Message, Started = _clock() };
        }
        // Before the run window closes: what the run made must be known before the folder trigger looks at its events.
        observer?.Commit();

        try
        {
            if (result.Status == RunStatus.Failed)
                _services.Notifications.Show($"{shortcut.Name} didn't finish", result.ErrorMessage ?? "Something went wrong. Open Run History for details.");
            else if (automation.NotifyWhenRun && !isTest && result.Status != RunStatus.Cancelled)
                _services.Notifications.Show(shortcut.Name, description is null ? "It ran automatically." : $"It ran because {Lower(description)}.");
        }
        catch (Exception ex) { TriggerLog.Write("Notification failed: " + ex.Message); }

        try
        {
            AutomationRan?.Invoke(this, new AutomationRanEventArgs
            {
                AutomationId = automation.Id, ShortcutId = shortcut.Id, ShortcutName = shortcut.Name, Description = description, Result = result, IsTest = isTest,
            });
        }
        catch (Exception ex) { TriggerLog.Write("AutomationRan handler failed: " + ex.Message); }
        return result;
    }

    private static string Lower(string s) => s.Length > 0 && char.IsUpper(s[0]) && (s.Length == 1 || !char.IsUpper(s[1])) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    private static string DescribeSeconds(int s) => s % 60 == 0 && s >= 60 ? (s == 60 ? "1 minute" : $"{s / 60} minutes") : PluralAgreement.Fix($"{s} seconds");

    // ---- test now ----------------------------------------------------------------------------

    /// <summary>Runs the automation's shortcut right now with sample trigger input. Ignores pause, cooldown, conditions and "ask first".</summary>
    public async Task<RunResult> TestNowAsync(Guid automationId, CancellationToken ct = default)
    {
        var automation = _services.Library.Automations.FirstOrDefault(a => a.Id == automationId)
            ?? throw new LibraryException("That automation doesn't exist any more.");
        var shortcut = _services.Library.GetById(automation.ShortcutId);
        if (shortcut is null)
            return new RunResult
            {
                ShortcutId = automation.ShortcutId, Source = RunSource.Automation, Status = RunStatus.Failed, Started = _clock(),
                ErrorMessage = "The shortcut this automation runs was deleted. Choose another shortcut for it.",
            };
        // Sample files live in a fresh temp folder that is removed afterwards; real folders and drives are never used.
        using var sandbox = SampleSandbox.Create(_services.Paths);
        var input = SampleInputs.For(automation, _triggers, sandbox);
        return await RunAsync(shortcut, input, automation, "you tested it", isTest: true);
    }

    public void Dispose()
    {
        List<Guid> ids;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _reload?.Dispose();
            ids = _active.Keys.ToList();
            foreach (var id in ids) StopLocked(id);
        }
        if (_started)
        {
            if (_resumedHandler is not null) _env!.Hub.Resumed -= _resumedHandler;
            _services.Library.Changed -= OnLibraryChanged;
            _services.Settings.Changed -= OnSettingsChanged;
        }
        _cts.Cancel();
    }
}
