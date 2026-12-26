namespace AutomationPortal.App.Logic;

/// <summary>What the Peek card is showing.</summary>
public enum PeekState
{
    /// <summary>Peek is running the shortcut in its no-change mode.</summary>
    Previewing,
    /// <summary>Peek looked at every step it reached.</summary>
    Ready,
    /// <summary>Peek is done, but some steps can't be previewed, so the list may not be everything.</summary>
    ReadyIncomplete,
    /// <summary>The shortcut has no steps that would run.</summary>
    NothingToPreview,
    /// <summary>The shortcut stops when it has no input, so Peek had nothing to look at.</summary>
    NeedsInput,
    /// <summary>A step would fail; Peek stopped there.</summary>
    Failed,
    /// <summary>Peek was stopped before it finished (Stop, or the file picker was closed).</summary>
    Cancelled,
    /// <summary>The shortcut was edited after the peek; Run for real waits for a new peek.</summary>
    ChangedSincePeek,
    /// <summary>The shortcut was deleted.</summary>
    ShortcutGone,
    /// <summary>The shortcut is running right now.</summary>
    RunningNow,
}

/// <summary>A control on the card.</summary>
public enum PeekAction { RunForReal, Stop, PeekAgain, Edit, Close }

/// <summary>
/// The facts the card is in. <paramref name="Outcome"/> is null while no peek has finished.
/// <paramref name="ShortcutName"/> is null when the shortcut is gone from the library.
/// </summary>
public sealed record PeekInput(
    string? ShortcutName,
    bool HasSteps,
    bool Previewing,
    PeekOutcome? Outcome,
    int ChangeCount,
    int CantPreviewCount,
    string? Error,
    string? FailedStepTitle,
    int? FailedStepNumber,
    bool ChangedSincePeek,
    bool RunningNow);

/// <summary>One button: whether it shows, whether it works now, its label and the tooltip that says what it does or why it can't.</summary>
public sealed record PeekControl(PeekAction Action, bool Visible, bool Enabled, string Label, string Tip);

public sealed record PeekModel(
    PeekState State,
    string Title,
    string StatusLine,
    /// <summary>The status names a problem (shown in the caution colour).</summary>
    bool IsCaution,
    PeekAction Primary,
    /// <summary>Every button, the primary one first, in the order they show.</summary>
    IReadOnlyList<PeekControl> Controls,
    /// <summary>The step list is shown.</summary>
    bool ShowSteps,
    /// <summary>The error details box with Copy details is shown.</summary>
    bool ShowDetails,
    /// <summary>The thin progress bar is shown.</summary>
    bool ShowProgress)
{
    public PeekControl Control(PeekAction a) => Controls.First(c => c.Action == a);
}

/// <summary>
/// The one state model of the Peek card ("Peek before run"): each state has one status line naming its real cause, one primary
/// action, and only the controls that work in it (the rest are hidden, or disabled with the reason in the tooltip). Pure, so every
/// state is unit tested. Nothing in any state changes a file: only Run for real runs the shortcut, through the normal run.
/// </summary>
public static class PeekStateModel
{
    public static PeekState StateOf(PeekInput i)
    {
        if (i.ShortcutName is null) return PeekState.ShortcutGone;
        if (!i.HasSteps) return PeekState.NothingToPreview;
        if (i.Previewing) return PeekState.Previewing;
        if (i.Outcome is null) return PeekState.Cancelled;
        if (i.ChangedSincePeek) return PeekState.ChangedSincePeek;
        if (i.RunningNow) return PeekState.RunningNow;
        return i.Outcome switch
        {
            PeekOutcome.NeedsInput => PeekState.NeedsInput,
            PeekOutcome.Failed => PeekState.Failed,
            PeekOutcome.Cancelled => PeekState.Cancelled,
            _ => i.CantPreviewCount > 0 ? PeekState.ReadyIncomplete : PeekState.Ready,
        };
    }

