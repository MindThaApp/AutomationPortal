using System.Text.Json;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Remembers folders that were moved to another drive while some of their files had to stay. The next run would find a folder of
/// the same name again, with only the rest in it, and "Replace it" would put that in the place of the full one. Kept until the
/// original folder is gone; it is written before the first original is removed, so it is there after a crash too.
/// </summary>
internal static class PartialMoves
{
    private const string Prefix = "moving-", Extension = ".json";

    /// <param name="Created">When the original folder was made: a new folder with the same name is not the rest of the old one.</param>
    private sealed record Note(string Source, string Target, DateTime Created);

    private static string Full(string folder) => Path.GetFullPath(folder).TrimEnd('\\', '/');

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static void Begin(FileJournal? store, string source, string target)
    {
        if (store is null) return;
        try
        {
            Directory.CreateDirectory(store.Folder);
            using var file = new FileStream(Path.Combine(store.Folder, Prefix + Guid.NewGuid().ToString("N") + Extension), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(file, new Note(Full(source), Full(target), Directory.GetCreationTimeUtc(source)));
            file.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StoreDiagnostics.Report("Couldn't note a folder that is being moved: " + ex.Message, ex);
        }
    }

    /// <summary>Forgets a folder that is gone from its old place.</summary>
    public static void End(FileJournal? store, string source)
    {
        if (Directory.Exists(source)) return;
        foreach (var (file, note) in All(store))
            if (note is null || SamePath(note.Source, Full(source))) Forget(file);
    }

    /// <summary>True when <paramref name="source"/> is only what an earlier move to <paramref name="target"/> left behind.</summary>
    public static bool IsRest(FileJournal? store, string source, string target)
    {
        foreach (var (_, note) in All(store))
            if (note is not null && SamePath(note.Source, Full(source)) && SamePath(note.Target, Full(target))
                && Directory.Exists(source) && Directory.GetCreationTimeUtc(source) == note.Created && Directory.Exists(target)) return true;
        return false;
    }

    private static List<(string File, Note? Note)> All(FileJournal? store)
    {
        var all = new List<(string, Note?)>();
        try
        {
            if (store is null || !Directory.Exists(store.Folder)) return all;
            foreach (var file in Directory.GetFiles(store.Folder, Prefix + "*" + Extension))
            {
                Note? note = null;
                try { note = JsonSerializer.Deserialize<Note>(File.ReadAllText(file)); }
                catch (JsonException) { }
                catch (IOException) { continue; }   // being written right now
                all.Add((file, note is { Source: not null, Target: not null } ? note : null));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return all;
    }

    private static void Forget(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
