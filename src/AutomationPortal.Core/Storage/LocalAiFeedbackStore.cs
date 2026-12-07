using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutomationPortal.Core;

/// <summary>Which AI surface produced the result the user rated.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiFeedbackSourceKind
{
    AiDraft,
    ExplainError,
    ExplainShortcut,
    FixDraft,
}

/// <summary>One local thumbs up/down rating for an AI result, with an optional short reason.</summary>
public sealed record AiFeedbackEntry(
    string Id,
    DateTimeOffset Timestamp,
    AiFeedbackSourceKind Source,
    bool Helpful,
    string? Reason = null,
    string? ContextLabel = null);

/// <summary>
/// Stores per-result AI thumbs up/down feedback locally in Automation Portal's data root.
/// Never leaves the PC on its own; viewable and clearable in Settings › Feedback &amp; learning.
/// </summary>
public sealed class LocalAiFeedbackStore
{
    public const int MaxEntries = 200;
    public const int MaxReasonLength = 500;
    public const int MaxContextLabelLength = 120;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _gate = new();
    private readonly string _filePath;

    public LocalAiFeedbackStore(AutomationPortalPaths paths)
        : this(paths.AiFeedbackFile)
    {
    }

    public LocalAiFeedbackStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    /// <summary>Raised when an entry is recorded, updated, or cleared.</summary>
    public event EventHandler? Changed;

    /// <summary>Returns all stored entries, newest first.</summary>
    public IReadOnlyList<AiFeedbackEntry> LoadAll()
    {
        lock (_gate) return ReadEntriesUnsafe();
    }

    /// <summary>Records a new thumbs up/down rating and returns the stored entry.</summary>
    public AiFeedbackEntry Record(AiFeedbackSourceKind source, bool helpful, string? reason = null, string? contextLabel = null, DateTimeOffset? timestamp = null)
    {
        var entry = new AiFeedbackEntry(
            Guid.NewGuid().ToString("N"),
            timestamp ?? DateTimeOffset.UtcNow,
            source,
            helpful,
            Normalize(reason, MaxReasonLength),
            Normalize(contextLabel, MaxContextLabelLength));

        lock (_gate)
        {
            var list = ReadEntriesUnsafe();
            list.Insert(0, entry);
            if (list.Count > MaxEntries) list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            WriteEntriesUnsafe(list);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    /// <summary>Updates the rating and/or optional reason of an existing entry by id. Returns false when not found.</summary>
    public bool Update(string id, bool helpful, string? reason)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var updated = false;
        lock (_gate)
        {
            var list = ReadEntriesUnsafe();
            var idx = list.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (idx < 0) return false;
            list[idx] = list[idx] with
            {
                Helpful = helpful,
                Reason = Normalize(reason, MaxReasonLength),
            };
            WriteEntriesUnsafe(list);
            updated = true;
        }

        if (updated) Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    /// <summary>Removes all stored local AI feedback entries.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_filePath)) File.Delete(_filePath);
                var bak = _filePath + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StoreDiagnostics.Report("Couldn't clear local AI feedback: " + ex.Message, ex);
                throw;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<AiFeedbackEntry> ReadEntriesUnsafe()
    {
        var read = StoreFile.ReadText(_filePath);
        if (read.Status != StoreReadStatus.Ok || string.IsNullOrWhiteSpace(read.Text)) return new List<AiFeedbackEntry>();
        try
        {
            var items = JsonSerializer.Deserialize<List<AiFeedbackEntry>>(read.Text, JsonOptions);
            return items ?? new List<AiFeedbackEntry>();
        }
        catch (JsonException ex)
        {
            StoreDiagnostics.Report("Local AI feedback file was unreadable: " + ex.Message, ex);
            StoreFile.Quarantine(_filePath);
            return new List<AiFeedbackEntry>();
        }
    }

    private void WriteEntriesUnsafe(List<AiFeedbackEntry> list)
    {
        var json = JsonSerializer.Serialize(list, JsonOptions);
        StoreFile.WriteText(_filePath, json);
    }

    private static string? Normalize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