    public static PeekModel Evaluate(PeekInput i)
    {
        var state = StateOf(i);
        var name = i.ShortcutName ?? "";
        var title = i.ShortcutName is null ? Strings.Get("Peek_Menu") : Strings.Format("Peek_Title", name);
        var status = state switch
        {
            PeekState.Previewing => Strings.Format("Peek_Status_Previewing", name),
            PeekState.Ready when i.ChangeCount == 0 => Strings.Get("Peek_Status_ReadyNone"),
            PeekState.Ready => Strings.Format("Peek_Status_Ready", Items(i.ChangeCount)),
            PeekState.ReadyIncomplete => Strings.Format("Peek_Status_Incomplete", Steps(i.CantPreviewCount)),
            PeekState.NothingToPreview => Strings.Format("Peek_Status_Empty", name),
            PeekState.NeedsInput => Strings.Format("Peek_Status_NeedsInput", name),
            PeekState.Failed when i.FailedStepNumber is { } n && i.FailedStepTitle is { Length: > 0 } t =>
                Strings.Format("Peek_Status_Failed", n, t, Sentence(i.Error)),
            PeekState.Failed => Strings.Format("Peek_Status_FailedNoStep", Sentence(i.Error)),
            PeekState.Cancelled => Strings.Get("Peek_Status_Cancelled"),
            PeekState.ChangedSincePeek => Strings.Format("Peek_Status_Changed", name),
            PeekState.ShortcutGone => Strings.Get("Peek_Status_Gone"),
            _ => Strings.Format("Peek_Status_Running", name),
        };
        var caution = state is PeekState.ReadyIncomplete or PeekState.Failed or PeekState.ChangedSincePeek or PeekState.NeedsInput or PeekState.ShortcutGone;
        var primary = state switch
        {
            PeekState.Previewing => PeekAction.Stop,
            PeekState.Ready or PeekState.ReadyIncomplete => PeekAction.RunForReal,
            PeekState.NothingToPreview or PeekState.NeedsInput or PeekState.Failed => PeekAction.Edit,
            PeekState.Cancelled or PeekState.ChangedSincePeek => PeekAction.PeekAgain,
            _ => PeekAction.Close,
        };

        // Run for real: works once a peek has finished on the shortcut as it is now and it isn't running.
        var (runVisible, runEnabled, runTip) = state switch
        {
            PeekState.Ready => (true, true, Strings.Get("Peek_RunForReal_Tip")),
            PeekState.ReadyIncomplete => (true, true, Strings.Get("Peek_RunForReal_TipIncomplete")),
            PeekState.Failed => (true, true, Strings.Get("Peek_RunForReal_TipFailed")),
            PeekState.Previewing => (true, false, Strings.Get("Peek_RunForReal_TipWait")),
            PeekState.ChangedSincePeek => (true, false, Strings.Get("Peek_RunForReal_TipChanged")),
            PeekState.RunningNow => (true, false, Strings.Get("Peek_RunForReal_TipRunning")),
            _ => (false, false, Strings.Get("Peek_RunForReal_Tip")),
        };
        var againVisible = state is PeekState.Ready or PeekState.ReadyIncomplete or PeekState.Failed or PeekState.Cancelled or PeekState.ChangedSincePeek;
        var editVisible = state is not PeekState.ShortcutGone;

        var all = new List<PeekControl>
        {
            new(PeekAction.RunForReal, runVisible, runEnabled, Strings.Get("Peek_RunForReal"), runTip),
            new(PeekAction.Stop, state == PeekState.Previewing, state == PeekState.Previewing, Strings.Get("Peek_Stop"), Strings.Get("Peek_Stop_Tip")),
            new(PeekAction.PeekAgain, againVisible, againVisible, Strings.Get("Peek_Again"), Strings.Get("Peek_Again_Tip")),
            new(PeekAction.Edit, editVisible, editVisible, Strings.Get("Peek_Edit"), Strings.Get("Peek_Edit_Tip")),
            new(PeekAction.Close, primary == PeekAction.Close, primary == PeekAction.Close, Strings.Get("Peek_Close"), Strings.Get("Peek_Close_Tip")),
        };
        var ordered = all.Where(c => c.Action == primary).Concat(all.Where(c => c.Action != primary)).ToList();

        var showSteps = state is PeekState.Ready or PeekState.ReadyIncomplete or PeekState.Failed or PeekState.ChangedSincePeek or PeekState.RunningNow;
        return new PeekModel(state, title, status, caution, primary, ordered, showSteps, state == PeekState.Failed, state == PeekState.Previewing);
    }

