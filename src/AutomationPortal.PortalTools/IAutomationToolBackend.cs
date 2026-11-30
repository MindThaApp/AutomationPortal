namespace AutomationPortal.PortalTools;

/// <summary>One automation as the tools show it. <see cref="Badge"/> is the badge text: "No file changes", "Makes copies" or "Changes files".</summary>
public sealed record AutomationInfo(Guid Id, string Name, string? Folder, string? Description, string? Alias, string Badge);

/// <summary>One line of run history.</summary>
public sealed record AutomationRunInfo(string RunId, Guid AutomationId, string Name, DateTimeOffset Started, double DurationMs, string Status, string? Error, string Preview, string Source = "");

/// <summary>How a run request ended. <see cref="Status"/> is "succeeded", "failed", "cancelled", "stopped", "declined", "timed_out", "busy" or "not_run".</summary>
public sealed record AutomationRunResult(string Status, string? Output, string? Error, long DurationMs, string? RunId, IReadOnlyList<RunFile> Files);

/// <summary>A file the run made or changed, by name only. <see cref="Kind"/> is "new", "copy" or "changed".</summary>
public sealed record RunFile(string Name, string Kind);

/// <summary>What the tools need from Automation Portal. Only <see cref="RunAsync"/> can start anything.</summary>
public interface IAutomationToolBackend
{
    IReadOnlyList<AutomationInfo> List();

    /// <summary>Exact id, exact name or exact alias only. Never a partial match, so a run can't land on the wrong automation.</summary>
    AutomationInfo? Find(string idOrName);

    IReadOnlyList<AutomationRunInfo> History(Guid? automationId, int limit);

    /// <summary>Asks Automation Portal to run it as an AI caller. Automation Portal asks the person first.</summary>
    Task<AutomationRunResult> RunAsync(AutomationInfo automation, string? text, CancellationToken ct);
}
