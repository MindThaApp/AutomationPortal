using System.Text.Json;
using Portal.Tools;

namespace AutomationPortal.PortalTools;

/// <summary>
/// Automation Portal's tools for AI Portal. <c>automation.list</c> and <c>automation.status</c> only read. <c>automation.run</c>
/// starts an automation and so needs the person's approval; the caller asks for it before calling, and Automation Portal asks
/// again itself (default Don't run). No tool takes a path, writes a file, or changes an automation. Whatever an automation
/// prints or is named is data: it is returned in fields marked untrusted and never acted on here.
/// </summary>
public sealed class AutomationToolProvider : IToolProvider
{
    private readonly IAutomationToolBackend _backend;
    private readonly Func<bool> _enabled;

    public AutomationToolProvider(IAutomationToolBackend backend, string appVersion, Func<bool>? enabled = null)
    {
        _backend = backend;
        _enabled = enabled ?? (() => true);
        Manifest = AutomationTools.Manifest(appVersion);
    }

    public ToolManifest Manifest { get; }

    public Task<ToolOutcome> InvokeAsync(string tool, JsonElement args, IProgress<ToolProgress> progress, string job, CancellationToken ct)
    {
        CheckEnabled();
        return Dispatch(tool, args, progress, job, ct);
    }

    private void CheckEnabled()
    {
        if (!_enabled()) throw new ToolCallException(ToolErrorCodes.Unavailable, "Sharing automations with other Portal apps is turned off in Automation Portal.");
    }

    private Task<ToolOutcome> Dispatch(string tool, JsonElement args, IProgress<ToolProgress> progress, string job, CancellationToken ct)
        => tool switch
        {
            AutomationTools.List => Task.FromResult(List(args)),
            AutomationTools.Status => Task.FromResult(Status(args)),
            AutomationTools.Run => RunAsync(args, progress, job, ct),
            _ => throw new ToolCallException(ToolErrorCodes.UnknownTool, "That tool is not offered."),
        };

    private ToolOutcome List(JsonElement args)
    {
        var limit = Int(args, "limit") is { } n ? Math.Clamp(n, 1, AutomationTools.MaxListed) : 50;
        var all = Guard(() => _backend.List());
        var items = all.Take(limit).Select(a => new
        {
            automation = a.Id, name = a.Name, description = a.Description, alias = a.Alias, badge = a.Badge,
        }).ToArray();
        return ToolOutcome.Of(new
        {
            automations = items,
            total = all.Count,
            message = items.Length == 0 ? "No automations yet. Make one in Automation Portal." : null,
            untrusted_fields = new[] { "name", "description", "alias" },
            note = AutomationTools.UntrustedNote,
        });
    }

    private ToolOutcome Status(JsonElement args)
    {
        var limit = Int(args, "limit") is { } n ? Math.Clamp(n, 1, AutomationTools.MaxHistory) : 10;
        Guid? id = null;
        if (Text(args, "automation") is { } name)
        {
            var found = Guard(() => _backend.Find(name.Trim()))
                ?? throw new ToolCallException(ToolErrorCodes.NotFound, "Automation Portal has no automation with that id or name.");
            id = found.Id;
        }
        var runs = Guard(() => _backend.History(id, AutomationTools.MaxHistory * 20))
            .Where(r => r.Source == "aiportal").Take(limit).Select(r => new
        {
            run = r.RunId, automation = r.AutomationId, name = r.Name, started = r.Started.ToString("O"),
            duration_ms = (long)r.DurationMs, status = r.Status.ToLowerInvariant(), error = Clip(NoPaths(r.Error)),
        }).ToArray();
        return ToolOutcome.Of(new
        {
            runs,
            message = runs.Length == 0 ? "No runs yet." : null,
            untrusted_fields = new[] { "name", "error" },
            note = AutomationTools.UntrustedNote,
        });
    }

    private async Task<ToolOutcome> RunAsync(JsonElement args, IProgress<ToolProgress> progress, string job, CancellationToken ct)
    {
        var name = Text(args, "automation")?.Trim();
        if (string.IsNullOrEmpty(name)) throw new ToolCallException(ToolErrorCodes.InvalidArgs, "Name the automation by its id or exact name.");
        var text = Text(args, "text");
        if (text is { Length: > AutomationTools.MaxTextChars }) throw new ToolCallException(ToolErrorCodes.InvalidArgs, "That input text is too long.");
        if (text is not null && LooksLikePath(text)) throw new ToolCallException(ToolErrorCodes.InvalidArgs, "The input text can't be a file path. Automations run from AI Portal only take text.");
        var automation = Guard(() => _backend.Find(name))
            ?? throw new ToolCallException(ToolErrorCodes.NotFound, "Automation Portal has no automation with that id or name.");

        progress.Report(new ToolProgress(job, null, "Waiting for the person to allow it in Automation Portal"));
        AutomationRunResult result;
        CheckEnabled();
        try
        {
            result = await _backend.RunAsync(automation, text, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new ToolCallException(ToolErrorCodes.Unavailable, "Automation Portal could not start that just now. Try again.", retryable: true);
        }

        var ran = result.Status is "succeeded" or "failed" or "cancelled" or "stopped";
        var truncated = result.Output is { } full && full.Length > AutomationTools.MaxOutputChars;
        var output = truncated ? ClipAt(result.Output!, AutomationTools.MaxOutputChars) : result.Output;
        return ToolOutcome.Of(new
        {
            automation = automation.Id, name = automation.Name, ran, status = result.Status, output,
            output_truncated = truncated,
            error = Clip(result.Error), duration_ms = result.DurationMs, run = result.RunId,
            files = result.Files.Take(50).Select(f => new { name = f.Name, kind = f.Kind }).ToArray(),
            badge = automation.Badge,
            untrusted_fields = new[] { "name", "output", "error", "files" },
            note = AutomationTools.UntrustedNote,
        });
    }

    private static T Guard<T>(Func<T> work)
    {
        try { return work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new ToolCallException(ToolErrorCodes.Unavailable, "Automation Portal could not read its library just now. Try again.", retryable: true);
        }
    }

    private static bool LooksLikePath(string text)
    {
        var t = text.Trim().Trim('"');
        if (t.Length < 3 || t.Contains('\n')) return false;
        return (t[1] == ':' && (t[2] == '\\' || t[2] == '/')) || t.StartsWith(@"\\") || t.StartsWith("//");
    }

    private static readonly System.Text.RegularExpressions.Regex RootedPath = new(
        @"(?:[A-Za-z]:[\\/]|\\\\)[^\s""'<>|*?]*[\\/]([^\\/\s""'<>|*?]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string? NoPaths(string? v) => v is null ? null : RootedPath.Replace(v, "$1");

    private static string? Clip(string? v) => v is null ? null : ClipAt(v, AutomationTools.MaxPreviewChars);

    private static string ClipAt(string v, int max)
    {
        if (v.Length <= max) return v;
        if (char.IsHighSurrogate(v[max - 1])) max--;
        return v[..max];
    }

    private static string? Text(JsonElement args, string name)
        => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement args, string name)
        => args.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : null;
}
