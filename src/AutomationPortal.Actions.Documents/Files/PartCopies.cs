using System.Collections.Concurrent;
using System.Text.Json;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Notes the temporary name of every copy while it is being made. When the app is closed or the power fails in between, the next
/// start names what is left, which can be large. It is never deleted: only the user can tell whether it is still of use.
/// </summary>
internal static class PartCopies
{
    private const string Prefix = "copying-", Extension = ".json";

    private sealed record Note(string Copy, string? Volume);

    private static readonly ConcurrentDictionary<string, FileStream> Open = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="bytes">Its size when known. The note for a big copy is written through to the disk; for a small one that would take longer than the copy.</param>
    public static void Begin(FileJournal? store, string copy, long bytes = long.MaxValue)
    {
        if (store is null) return;
        try
        {
            Directory.CreateDirectory(store.Folder);
            var note = new FileStream(Path.Combine(store.Folder, Prefix + Guid.NewGuid().ToString("N") + Extension), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            Open[copy] = note;
            var full = Path.GetFullPath(copy);
            JsonSerializer.Serialize(note, new Note(full, PathSafety.VolumeOf(Path.GetDirectoryName(full)!)));
            note.Flush(flushToDisk: bytes >= 16 * 1024 * 1024);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreDiagnostics.Report("Couldn't note a copy that is being made: " + ex.Message, ex);
        }
    }

    /// <summary>The copy has its real name or was removed. When it couldn't be removed the note stays, and the next start names it.</summary>
    /// <param name="told">The user was already told where it is.</param>
    public static void End(string copy, bool told = false)
    {
        if (!Open.TryRemove(copy, out var note)) return;
        var path = note.Name;
        note.Dispose();
        if (!told && (File.Exists(copy) || Directory.Exists(copy))) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Tests only: leaves the note as a crash would.</summary>
    internal static void Abandon(string copy) { if (Open.TryRemove(copy, out var note)) note.Dispose(); }

    /// <summary>A sentence for each unfinished copy that is still there. Each is named once.</summary>
    public static IEnumerable<string> Name(DirectoryInfo folder)
    {
        var told = new List<string>();
        foreach (var file in folder.GetFiles(Prefix + "*" + Extension))
        {
            try
            {
                bool finished;
                // A copy that is still being made holds its note open, so this fails and the note is left alone.
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Note? note;
                    try { note = JsonSerializer.Deserialize<Note>(stream); }
                    catch (JsonException) { note = null; }
                    if (note is null || !FileUndo.SafePath(note.Copy) || !PathSafety.IsWorkInProgressName(note.Copy)) finished = true;
                    else if (File.Exists(note.Copy) || Directory.Exists(note.Copy))
                    {
                        told.Add(Strings.Format("Transfer_Message_PartCopyLeft", note.Copy));
                        finished = true;
                    }
                    else finished = ReplacedItems.Connected(note.Copy, note.Volume);
                }
                if (finished) File.Delete(file.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return told;
    }
}
