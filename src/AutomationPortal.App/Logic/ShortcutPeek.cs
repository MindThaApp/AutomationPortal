using System.Collections.Concurrent;
using System.Text;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>What Peek found for one step.</summary>
public enum PeekStepKind
{
    /// <summary>The step only reads (find files, filter, count, text, dates), so it ran to see what it finds.</summary>
    Reads,
    /// <summary>The step would change files; what it would do is in <see cref="PeekStep.Changes"/>. It was not run.</summary>
    WouldChange,
    /// <summary>The step decides what happens next (If, Repeat).</summary>
    Flow,
    /// <summary>The step was acted out in memory only (a wait that isn't waited, a value that isn't saved).</summary>
    Simulated,
    /// <summary>The step opens, shows or asks something and doesn't change files; Peek leaves it out.</summary>
    Skipped,
    /// <summary>What the step would do can't be worked out without doing it, so Peek didn't run it.</summary>
    CantPreview,
    /// <summary>The step stopped Peek: it would fail.</summary>
    Failed,
}

/// <summary>Why Peek didn't run a step (<see cref="PeekStepKind.Skipped"/> or <see cref="PeekStepKind.CantPreview"/>).</summary>
public enum PeekReason
{
    None,
    /// <summary>A menu: it asks you to choose, and Peek never asks.</summary>
    AsksToChoose,
    /// <summary>It shows a message or asks a question.</summary>
    ShowsOrAsks,
    /// <summary>It opens or arranges apps, windows or web pages.</summary>
    Opens,
    /// <summary>It plays or controls sound and media.</summary>
    Media,
    /// <summary>It clicks and types in other apps.</summary>
    ControlsApps,
    /// <summary>It uses the internet or an online service.</summary>
    UsesInternet,
    /// <summary>It sends something (mail, a note, a reminder, a share).</summary>
    Sends,
    /// <summary>It changes the clipboard.</summary>
    Clipboard,
    /// <summary>It changes a setting of this PC.</summary>
    Settings,
    /// <summary>It changes files in a way that can't be worked out in advance.</summary>
    ChangesFiles,
    /// <summary>Anything else that reaches outside the shortcut.</summary>
    Outside,
}

/// <summary>One step as Peek saw it: what kind of step, what it would change, and why it wasn't run when it wasn't.</summary>
public sealed record PeekStep(
    int Number,
    string Uid,
    string ActionId,
    string Title,
    PeekStepKind Kind,
    IReadOnlyList<PlannedChange> Changes,
    PeekReason Reason,
    string? Note,
    string? Error,
    int Times,
    int FoundItems,
    bool? Condition);

/// <summary>How a peek ended.</summary>
public enum PeekOutcome
{
    /// <summary>Every step it reached was looked at.</summary>
    Done,
    /// <summary>The shortcut needs something to work on (no input, and it stops when there is none).</summary>
    NeedsInput,
    /// <summary>A step would fail; Peek stopped there.</summary>
    Failed,
    /// <summary>Peek was stopped (the Stop button, or the file picker was closed).</summary>
    Cancelled,
}

/// <summary>Everything one peek found. Nothing was changed to get it.</summary>
public sealed class PeekResult
{
    public required Guid ShortcutId { get; init; }
    public required string ShortcutName { get; init; }
    /// <summary><see cref="ShortcutPeek.Stamp"/> of the shortcut that was peeked; a different stamp now means it was edited since.</summary>
    public required string Stamp { get; init; }
    public required PeekOutcome Outcome { get; init; }
    public required IReadOnlyList<PeekStep> Steps { get; init; }
    public required FileChangePlan Plan { get; init; }
    public string? Error { get; init; }
    public string? FailedStepTitle { get; init; }
    public int? FailedStepNumber { get; init; }

    /// <summary>The steps Peek did not run because what they would do can't be known in advance.</summary>
    public int CantPreviewCount => Steps.Count(s => s.Kind == PeekStepKind.CantPreview);
    /// <summary>How many items would change on disk.</summary>
    public int ChangeCount => Plan.ChangeCount;
    /// <summary>The files and folders picked while peeking, for the real run right after (null or empty when none).</summary>
    public PreviewPicks? Picks => Plan.Picks;
}

