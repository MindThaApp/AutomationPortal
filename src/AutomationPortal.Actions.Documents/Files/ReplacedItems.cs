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

    /// <param name="Volume">The volume the item is on, so another stick with the same drive letter isn't taken for it.</param>
    /// <param name="Told">The user already knows where it is.</param>
    private sealed record Note(string Aside, string Target, string? Volume = null, bool Told = false);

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
            JsonSerializer.Serialize(note, new Note(Path.GetFullPath(aside), Path.GetFullPath(target), PathSafety.VolumeOf(Path.GetDirectoryName(Path.GetFullPath(target))!)));
            note.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreDiagnostics.Report("Couldn't note a file that is being replaced: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// The replace is over. The note goes, unless the item still has its temporary name: then the next start tries again. Whoever
    /// ends a replace tells the user about such an item, so it isn't told a second time.
    /// </summary>
    internal static void End(string aside)
    {
        if (!Open.TryRemove(aside, out var note)) return;
        var path = note.Name;
        var stays = File.Exists(aside) || Directory.Exists(aside);
        var gone = false;
        try
        {
            if (stays) MarkTold(note);
            else
            {
                // A drive that has just gone away hides the item: only when the drive is there is the item really gone.
                note.Position = 0;
                gone = Connected(aside, JsonSerializer.Deserialize<Note>(note)?.Volume);
            }
        }
        catch (JsonException) { gone = !stays; }   // cut short while it was written: nothing had been renamed yet
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        note.Dispose();
        if (!gone) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void MarkTold(FileStream stream)
    {
        stream.Position = 0;
        if (JsonSerializer.Deserialize<Note>(stream) is not { Told: false } note) return;
        stream.SetLength(0);
        JsonSerializer.Serialize(stream, note with { Told = true });
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Tests only: leaves the note as a crash would.</summary>
    internal static void Abandon(string aside) { if (Open.TryRemove(aside, out var note)) note.Dispose(); }

    /// <summary>
    /// Gives items that an interrupted run left under a temporary name their own name back, or "name (replaced)" when that is taken.
    /// Copies that such a run left unfinished are named too, once, and left where they are. Returns a sentence for each, for the user.
    /// </summary>
    /// <param name="renamed">Is told the temporary path of an item that got another name than its own, and where it is now.</param>
    public static IReadOnlyList<string> Recover(FileJournal store, Action<string, string>? renamed = null)
    {
        var told = new List<string>();
        try
        {
            var folder = new DirectoryInfo(store.Folder);
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return told;
            foreach (var file in folder.GetFiles(Prefix + "*" + Extension))
                if (RecoverOne(store, file.FullName, renamed) is { } text) told.Add(text);
            told.AddRange(PartCopies.Name(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return told;
    }

    private static string? RecoverOne(FileJournal store, string notePath, Action<string, string>? renamed)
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
                    if (finished && where is not null) renamed?.Invoke(note.Aside, where);
                    if (finished) NoteNewPlace(store, note.Aside, where ?? note.Target);
                    text = where is null ? Strings.Format("Transfer_Message_InterruptedPutBack", name, dir)
                        : finished ? Strings.Format("Transfer_Message_InterruptedKept", name, dir, where)
                        : note.Told ? null
                        : Strings.Format("Transfer_Message_EarlierStillTemporary", name, dir, where);
                    if (!finished) MarkTold(stream);
                }
                // Gone: it reached the Recycle Bin or was put back. A drive that isn't connected now is looked at again later.
                else finished = Connected(note.Aside, note.Volume);
            }
            if (finished) File.Delete(notePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
        return text;
    }

    // Only the text of undo depends on it, so a journal that can't be written is no reason to stop the repair.
    private static void NoteNewPlace(FileJournal store, string aside, string now)
    {
        try { store.NoteNewPlace(aside, now); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>True when the drive an item was on is there, so an item that can't be found is really gone.</summary>
    internal static bool Connected(string item, string? volume) =>
        Path.GetDirectoryName(item) is { } dir && Directory.Exists(dir)
        && (volume is null || string.Equals(PathSafety.VolumeOf(dir), volume, StringComparison.OrdinalIgnoreCase));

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