    /// <summary>
    /// Where focus goes when a peek has finished: null means the card's close button, which is used whenever the primary action
    /// would run the shortcut for real (so the key that opened the peek, or key-repeat, can't start a run); otherwise the primary action.
    /// </summary>
    public static PeekAction? InitialFocusAfterPeek(PeekModel model) => model.Primary == PeekAction.RunForReal ? null : model.Primary;

    public static string Items(int n) => n == 1 ? Strings.Get("Peek_Items_One") : Strings.Format("Peek_Items_Many", n);
    public static string Steps(int n) => n == 1 ? Strings.Get("Peek_Steps_One") : Strings.Format("Peek_Steps_Many", n);

    /// <summary>The error as a sentence that ends with a full stop, so the status line reads on.</summary>
    private static string Sentence(string? error)
    {
        var e = (error ?? "").Trim();
        if (e.Length == 0) return "";
        return e.EndsWith('.') || e.EndsWith('!') || e.EndsWith('?') ? e : e + ".";
    }

    /// <summary>The line under a step: what kind of step it is and what Peek did with it.</summary>
    public static string StepLine(PeekStep s) => s.Kind switch
    {
        PeekStepKind.Reads when s.FoundItems > 0 => Strings.Format("Peek_Kind_Found", Items(s.FoundItems)),
        PeekStepKind.Reads => Strings.Get("Peek_Kind_Reads"),
        PeekStepKind.WouldChange when s.Changes.Count == 0 => Strings.Get("Peek_Kind_NoChange"),
        PeekStepKind.WouldChange => Strings.Get("Peek_Kind_Changes"),
        PeekStepKind.Flow when s.Condition is true => Strings.Get("Peek_Kind_IfTrue"),
        PeekStepKind.Flow when s.Condition is false => Strings.Get("Peek_Kind_IfFalse"),
        PeekStepKind.Flow => Strings.Get("Peek_Kind_Flow"),
        PeekStepKind.Simulated => s.Note ?? Strings.Get("Peek_Kind_Flow"),
        PeekStepKind.Skipped => Strings.Format("Peek_Kind_Skipped", Reason(s.Reason)),
        PeekStepKind.CantPreview => Strings.Format("Peek_Kind_CantPreview", Reason(s.Reason)),
        _ => Strings.Format("Peek_Kind_Failed", s.Error ?? ""),
    };

    public static string Reason(PeekReason r) => Strings.Get("Peek_Reason_" + (r == PeekReason.None ? PeekReason.Outside : r));

    /// <summary>The change lines of a step, at most <paramref name="max"/>, then "…and N more".</summary>
    public static IReadOnlyList<string> ChangeLines(PeekStep s, int max = 40)
    {
        var lines = s.Changes.Take(max).Select(c => c.Describe()).ToList();
        if (s.Changes.Count > max) lines.Add(Strings.Format("Peek_More", s.Changes.Count - max));
        return lines;
    }

    /// <summary>Plain text of a peek for Copy details: the status, then every step with its lines.</summary>
    public static string Details(PeekModel model, PeekResult? result)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(model.Title).AppendLine(model.StatusLine);
        if (result is null) return sb.ToString().TrimEnd();
        if (result.Error is { Length: > 0 } err) sb.AppendLine().AppendLine(err);
        foreach (var s in result.Steps)
        {
            sb.AppendLine().Append(s.Number).Append(". ").AppendLine(s.Title).Append("   ").AppendLine(StepLine(s));
            foreach (var line in ChangeLines(s)) sb.Append("   ").AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }
}
