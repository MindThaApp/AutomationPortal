using System.Security.Cryptography;

namespace AutomationPortal.Core;

/// <summary>What <see cref="DataRemoval.BackupAndRemove"/> did.</summary>
/// <param name="BackupFolder">The new folder holding the copy, or null when nothing was copied.</param>
/// <param name="FilesCopied">Files copied and verified.</param>
/// <param name="FilesRemoved">Original files removed after the copy was verified.</param>
/// <param name="Kept">Things that were left alone on purpose (with the reason).</param>
/// <param name="Problems">Anything that went wrong. When the copy failed, nothing was removed.</param>
public sealed record DataRemovalResult(string? BackupFolder, int FilesCopied, int FilesRemoved, IReadOnlyList<string> Kept, IReadOnlyList<string> Problems)
{
    public bool Completed => Problems.Count == 0;
}

/// <summary>
/// "Remove links and data": the data half. It never deletes first. It copies the app's own data into a new folder, checks every copy
/// (length and SHA-256), and only then removes the originals one file at a time, again checking each file is still exactly what was copied.
/// Nothing is removed recursively, so a file the app didn't know about stays where it is.
/// Only places the app itself creates are touched: its settings and data files and its history, versions, deleted-shortcuts, file-change
/// and log folders (the undo copies inside the file-changes folder are left alone). A library folder the user moved somewhere else is never touched. Symbolic links and junctions are never followed.
/// </summary>
public static class DataRemoval
{
    /// <summary>The folders and files that make up the app's own data, by group, as (name inside the backup, path, isFolder).</summary>
    internal static IReadOnlyList<(string Name, string Path, bool IsFolder)> Targets(AutomationPortalPaths p, IReadOnlyList<(string Label, string Path)> legacy, List<string>? kept = null)
    {
        var list = new List<(string, string, bool)>
        {
            ("settings.json", p.SettingsFile, false),
            ("app-ui.json", Path.Combine(p.RoamingRoot, "app-ui.json"), false),
            ("reminders.json", p.RemindersFile, false),
            ("saved-values.json", p.SavedValuesFile, false),
            ("ai-providers.json", Path.Combine(p.RoamingRoot, "ai-providers.json"), false),
            ("Deleted", p.DeletedFolder, true),
            ("Versions", p.VersionsFolder, true),
            ("history", p.HistoryFolder, true),
            ("file-changes", p.JournalFolder, true),
        };
        // The old Flowmate folders (the app's earlier name), still there after the data was copied to the current folders.
        // Only the files and folders the app is known to have made are taken from them, never anything else that happens to be in there.
        foreach (var (label, path) in legacy)
        {
            const string Old = "Old Flowmate data";
            if (label.Contains("roaming"))
            {
                list.Add((Path.Combine(Old, "settings.json"), Path.Combine(path, "settings.json"), false));
                list.Add((Path.Combine(Old, "reminders.json"), Path.Combine(path, "reminders.json"), false));
                list.Add((Path.Combine(Old, "saved-values.json"), Path.Combine(path, "saved-values.json"), false));
                list.Add((Path.Combine(Old, "app-ui.json"), Path.Combine(path, "app-ui.json"), false));
                list.Add((Path.Combine(Old, "Deleted"), Path.Combine(path, "Deleted"), true));
                list.Add((Path.Combine(Old, "Library", "shortcuts"), Path.Combine(path, "Library", "shortcuts"), true));
                list.Add((Path.Combine(Old, "Library", "folders.json"), Path.Combine(path, "Library", "folders.json"), false));
                list.Add((Path.Combine(Old, "Library", "automations.json"), Path.Combine(path, "Library", "automations.json"), false));
                list.Add((Path.Combine(Old, "Library", "snippets.json"), Path.Combine(path, "Library", "snippets.json"), false));
            }
            else
            {
                foreach (var f in new[] { "Versions", "history", "file-changes" }) list.Add((Path.Combine(Old + " (local)", f), Path.Combine(path, f), true));
            }
        }
        // The library: only when it lives inside the app's own folder. A library the user placed elsewhere (OneDrive, a drive of their own) is theirs.
        if (IsInside(p.LibraryFolder, p.RoamingRoot))
        {
            list.Add(("Library\\shortcuts", p.ShortcutsFolder, true));
            list.Add(("Library\\folders.json", p.FoldersFile, false));
            list.Add(("Library\\automations.json", p.AutomationsFile, false));
            list.Add(("Library\\snippets.json", Path.Combine(p.LibraryFolder, "snippets.json"), false));
        }
        else kept?.Add($"Your library folder ({p.LibraryFolder}) is outside the app's own folder, so it was left exactly as it is.");
        return list;
    }

