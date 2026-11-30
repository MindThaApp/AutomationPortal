using System.Text.Json;
using AutomationPortal.Core;

namespace AutomationPortal.PortalTools;

/// <summary>
/// The real backend. Listing and history only read. A run goes through <see cref="ShortcutCommands"/> as an AI caller, so
/// Automation Portal's own request sheet (default Don't run) and request log apply exactly as for any other app, and an
/// "Always allow" never covers an AI. No file paths are passed in or returned.
/// </summary>
public sealed class CommandsToolBackend(ShortcutCommands commands, IShortcutLibrary library, IRunHistory history, ActionRegistry? actions) : IAutomationToolBackend
{
    /// <summary>The caller id AI Portal runs under in Automation Portal's request sheet and log.</summary>
    public const string CallerId = "aiportal";

    public IReadOnlyList<AutomationInfo> List()
    {
        var folders = library.Folders.ToDictionary(f => f.Id, f => f.Name);
        return [.. library.All.Select(s => new AutomationInfo(s.Id, s.Name,
            s.FolderId is { } f && folders.TryGetValue(f, out var n) ? n : null, s.Description, s.Alias,
            ShortcutEffects.Badge(ShortcutEffects.Of(s, actions))))];
    }

    public AutomationInfo? Find(string idOrName)
    {
        var all = List();
        if (Guid.TryParse(idOrName, out var id) && all.FirstOrDefault(a => a.Id == id) is { } byId) return byId;
        var named = all.Where(a => string.Equals(a.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return named[0];
        if (named.Count > 1) return null;
        var alias = all.Where(a => a.Alias is { Length: > 0 } && string.Equals(a.Alias, idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
        return alias.Count == 1 ? alias[0] : null;
    }

    public IReadOnlyList<AutomationRunInfo> History(Guid? automationId, int limit)
        => [.. history.Query(new RunHistoryFilter { ShortcutId = automationId, Limit = limit })
            .Select(r => new AutomationRunInfo(r.RunId, r.ShortcutId, r.ShortcutName, r.Started, r.DurationMs, r.Status.ToString(), r.ErrorMessage, r.OutputPreview, r.Source == RunSource.Ai ? CallerId : r.Source.ToString().ToLowerInvariant()))];

    public async Task<AutomationRunResult> RunAsync(AutomationInfo automation, string? text, CancellationToken ct)
    {
        var request = new PipeRequest
        {
            Kind = "run", Name = automation.Id.ToString("D"), Input = string.IsNullOrEmpty(text) ? null : text, Wait = true, Json = true,
            Ask = true, Source = CallerId, Caller = new CallerInfo { App = "AI Portal", Kind = "ai" },
        };
        var response = await commands.ExecuteAsync(request, ct).ConfigureAwait(false);
        return Parse(response);
    }

    /// <summary>Turns the pipe reply into a run result. A reply that is not a run (not found, not allowed) becomes "not_run" with its reason.</summary>
    internal static AutomationRunResult Parse(PipeResponse response)
    {
        if (!string.IsNullOrWhiteSpace(response.Output))
        {
            try
            {
                using var doc = JsonDocument.Parse(response.Output);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && Str(root, "status") is { } status)
                {
                    var mapped = status switch
                    {
                        "succeeded" or "failed" or "cancelled" or "stopped" => status,
                        "declined" => "declined",
                        "timedOut" => "timed_out",
                        "rateLimited" or "busy" => "busy",
                        _ => "not_run",
                    };
                    var files = new List<RunFile>();
                    if (root.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var f in arr.EnumerateArray())
                            if (Str(f, "path") is { } p && Str(f, "kind") is { } k) files.Add(new RunFile(Path.GetFileName(p), k));
                    long ms = root.TryGetProperty("durationMs", out var d) && d.TryGetInt64(out var v) ? v : 0;
                    return new AutomationRunResult(mapped, Str(root, "output"), Str(root, "error") ?? response.Message, ms, Str(root, "runId"), files);
                }
            }
            catch (JsonException) { }
        }
        return new AutomationRunResult("not_run", null, response.Message ?? "Automation Portal did not run it.", 0, null, []);
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
