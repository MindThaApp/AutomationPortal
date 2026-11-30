using System.Text.Json;
using System.Text.Json.Nodes;

namespace Portal.Tools;

public static class PortalTools
{
    /// <summary>The highest protocol this copy speaks. 2 adds import and export of files.</summary>
    public const int ProtocolVersion = 2;

    /// <summary>The first protocol with import and export.</summary>
    public const int FilesProtocol = 2;

    /// <summary>Largest frame either side accepts. Files never travel in frames.</summary>
    public const int MaxFrameBytes = 1024 * 1024;

    public const int MaxManifestBytes = 256 * 1024;

    public const int MaxTools = 64;

}

/// <summary>What running a tool can do to the person's things.</summary>
public enum SideEffect
{
    /// <summary>Looks only.</summary>
    Read,

    /// <summary>Makes new files or items; never changes existing ones.</summary>
    Create,

    /// <summary>Changes or moves existing things.</summary>
    Modify,
}

public static class SideEffects
{
    public static string ToWire(this SideEffect e) => e switch
    {
        SideEffect.Read => "read",
        SideEffect.Create => "create",
        _ => "modify",
    };

    public static SideEffect? Parse(string? s) => s switch
    {
        "read" => SideEffect.Read,
        "create" => SideEffect.Create,
        "modify" => SideEffect.Modify,
        _ => null,
    };
}

public sealed record ToolDescriptor(
    string Name,
    string Title,
    string Description,
    SideEffect SideEffect,
    JsonElement Parameters,
    bool LongRunning = false,
    IReadOnlyList<string>? Outputs = null,
    bool Available = true,
    long? MaxImportBytes = null);

public sealed record ToolManifest(string App, string AppName, string AppVersion, int Protocol, IReadOnlyList<ToolDescriptor> Tools)
{
    public ToolDescriptor? Find(string name) => Tools.FirstOrDefault(t => t.Name == name);
}

/// <summary>A file by handle. Paths never appear here.</summary>
public sealed record FileRef(string App, string Id, string? Name = null, string? MediaType = null, long? Bytes = null)
{
    public string Handle => $"{App}/{Id}";

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["app"] = App, ["id"] = Id };
        if (Name is not null) o["name"] = Name;
        if (MediaType is not null) o["media_type"] = MediaType;
        if (Bytes is not null) o["bytes"] = Bytes;
        return o;
    }

    public static FileRef? FromJson(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var app = Json.Str(e, "app");
        var id = Json.Str(e, "id");
        if (string.IsNullOrEmpty(app) || string.IsNullOrEmpty(id)) return null;
        long? bytes = e.TryGetProperty("bytes", out var b) && b.TryGetInt64(out var bv) ? bv : null;
        return new FileRef(app, id, Json.Str(e, "name"), Json.Str(e, "media_type"), bytes);
    }

    /// <summary>Parses "app/id".</summary>
    public static FileRef? FromHandle(string? handle)
    {
        if (string.IsNullOrEmpty(handle)) return null;
        var slash = handle.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == handle.Length - 1) return null;
        return new FileRef(handle[..slash], handle[(slash + 1)..]);
    }
}

public static class ToolErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string UnknownTool = "unknown_tool";
    public const string InvalidArgs = "invalid_args";
    public const string NotFound = "not_found";
    public const string Busy = "busy";
    public const string Unavailable = "unavailable";
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
    public const string TooLarge = "too_large";
    public const string UnsupportedProtocol = "unsupported_protocol";
    public const string Forbidden = "forbidden";
}

public sealed record ToolError(string Code, string Message, bool Retryable = false);

public sealed record ToolProgress(string Job, double? Fraction, string? Stage);

public enum JobState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>The latest known state of a job: running with progress, or ended with output or an error.</summary>
public sealed record JobSnapshot(string Job, JobState State, ToolProgress? Progress = null, JsonElement? Output = null,
    IReadOnlyList<FileRef>? Files = null, ToolError? Error = null)
{
    public bool IsEnded => State != JobState.Running;
}

/// <summary>What a provider hands back when a tool finishes.</summary>
public sealed record ToolOutcome(JsonElement Output, IReadOnlyList<FileRef> Files)
{
    public static ToolOutcome Of(object output, params FileRef[] files)
        => new(JsonSerializer.SerializeToElement(output), files);
}

/// <summary>A tool call the provider refused or that failed. The code is one of <see cref="ToolErrorCodes"/>.</summary>
public sealed class ToolCallException(ToolError error) : Exception(error.Message)
{
    public ToolError Error { get; } = error;

    public ToolCallException(string code, string message, bool retryable = false) : this(new ToolError(code, message, retryable))
    {
    }
}

/// <summary>The peer broke the protocol (bad frame, oversized, wrong shape).</summary>
public sealed class ToolProtocolException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

internal static class Json
{
    public static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Bool(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static JsonElement Parse(string text)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
        return doc.RootElement.Clone();
    }
}
