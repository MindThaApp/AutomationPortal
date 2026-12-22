using System.Collections.Concurrent;
using System.Text.Json;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Keeps track of an item that is moved aside while another takes its place. The note is on disk before the item is renamed and goes
/// away once the item is in the Recycle Bin or has a proper name again. If the app is closed or the power fails in between, the next
/// start or file step finds the note, gives the item its name back, and says so. Items are only ever renamed here, never deleted.
/// </summary>
public static class ReplacedItems
{
    internal const string Marker = ".autoportal-old-";
    private const string Prefix = "aside-", Extension = ".json";

    private sealed record Note(string Aside, string Target);

    /// <summary>Notes of replaces going on in this process, held open so another process can tell they are in use.</summary>
    private static readonly ConcurrentDictionary<string, FileStream> Open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes the note that <paramref name="target"/> is about to be renamed to <paramref name="aside"/>.</summary>
    internal static void Begin(FileJournal? store, string aside, string target)
    {
        if (store is null) return;
        try
        {
            Directory.CreateDirectory(store.Folder);
            var note = new FileStream(Path.Combine(store.Folder, Prefix + Guid.NewGuid().ToString("N") + Extension), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            Open[aside] = note;
            JsonSerializer.Serialize(note, new Note(Path.GetFullPath(aside), Path.GetFullPath(target)));
            note.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreDiagnostics.Report("Couldn't note a file that is being replaced: " + ex.Message, ex);
        }
    }

    /// <summary>The replace is over. The note goes, unless the item still has its temporary name: then the next start tries again.</summary>
    internal static void End(string aside)
    {
        if (!Open.TryRemove(aside, out var note)) return;
        var path = note.Name;
        note.Dispose();
        if (File.Exists(aside) || Directory.Exists(aside)) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Tests only: leaves the note as a crash would.</summary>
    internal static void Abandon(string aside) { if (Open.TryRemove(aside, out var note)) note.Dispose(); }

    /// <summary>
    /// Gives items that an interrupted run left under a temporary name their own name back, or "name (replaced)" when that is taken.
    /// Returns a sentence for each, for the user.
    /// </summary>
    public static IReadOnlyList<string> Recover(FileJournal store)
    {
        var told = new List<string>();
        try
        {
            var folder = new DirectoryInfo(store.Folder);
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return told;
            foreach (var file in folder.GetFiles(Prefix + "*" + Extension))
                if (RecoverOne(file.FullName) is { } text) told.Add(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return told;
    }

    private static string? RecoverOne(string notePath)
    {
        string? text = null;
        var finished = false;
        try
        {
            // A replace that is still going on holds its note open, so this fails and the note is left alone.
            using (var stream = new FileStream(notePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Note? note;
                try { note = JsonSerializer.Deserialize<Note>(stream); }
                catch (JsonException) { note = null; }   // cut short while it was written: nothing had been renamed yet
                if (note is null || !Valid(note)) finished = true;
                else if (File.Exists(note.Aside) || Directory.Exists(note.Aside))
                {
                    TestRootGuard.Check(note.Target);
                    var dir = Path.GetDirectoryName(note.Target)!;
                    var name = Path.GetFileName(note.Target);
                    var where = Transfer.RestoreAside(note.Aside, note.Target, dir);
                    finished = where != note.Aside;
                    text = where is null ? Strings.Format("Transfer_Message_InterruptedPutBack", name, dir)
                        : Strings.Format("Transfer_Message_InterruptedKept", name, dir, where);
                }
                // Gone: it reached the Recycle Bin or was put back. A drive that isn't connected now is looked at again later.
                else finished = Directory.Exists(Path.GetDirectoryName(note.Aside));
            }
            if (finished) File.Delete(notePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
        return text;
    }

    /// <summary>The note lies in a folder the user can write to, so only a rename this app itself would make is accepted.</summary>
    private static bool Valid(Note note)
    {
        if (!FileUndo.SafePath(note.Aside) || !FileUndo.SafePath(note.Target)) return false;
        var start = note.Target.TrimEnd('\\') + Marker;
        if (!note.Aside.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return false;
        var id = note.Aside[start.Length..];
        return id.Length == 8 && id.All(char.IsAsciiHexDigit) && !PathSafety.IsProtected(note.Target);
    }
}