    /// <summary>The app's old data folders (<c>Flowmate</c> next to the current roaming and local folders), when they exist, look like this app's old data, and are not the folders in use.</summary>
    internal static IReadOnlyList<(string Label, string Path)> LegacyFolders(AutomationPortalPaths p, string? roamingParent, string? localParent)
    {
        var result = new List<(string, string)>();
        var roamingProven = false;   // the local folder is only taken when the roaming one proved to be ours
        foreach (var (label, active, expectedParent) in new[] { ("Old Flowmate data (roaming)", p.RoamingRoot, roamingParent), ("Old Flowmate data (local)", p.LocalRoot, localParent) })
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(active).TrimEnd('\\', '/'));
                // Only next to the real AppData folders, and only when the app's data is there too: a test or custom data root never reaches the real ones.
                if (parent is null || expectedParent is null || !string.Equals(parent, Path.GetFullPath(expectedParent).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                var legacy = Path.Combine(parent, DataRootMigration.LegacyFolderName);
                if (!Directory.Exists(legacy)) continue;
                // Proof that the folder is this app's old data: the files the old version always made. A folder of some other product is never touched.
                var isRoaming = label.Contains("roaming");
                var proven = isRoaming
                    ? LooksLikeOurSettings(Path.Combine(legacy, "settings.json"))
                    : roamingProven && (Directory.Exists(Path.Combine(legacy, "history")) || Directory.Exists(Path.Combine(legacy, "Versions")) || Directory.Exists(Path.Combine(legacy, "file-changes")));
                if (!proven) continue;
                if (isRoaming) roamingProven = true;
                // A link anywhere in the way (the current folders, the library, or the old folder's own path) makes the text comparison below unreliable: leave it all alone.
                if (AnyLinkAbove(p.RoamingRoot) || AnyLinkAbove(p.LocalRoot) || AnyLinkAbove(p.LibraryFolder)) continue;
                // Never when it is the folder the app is using, or holds it, or sits inside it, or holds the library.
                if (IsInside(active, legacy) || IsInside(legacy, active) || string.Equals(Path.GetFullPath(legacy).TrimEnd('\\'), Path.GetFullPath(active).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                if (IsInside(p.LibraryFolder, legacy) || string.Equals(Path.GetFullPath(p.LibraryFolder).TrimEnd('\\'), Path.GetFullPath(legacy).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                if (!result.Any(r => string.Equals(r.Item2, legacy, StringComparison.OrdinalIgnoreCase))) result.Add((label, legacy));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return result;
    }

    /// <summary>settings.json of this app: a JSON object with some of the app's own setting names. Another product's settings file does not qualify.</summary>
    private static bool LooksLikeOurSettings(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 4 * 1024 * 1024) return false;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var ours = new HashSet<string>(typeof(AppSettings).GetProperties().Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            return doc.RootElement.EnumerateObject().Count(x => ours.Contains(x.Name)) >= 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    /// <summary>True when the path or any existing folder above it is a link or junction.</summary>
    private static bool AnyLinkAbove(string path)
    {
        var cur = Path.GetFullPath(path).TrimEnd('\\', '/');
        while (cur is not null)
        {
            if ((Directory.Exists(cur) || File.Exists(cur)) && IsReparsePoint(cur)) return true;
            cur = Path.GetDirectoryName(cur);
        }
        return false;
    }

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="root"/> (full paths compared, no symbolic-link tricks).</summary>
    public static bool IsInside(string path, string root)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return p.Length > r.Length && p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the app puts after a file's name when it keeps a copy of it: the reason, the time, and a number when that was taken.</summary>
    private static readonly System.Text.RegularExpressions.Regex CopySuffix =
        new(@"^\.(corrupt|kept-backup|before-damage|before-return|replaced|newer-v[0-9]{1,9})-[0-9]{8}-[0-9]{6}( \([0-9]{1,3}\))?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex KeysSuffix =
        new(@"^(\.bak)?(\.(unreadable|corrupt|kept-backup|before-damage)-[0-9]{8}-[0-9]{6}( \([0-9]{1,3}\))?)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Files right beside <paramref name="path"/> whose whole name is its name plus a suffix the app itself makes. Anything else that only looks similar isn't one.</summary>
    private static List<string> Beside(string path, System.Text.RegularExpressions.Regex suffix)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileName(path);
        if (!Directory.Exists(folder)) return new();
        return Directory.EnumerateFiles(folder).Where(f => Path.GetFileName(f) is var n && n.StartsWith(name, StringComparison.OrdinalIgnoreCase) && suffix.IsMatch(n[name.Length..]))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A folder name that doesn't exist yet: "Automation Portal backup 2026-12-05", then "... (2)", "... (3)".</summary>
    internal static string UniqueBackupFolder(string parent, DateTime now)
    {
        var baseName = $"Automation Portal backup {now:yyyy-MM-dd}";
        var candidate = Path.Combine(parent, baseName);
        for (var i = 2; Directory.Exists(candidate) || File.Exists(candidate); i++) candidate = Path.Combine(parent, $"{baseName} ({i})");
        return candidate;
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// True when the path, or any folder above it up to and including the app's own root, is a link or junction. A link higher up would send
    /// a delete somewhere else (a synced folder, another drive), so such a path is never touched. A path outside both roots is never touched either.
    /// </summary>
    internal static bool ChainHasLink(string path, AutomationPortalPaths p, IReadOnlyList<(string Label, string Path)> legacyFolders)
    {
        var root = IsInside(path, p.RoamingRoot) ? p.RoamingRoot : IsInside(path, p.LocalRoot) ? p.LocalRoot : null;
        if (root is null) foreach (var (_, legacy) in legacyFolders) if (string.Equals(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(legacy).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || IsInside(path, legacy)) { root = legacy; break; }
        if (root is null) return true;
        var cur = Path.GetFullPath(path).TrimEnd('\\', '/');
        var stop = Path.GetFullPath(root).TrimEnd('\\', '/');
        while (true)
        {
            if ((Directory.Exists(cur) || File.Exists(cur)) && IsReparsePoint(cur)) return true;
            if (string.Equals(cur, stop, StringComparison.OrdinalIgnoreCase)) return false;
            var parent = Path.GetDirectoryName(cur);
            if (parent is null) return true;
            cur = parent;
        }
    }

    private static string Hash(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>Deletes the files this run copied into <paramref name="backup"/>, then the emptied folders. Returns the backup folder if anything is still in it.</summary>
    private static string? RemovePartialBackup(string backup, IEnumerable<string> created)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { backup };
        foreach (var f in created)
        {
            if (!IsInside(f, backup)) continue;
            try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            for (var d = Path.GetDirectoryName(f); d is not null && IsInside(d, backup); d = Path.GetDirectoryName(d)) dirs.Add(d);
        }
        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, recursive: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return Directory.Exists(backup) ? backup : null;
    }

    private sealed record Item(string Source, string Copy, long Length, string Hash);

    /// <summary>
    /// Copies the app's data into a new folder inside <paramref name="backupParent"/>, verifies it, then removes the originals.
    /// If anything in the copy can't be verified, nothing is removed.
    /// </summary>
    public static DataRemovalResult BackupAndRemove(AutomationPortalPaths paths, string backupParent, DateTime now, string? roamingParent = null, string? localParent = null)
    {
        var kept = new List<string>();
        var problems = new List<string>();
        var items = new List<Item>();
        var dirs = new List<string>();
        var legacy = LegacyFolders(paths, roamingParent ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), localParent ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var targets = Targets(paths, legacy, kept);
        if (Directory.Exists(paths.LogsFolder)) kept.Add($"The log files in {paths.LogsFolder} were left in place because the app is writing to them. Delete that folder by hand if you want them gone.");
        try
        {
            foreach (var keys in Beside(paths.SecretsFile, KeysSuffix))
                kept.Add($"Saved keys ({Path.GetFileName(keys)}) were not copied or removed. They are encrypted for this PC only; delete the file by hand if you want them gone.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept.Add($"Saved keys were not copied or removed, and the files in {paths.RoamingRoot} couldn't be listed ({ex.Message})."); }

        // 1. List what exists. Links and junctions are never followed or copied.
        var plan = new List<(string Source, string RelName)>();
        var keptUndo = false;
        var keptUndoIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path, isFolder) in targets)
        {
            if (isFolder)
            {
                if (!Directory.Exists(path)) continue;
                if (ChainHasLink(path, paths, legacy)) { kept.Add($"{path} is, or sits inside, a link or an unexpected location, so it was left alone."); continue; }
                dirs.Add(path);
                var stack = new Stack<string>(); stack.Push(path);
                while (stack.Count > 0)
                {
                    var d = stack.Pop();
                    var isJournal = string.Equals(Path.GetFileName(d), "file-changes", StringComparison.OrdinalIgnoreCase);
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(d))
                        {
                            if (IsReparsePoint(sub)) { kept.Add($"{sub} is a link, so it was left alone."); continue; }
                            // The undo copies of files an automation replaced are the user's own files. They stay where they are.
                            if (isJournal && sub.EndsWith(".backup", StringComparison.OrdinalIgnoreCase))
                            {
                                keptUndoIds.Add(Path.GetFileNameWithoutExtension(sub));
                                if (!keptUndo) { keptUndo = true; kept.Add("The saved copies that let you undo file changes (the .backup folders in " + path + ") were left where they are, because they hold your own files. Their journals were kept with them."); }
                                continue;
                            }
                            dirs.Add(sub); stack.Push(sub);
                        }
                        foreach (var f in Directory.EnumerateFiles(d))
                        {
                            if (IsReparsePoint(f)) { kept.Add($"{f} is a link, so it was left alone."); continue; }
                            // A kept undo folder is cleaned up later if its journal is gone, so the journal stays with it.
                            if (isJournal && keptUndoIds.Count > 0 && (keptUndoIds.Contains(Path.GetFileNameWithoutExtension(f)) || Path.GetFileName(f).StartsWith("purge-state.dat", StringComparison.OrdinalIgnoreCase))) continue;
                            plan.Add((f, Path.Combine(name, Path.GetRelativePath(path, f))));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"Couldn't list {d}: {ex.Message}"); }
                }
            }
            else
            {
                var files = new List<(string, string)> { (path, name), (path + ".bak", name + ".bak") };
                try { foreach (var copy in Beside(path, CopySuffix)) files.Add((copy, name + Path.GetFileName(copy)[Path.GetFileName(path).Length..])); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"Couldn't list the copies beside {path}: {ex.Message}"); }
                foreach (var (file, rel) in files)
                {
                    if (!File.Exists(file)) continue;
                    if (ChainHasLink(file, paths, legacy)) { kept.Add($"{file} is, or sits inside, a link or an unexpected location, so it was left alone."); continue; }
                    plan.Add((file, rel));
                }
            }
        }
        if (problems.Count > 0) return new DataRemovalResult(null, 0, 0, kept, problems);
        if (plan.Count == 0) return new DataRemovalResult(null, 0, 0, kept, problems);

        // 2. Copy into a brand-new folder (never into an existing one, never over a file).
        string backup;
        try
        {
            Directory.CreateDirectory(backupParent);
            backup = UniqueBackupFolder(backupParent, now);
            Directory.CreateDirectory(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new DataRemovalResult(null, 0, 0, kept, new[] { $"Couldn't create the backup folder: {ex.Message}. Nothing was removed." });
        }
        var created = new List<string>();
        foreach (var (src, rel) in plan)
        {
            try
            {
                var dest = Path.Combine(backup, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, overwrite: false);
                created.Add(dest);
                // Make sure the copy is on the disk, not only in the system cache, before the original is touched.
                using (var fs = new FileStream(dest, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) fs.Flush(true);
                var len = new FileInfo(src).Length;
                var h = Hash(src);
                // 3. Verify the copy before anything is removed.
                if (new FileInfo(dest).Length != len || Hash(dest) != h) { problems.Add($"The copy of {src} didn't match."); break; }
                items.Add(new Item(src, dest, len, h));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Couldn't copy {src}: {ex.Message}");
                break;
            }
        }
        if (problems.Count > 0)
        {
            // Take back only what this run just created: its own copies, then the folders they sat in (never recursively).
            var leftover = RemovePartialBackup(backup, created);
            problems.Add(leftover is null ? "Nothing was removed, and the unfinished backup was cleaned up." : "Nothing was removed. Part of an unfinished backup was left in " + leftover + ".");
            return new DataRemovalResult(leftover, 0, 0, kept, problems);
        }

        // 4. Remove originals one by one, only if each is still exactly what was copied. No recursive deletes.
        var removed = 0;
        foreach (var it in items)
        {
            try
            {
                if (!File.Exists(it.Source)) continue;
                if (!File.Exists(it.Copy) || new FileInfo(it.Copy).Length != it.Length) { kept.Add($"{it.Source} was kept because its backup copy is no longer there."); continue; }
                if (new FileInfo(it.Source).Length != it.Length || Hash(it.Source) != it.Hash) { kept.Add($"{it.Source} changed after the copy, so it was kept."); continue; }
                File.Delete(it.Source);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                kept.Add($"{it.Source} is in use, so it was kept ({ex.Message}).");
            }
        }
        // Empty folders only (non-recursive), deepest first.
        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, recursive: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new DataRemovalResult(backup, items.Count, removed, kept, problems);
    }
}