/// <summary>
/// "Peek before run": runs a shortcut with the editor's test run (<see cref="RunOptions.DryRun"/>) and the library's preview plan
/// (<see cref="RunOptions.Preview"/>) together, and reports each step it reached. Both are the runner's existing no-change modes:
/// read-only steps run for real, steps that change files only say what they would do (<see cref="IPlansFileChanges"/>), saved values
/// and waits are acted out in memory, and every other step is not run at all. No history, no undo record, no file, clipboard,
/// network, app or setting is touched. This adds no engine of its own; it only listens to the run and groups what it reports by step.
/// </summary>
public static class ShortcutPeek
{
    /// <summary>True when the shortcut has at least one step that would run (not turned off, not a comment).</summary>
    public static bool HasSteps(Shortcut shortcut) =>
        shortcut.Actions.Any(a => !a.Disabled && !a.ActionId.Equals(FlowIds.Comment, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a peek depends on: the steps and what the shortcut does when it has no input. Any edit to either changes it.</summary>
    public static string Stamp(Shortcut shortcut, IShortcutLibrary? library = null)
    {
        var stamp = LinkPolicy.StepsHash(shortcut) + "|" + shortcut.WhenNoInput;
        if (library is null) return stamp;
        var nested = new StringBuilder();
        var seen = new HashSet<Guid> { shortcut.Id };
        Collect(shortcut, library, 1, seen, nested);
        return nested.Length == 0 ? stamp : stamp + "|" + nested;
    }

    /// <summary>Adds the steps hash of every shortcut reachable through Run Shortcut steps, once each, down to the engine's nesting limit.</summary>
    private static void Collect(Shortcut shortcut, IShortcutLibrary library, int depth, HashSet<Guid> seen, StringBuilder into)
    {
        if (depth > ShortcutRunner.MaxDepth) return;
        foreach (var step in shortcut.Actions)
        {
            if (!step.ActionId.Equals(FlowIds.RunShortcut, StringComparison.OrdinalIgnoreCase)) continue;
            if (!step.Parameters.TryGetValue("shortcut", out var value) || value is null) continue;
            if (value is TextValue t && t.Parts.Any(p => p.Var is not null)) continue;   // chosen while running: can't be followed
            var key = value.ToLiteralText();
            if (string.IsNullOrWhiteSpace(key)) continue;
            var target = Guid.TryParse(key, out var id) ? library.GetById(id) : library.FindByName(key);
            target ??= library.FindByName(key);
            if (target is null) { into.Append("missing:").Append(key).Append(';'); continue; }
            if (!seen.Add(target.Id)) continue;
            into.Append(target.Id.ToString("N")).Append(':').Append(LinkPolicy.StepsHash(target)).Append(';');
            Collect(target, library, depth + 1, seen, into);
        }
    }

    private static readonly HashSet<string> FlowSteps = new(StringComparer.OrdinalIgnoreCase) { FlowIds.If, FlowIds.Repeat, FlowIds.RepeatEach };

    /// <summary>Runs the peek. Steps are listed in the order they were first reached; steps never reached aren't listed.</summary>
    public static async Task<PeekResult> RunAsync(IShortcutRunner runner, ActionRegistry actions, Shortcut shortcut, ContentValue input,
        Func<ActionInstance, string?>? describeStep = null, CancellationToken ct = default, IShortcutLibrary? library = null)
    {
        var plan = new FileChangePlan();
        var stamp = Stamp(shortcut, library);
        var watch = new Watch(plan);
        var result = await runner.RunAsync(shortcut, input, new RunOptions
        {
            Source = RunSource.Editor, RecordHistory = false, CancellationToken = ct,
            DryRun = true, Preview = plan, Observer = watch,
        }).ConfigureAwait(false);

        var byUid = shortcut.Actions.GroupBy(a => a.Uid).ToDictionary(g => g.Key, g => g.First());
        var steps = new List<PeekStep>();
        foreach (var uid in watch.Order)
        {
            if (!byUid.TryGetValue(uid, out var step)) continue;   // a nested shortcut's own steps count under the Run Shortcut step
            var seen = watch.Seen[uid];
            steps.Add(Describe(steps.Count + 1, step, seen, actions, describeStep));
        }

        var outcome = result.Status switch
        {
            RunStatus.Failed => PeekOutcome.Failed,
            RunStatus.Cancelled => PeekOutcome.Cancelled,
            RunStatus.Stopped when steps.Count == 0 && input.IsEmpty && shortcut.WhenNoInput == WhenNoInput.StopAndSay => PeekOutcome.NeedsInput,
            _ => PeekOutcome.Done,
        };
        var failed = outcome == PeekOutcome.Failed ? steps.LastOrDefault(s => s.Kind == PeekStepKind.Failed) : null;
        return new PeekResult
        {
            ShortcutId = shortcut.Id, ShortcutName = shortcut.Name, Stamp = stamp, Outcome = outcome, Steps = steps, Plan = plan,
            Error = outcome == PeekOutcome.Failed ? result.ErrorMessage : null,
            FailedStepTitle = failed?.Title, FailedStepNumber = failed?.Number,
        };
    }

    private static PeekStep Describe(int number, ActionInstance step, Seen seen, ActionRegistry actions, Func<ActionInstance, string?>? describeStep)
    {
        var d = actions.Describe(step.ActionId);
        string title = d?.Title ?? step.ActionId;
        try { if (describeStep?.Invoke(step) is { Length: > 0 } sentence && !string.IsNullOrWhiteSpace(sentence)) title = sentence.Trim(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }

        List<PlannedChange> changes;
        lock (seen) changes = seen.Changes.ToList();
        var fileLines = changes.Where(c => c.Kind is not (PlannedChangeKind.CantPreview or PlannedChangeKind.NotRun or PlannedChangeKind.Stopped)).ToList();
        PeekStepKind kind;
        var reason = PeekReason.None;
        if (seen.Error is not null) kind = PeekStepKind.Failed;
        else if (step.ActionId.Equals(FlowIds.Menu, StringComparison.OrdinalIgnoreCase)) { kind = PeekStepKind.CantPreview; reason = PeekReason.AsksToChoose; }
        else if (changes.Any(c => c.Kind == PlannedChangeKind.CantPreview)) { kind = PeekStepKind.CantPreview; reason = ReasonFor(step, d, actions); }
        else if (changes.Any(c => c.Kind == PlannedChangeKind.NotRun)) { kind = PeekStepKind.Skipped; reason = SkipReasonFor(step.ActionId); }
        else if (fileLines.Count > 0 || d?.Category is ActionCategories.FilesAndFolders or ActionCategories.Images or ActionCategories.Pdf && ShortcutEffects.Of(step, actions) is StepEffect.ChangesFiles or StepEffect.MakesCopies)
            kind = PeekStepKind.WouldChange;
        else if (FlowSteps.Contains(step.ActionId)) kind = PeekStepKind.Flow;
        else if (seen.Note is not null) kind = PeekStepKind.Simulated;
        else kind = PeekStepKind.Reads;

        return new PeekStep(number, step.Uid, step.ActionId, title, kind, fileLines, reason, seen.Note, seen.Error, seen.Times, seen.FoundItems,
            step.ActionId.Equals(FlowIds.If, StringComparison.OrdinalIgnoreCase) ? seen.Condition : null);
    }

    /// <summary>Why a step that wasn't run can't be previewed, from what it touches.</summary>
    internal static PeekReason ReasonFor(ActionInstance step, ActionDescriptor? d, ActionRegistry actions)
    {
        if (d is null) return PeekReason.Outside;
        if (ShortcutEffects.Of(step, actions) == StepEffect.ControlsApps) return PeekReason.ControlsApps;
        return d.Category switch
        {
            ActionCategories.Web or ActionCategories.Ai or ActionCategories.WeatherAndLocation => PeekReason.UsesInternet,
            ActionCategories.EmailAndSharing or ActionCategories.NotesAndReminders => PeekReason.Sends,
            ActionCategories.Clipboard => PeekReason.Clipboard,
            ActionCategories.DeviceAndSettings => PeekReason.Settings,
            ActionCategories.KeyboardAndMouse => PeekReason.ControlsApps,
            _ when ShortcutEffects.Of(step, actions) is StepEffect.ChangesFiles or StepEffect.MakesCopies => PeekReason.ChangesFiles,
            _ => PeekReason.Outside,
        };
    }

    /// <summary>Why a step that doesn't change files was left out.</summary>
    internal static PeekReason SkipReasonFor(string actionId) =>
        actionId.StartsWith("ui.", StringComparison.OrdinalIgnoreCase) ? PeekReason.ShowsOrAsks
        : actionId.StartsWith("media.", StringComparison.OrdinalIgnoreCase) ? PeekReason.Media
        : PeekReason.Opens;

    /// <summary>One step's share of the run: how often it ran, what it added to the plan, its note and its error.</summary>
    private sealed class Seen
    {
        public int Times;
        public int Start;
        public readonly List<PlannedChange> Changes = new();
        public string? Note;
        public string? Error;
        public int FoundItems;
        public bool? Condition;
    }

    /// <summary>
    /// Listens to the run. Steps run one after another, so what the plan gained between a step's start and its end is that step's.
    /// Observation only: it never changes the run.
    /// </summary>
    private sealed class Watch : IRunObserver
    {
        private readonly FileChangePlan _plan;
        private readonly object _gate = new();
        public readonly List<string> Order = new();
        public readonly ConcurrentDictionary<string, Seen> Seen = new(StringComparer.Ordinal);

        public Watch(FileChangePlan plan) => _plan = plan;

        public void OnStepStarted(string uid)
        {
            var seen = Seen.GetOrAdd(uid, _ => new Seen());
            lock (_gate) { if (seen.Times == 0) Order.Add(uid); }
            lock (seen) { seen.Times++; seen.Start = _plan.Changes.Count; }
        }

        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error)
        {
            if (!Seen.TryGetValue(uid, out var seen)) return;
            var all = _plan.Changes;
            lock (seen)
            {
                if (seen.Start < all.Count) seen.Changes.AddRange(all.Skip(seen.Start));
                seen.Start = all.Count;
                if (error is not null) seen.Error = error;
                seen.FoundItems += output.OfType<PathItem>().Count();
                if (output.Count == 1) seen.Condition = output.AsBool();
            }
        }

        public void OnStepNote(string uid, string note)
        {
            if (Seen.TryGetValue(uid, out var seen)) lock (seen) seen.Note = note;
        }

        public void OnVariableSet(string name, ContentValue value) { }
        public void OnLog(string message) { }
    }
}
