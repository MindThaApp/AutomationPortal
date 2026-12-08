using System.Text.Json;
using AutomationPortal.Core;

namespace AutomationPortal.App.Services;

public sealed record IncompleteStoreClick(string Operation, string? StoreId, DateTimeOffset StartedUtc);

/// <summary>
/// Write-ahead marker recorded before invoking Microsoft Store purchase UI and cleared once the Store call finishes,
/// so an unexpected termination inside the Store sheet can be diagnosed on the next launch.
/// </summary>
public sealed class StoreClickMarker
{
    private readonly string _path;

    public StoreClickMarker(string localRoot)
    {
        _path = Path.Combine(localRoot, "store-click-started.json");
    }

    public void MarkStarted(string operation, string? storeId = null)
    {
        if (string.IsNullOrWhiteSpace(operation)) return;
        try
        {
            var payload = JsonSerializer.Serialize(new MarkerRecord(operation, storeId, DateTimeOffset.UtcNow));
            AtomicFile.WriteAllText(_path, payload);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Store click marker write failed: " + ex.Message);
        }
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(_path)) AtomicFile.WriteAllText(_path, string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Store click marker clear failed: " + ex.Message);
        }
    }

    public IncompleteStoreClick? TryConsumeIncomplete()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var json = File.ReadAllText(_path);
            Clear();
            if (string.IsNullOrWhiteSpace(json)) return null;
            var rec = JsonSerializer.Deserialize<MarkerRecord>(json);
            if (rec is null || string.IsNullOrWhiteSpace(rec.Operation)) return null;
            return new IncompleteStoreClick(rec.Operation, rec.StoreId, rec.StartedUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Clear();
            return null;
        }
    }

    private sealed record MarkerRecord(string Operation, string? StoreId, DateTimeOffset StartedUtc);
}
