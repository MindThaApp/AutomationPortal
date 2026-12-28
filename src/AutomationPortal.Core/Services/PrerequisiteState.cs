namespace AutomationPortal.Core;

/// <summary>Honest lifecycle and readiness state for a screen or feature that depends on a prerequisite.</summary>
public enum PrerequisiteStatus
{
    Ready = 0,
    Checking,
    NotInstalled,
    NotRunning,
    ControlOff,
    PermissionNeeded,
    NotAnswering,
    ComingSoon,
    Unavailable,
}

/// <summary>Single fixing or next-step action appropriate for a <see cref="PrerequisiteStatus"/>.</summary>
public enum PrerequisiteAction
{
    None = 0,
    Install,
    Start,
    Open,
    OpenSettings,
    Allow,
    Retry,
}

/// <summary>Evaluated presentation state for a prerequisite row or screen: one honest status line and one action.</summary>
public sealed record PrerequisiteEvaluation(
    PrerequisiteStatus Status,
    string StatusLine,
    PrerequisiteAction Action,
    string? ActionLabel,
    bool IsActionAvailable);

/// <summary>
/// Pure, testable state model for screens and rows that depend on prerequisites.
/// Guarantees one plain-language status line and at most one clear fixing action per state.
/// </summary>
public static class PrerequisiteState
{
    /// <summary>Evaluates a prerequisite status into one honest status line and one action.</summary>
    public static PrerequisiteEvaluation Evaluate(
        PrerequisiteStatus status,
        string? detail = null,
        string? fixDetail = null,
        bool canInstall = false,
        bool canStart = false,
        bool canOpen = false,
        bool canOpenSettings = false,
        bool canAllow = false,
        bool canRetry = false)
    {
        var extra = Clean(detail);
        var fix = Clean(fixDetail);

        var (headline, action, label) = status switch
        {
            PrerequisiteStatus.Ready => (
                "Ready",
                canOpen ? PrerequisiteAction.Open : PrerequisiteAction.None,
                canOpen ? "Open" : null),

            PrerequisiteStatus.Checking => (
                "Checking",
                PrerequisiteAction.None,
                null),

            PrerequisiteStatus.NotInstalled => (
                "Not installed",
                canInstall ? PrerequisiteAction.Install : PrerequisiteAction.None,
                canInstall ? "Get it" : null),

            PrerequisiteStatus.NotRunning => (
                "Not running",
                canStart ? PrerequisiteAction.Start : canOpen ? PrerequisiteAction.Open : PrerequisiteAction.None,
                canStart ? "Start" : canOpen ? "Open" : null),

            PrerequisiteStatus.ControlOff => (
                "Control off",
                canOpenSettings ? PrerequisiteAction.OpenSettings : canOpen ? PrerequisiteAction.Open : PrerequisiteAction.None,
                canOpenSettings ? "Open settings" : canOpen ? "Open" : null),

            PrerequisiteStatus.PermissionNeeded => (
                "Permission needed",
                canAllow ? PrerequisiteAction.Allow : canOpenSettings ? PrerequisiteAction.OpenSettings : PrerequisiteAction.None,
                canAllow ? "Allow" : canOpenSettings ? "Open settings" : null),

            PrerequisiteStatus.NotAnswering => (
                "Didn't answer",
                canRetry ? PrerequisiteAction.Retry : canOpen ? PrerequisiteAction.Open : PrerequisiteAction.None,
                canRetry ? "Check again" : canOpen ? "Open" : null),

            PrerequisiteStatus.ComingSoon => (
                "Coming soon",
                PrerequisiteAction.None,
                null),

            _ => (
                "Not available",
                canRetry ? PrerequisiteAction.Retry : PrerequisiteAction.None,
                canRetry ? "Check again" : null),
        };

        var statusLine = BuildStatusLine(status, headline, extra, fix);
        return new PrerequisiteEvaluation(
            Status: status,
            StatusLine: statusLine,
            Action: action,
            ActionLabel: label,
            IsActionAvailable: action != PrerequisiteAction.None);
    }

    /// <summary>Joins a short status headline with a plain-language detail or fix note.</summary>
    public static string BuildStatusLine(PrerequisiteStatus status, string headline, string? detail, string? fixDetail)
    {
        var head = EnsurePeriodFree(Clean(headline) ?? "Not available");
        var body = status is PrerequisiteStatus.ControlOff or PrerequisiteStatus.PermissionNeeded
            ? Clean(fixDetail) ?? Clean(detail)
            : Clean(detail) ?? Clean(fixDetail);

        return body is null ? head : $"{head}. {body}";
    }

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim();
    }

    private static string EnsurePeriodFree(string text) => text.TrimEnd('.');
}
