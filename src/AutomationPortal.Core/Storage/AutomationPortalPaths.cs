namespace AutomationPortal.Core;

/// <summary>All on-disk locations (SPEC §3.9). Construct with roots to relocate everything (tests, portable mode).</summary>
public sealed class AutomationPortalPaths
{
    /// <summary>%APPDATA%\Automation Portal (settings, secrets, reminders, saved values).</summary>
    public string RoamingRoot { get; }
    /// <summary>%LOCALAPPDATA%\Automation Portal (history, logs, temp, icons).</summary>
    public string LocalRoot { get; }
    /// <summary>The library folder (default %APPDATA%\Automation Portal\Library; may live in OneDrive).</summary>
    public string LibraryFolder { get; }

    /// <summary>With no roots given the real folders are used, and data from the folders used before the rename is copied over once.</summary>
    public AutomationPortalPaths(string? roamingRoot = null, string? localRoot = null, string? libraryFolder = null)
        : this(roamingRoot, localRoot, libraryFolder,
            roamingRoot is null && !UsesPackageFolders ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataRootMigration.LegacyFolderName) : null,
            localRoot is null && !UsesPackageFolders ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataRootMigration.LegacyFolderName) : null)
    {
    }

    /// <param name="legacyRoamingRoot">Where the data used to live; when given and <paramref name="roamingRoot"/> is missing, it is copied (tests inject temp folders here).</param>
    /// <param name="legacyLocalRoot">Same for the local root.</param>
    internal AutomationPortalPaths(string? roamingRoot, string? localRoot, string? libraryFolder, string? legacyRoamingRoot, string? legacyLocalRoot)
    {
        // First of all: with the guard on, a real folder is never looked at, copied from, made or cleaned up.
        if (roamingRoot is null || localRoot is null) RealDataGuard.Check("the real data folders");
        foreach (var path in new[] { roamingRoot, localRoot, libraryFolder, legacyRoamingRoot, legacyLocalRoot }) RealDataGuard.CheckPath(path);

        var lines = new List<string>();
        var newRoaming = roamingRoot ?? DefaultRoamingRoot();
        var newLocal = localRoot ?? DefaultLocalRoot();
        RoamingRoot = legacyRoamingRoot is null ? newRoaming : DataRootMigration.Resolve(legacyRoamingRoot, newRoaming, lines.Add);
        LocalRoot = legacyLocalRoot is null ? newLocal : DataRootMigration.Resolve(legacyLocalRoot, newLocal, lines.Add);
        LibraryFolder = string.IsNullOrWhiteSpace(libraryFolder) ? Path.Combine(RoamingRoot, "Library") : libraryFolder;
        foreach (var line in lines) StoreDiagnostics.Report(line);
        // One line in the new log. Never written into an old folder, which stays untouched.
        if (lines.Count > 0 && string.Equals(LocalRoot, newLocal, StringComparison.Ordinal))
        {
            try
            {
                Directory.CreateDirectory(LogsFolder);
                File.AppendAllText(Path.Combine(LogsFolder, "migration.log"), DateTime.Now.ToString("s") + " " + string.Join(" ", lines) + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The Microsoft Store package has no unvirtualized-resources capability, so AppData writes would be private to the package and
    /// invisible to Explorer. There the data lives in the package's own folders (<c>%LOCALAPPDATA%\Packages\&lt;family&gt;\RoamingState</c> and
    /// <c>LocalState</c>), which are real folders. Unpackaged and the full package keep <c>%APPDATA%\Automation Portal</c>.
    /// </summary>
    private static bool UsesPackageFolders => PackageIdentity.IsPackaged && !PackageCapabilities.UnvirtualizedWritesAllowed && PackageIdentity.FamilyName is not null;

    private static string DefaultRoamingRoot() => ChooseRoot(roaming: true, PackageIdentity.IsPackaged, PackageCapabilities.UnvirtualizedWritesAllowed, PackageIdentity.FamilyName,
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static string DefaultLocalRoot() => ChooseRoot(roaming: false, PackageIdentity.IsPackaged, PackageCapabilities.UnvirtualizedWritesAllowed, PackageIdentity.FamilyName,
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Picks the default data folder. Pure, so tests can cover every case.</summary>
    internal static string ChooseRoot(bool roaming, bool packaged, bool writesAllowed, string? familyName, string appData, string localAppData)
    {
        if (packaged && !writesAllowed && !string.IsNullOrEmpty(familyName))
            return Path.Combine(localAppData, "Packages", familyName, roaming ? "RoamingState" : "LocalState");
        return Path.Combine(roaming ? appData : localAppData, "Automation Portal");
    }

    private static AutomationPortalPaths? _default;
    public static AutomationPortalPaths Default => _default ??= new AutomationPortalPaths();

    /// <summary>Everything under one folder (<c>root\roaming</c>, <c>root\local</c>). Use in tests.</summary>
    public static AutomationPortalPaths ForRoot(string root) =>
        new(Path.Combine(root, "roaming"), Path.Combine(root, "local"));

    /// <summary>Same paths but with the library elsewhere (Settings › Library).</summary>
    public AutomationPortalPaths WithLibrary(string? libraryFolder) => new(RoamingRoot, LocalRoot, libraryFolder);

    public string ShortcutsFolder => Path.Combine(LibraryFolder, "shortcuts");
    public string FoldersFile => Path.Combine(LibraryFolder, "folders.json");
    public string AutomationsFile => Path.Combine(LibraryFolder, "automations.json");
    /// <summary>Recently deleted shortcuts. Per PC, outside the library so it never syncs or reloads the library.</summary>
    public string DeletedFolder => Path.Combine(RoamingRoot, "Deleted");
    /// <summary>Earlier versions of each shortcut (<see cref="ShortcutVersions"/>). Per PC and never roams, outside the library.</summary>
    public string VersionsFolder => Path.Combine(LocalRoot, "Versions");
    public string SettingsFile => Path.Combine(RoamingRoot, "settings.json");
    public string SecretsFile => Path.Combine(RoamingRoot, "secrets.dat");
    public string RemindersFile => Path.Combine(RoamingRoot, "reminders.json");
    public string SavedValuesFile => Path.Combine(RoamingRoot, "saved-values.json");
    public string HistoryFolder => Path.Combine(LocalRoot, "history");
    public string LogsFolder => Path.Combine(LocalRoot, "logs");
    public string TempRoot => Path.Combine(LocalRoot, "temp");
    /// <summary>Per-run records of file changes, for "Undo file changes". Only <see cref="FileJournal"/> writes and trims it.</summary>
    public string JournalFolder => Path.Combine(LocalRoot, "file-changes");
    public string IconsFolder => Path.Combine(LocalRoot, "icons");

    public string ShortcutFile(Guid id) => Path.Combine(ShortcutsFolder, id.ToString("D") + ".json");
    public string RunTempFolder(string runId) => Path.Combine(TempRoot, runId);
    public string HistoryFile(DateTimeOffset when) => Path.Combine(HistoryFolder, $"runs-{when:yyyy-MM}.jsonl");
}

/// <summary>
/// Atomic file writes: temp file in the same folder, then replace. The temp file is on the disk before it takes the place of the old one,
/// so a power loss leaves one of the two whole.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents) => WriteAllBytes(path, new System.Text.UTF8Encoding(false).GetBytes(contents));

    public static void WriteAllBytes(string path, byte[] contents) => Write(path, file => file.Write(contents));

    /// <summary>
    /// Has Windows put what was written on the disk before the file takes its place. Some network and virtual drives can't do that: there the
    /// content is written all the same, so only those two answers are no error.
    /// </summary>
    /// <param name="flush">Instead of the real one (tests).</param>
    internal static void ToDisk(FileStream file, Action<FileStream>? flush = null)
    {
        file.Flush();   // hands over what is still in memory; an error in here is a failed write, whatever its number
        try
        {
            if (flush is null) file.Flush(flushToDisk: true);
            else flush(file);
        }
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070001) or unchecked((int)0x80070032)) { }   // ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED
    }

    /// <param name="fill">Writes the content (tests let it fail half-way).</param>
    /// <param name="flush">See <see cref="ToDisk"/> (tests).</param>
    internal static void Write(string path, Action<Stream> fill, Action<FileStream>? flush = null)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        var created = false;
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                fill(fs);
                ToDisk(fs, flush);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Only the temp file this call made (CreateNew) is removed.
            if (created) { try { File.Delete(tmp); } catch { } }
            throw;
        }
    }
}

/// <summary>Raised when a store hits a problem it can't show itself (background reload failed, file unreadable …). The host logs it and may tell the user.</summary>
public static class StoreDiagnostics
{
    public static event Action<string, Exception?>? Error;
    public static void Report(string message, Exception? ex = null)
    {
        try { Error?.Invoke(message, ex); } catch { }
    }
}

public enum StoreReadStatus { Missing, Ok, Unreadable }
public readonly record struct StoreRead(StoreReadStatus Status, string? Text, byte[]? Bytes, string? Error);

/// <summary>
/// Reads that tell "file isn't there" from "file is there but can't be read right now" (locked by OneDrive / antivirus, no access).
/// Callers must never treat Unreadable as empty and write over it.
/// </summary>
public static class StoreFile
{
    private const int Attempts = 5;

    public static StoreRead ReadBytes(string path) => ReadBytes(path, Attempts, null);

    private static StoreRead ReadBytes(string path, int attempts, Action<int>? wait)
    {
        wait ??= Thread.Sleep;
        string? error = null;
        for (var i = 0; i < attempts; i++)
        {
            try { return new(StoreReadStatus.Ok, null, File.ReadAllBytes(path), null); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(StoreReadStatus.Missing, null, null, null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; if (i < attempts - 1) wait(40 << i); }
        }
        return new(StoreReadStatus.Unreadable, null, null, error);
    }

    public static StoreRead ReadText(string path) => ReadText(path, Attempts);

    /// <summary>With another number of tries (three wait 120 ms in all, one doesn't wait) and, for tests, another way to wait between them.</summary>
    internal static StoreRead ReadText(string path, int attempts, Action<int>? wait = null)
    {
        var r = ReadBytes(path, attempts, wait);
        return r.Status == StoreReadStatus.Ok ? r with { Text = new System.Text.UTF8Encoding(false).GetString(StripBom(r.Bytes!)) } : r;
    }

    private static byte[] StripBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? b[3..] : b;

    /// <summary>Keeps the last good version as <c>file.bak</c>, then writes atomically.</summary>
    public static void WriteText(string path, string text, bool backup = true)
    {
        if (backup) Backup(path);
        AtomicFile.WriteAllText(path, text);
    }

    public static void WriteBytes(string path, byte[] bytes)
    {
        Backup(path);
        AtomicFile.WriteAllBytes(path, bytes);
    }

    /// <summary>Puts a copy in the place of <c>file.bak</c>. When that fails the old one stays whole, and the caller isn't told.</summary>
    public static void Backup(string path)
    {
        try { if (File.Exists(path)) AtomicFile.WriteAllBytes(path + ".bak", File.ReadAllBytes(path)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Copies an unparseable file aside (<c>file.corrupt-yyyyMMdd-HHmmss</c>) so a later save can't destroy the only copy.
    /// The next saves replace <c>file.bak</c> too, so that one is kept as well, whatever it holds (<c>file.kept-backup-yyyyMMdd-HHmmss</c>).
    /// False when either has no copy: then the file must not be written.
    /// </summary>
    public static bool Quarantine(string path) => Quarantine(path, out _);

    /// <param name="keptBackup">The file name of the kept backup. Null when there was none, or only one with the same bytes as a damaged file.</param>
    internal static bool Quarantine(string path, out string? keptBackup)
    {
        keptBackup = null;
        if (ReadBytes(path) is not { Status: StoreReadStatus.Ok } r || !KeepCopy(path, r.Bytes!)) return false;
        var bak = ReadBytes(path + ".bak");
        if (bak.Status == StoreReadStatus.Missing) return true;
        if (bak.Status != StoreReadStatus.Ok || Keep(path, bak.Bytes!, KeptBackupMark) is not { } copy) return false;
        if (copy.StartsWith(Path.GetFileName(path) + KeptBackupMark, StringComparison.OrdinalIgnoreCase)) keptBackup = copy;
        return true;
    }

    /// <summary>What a message about a damaged file says about its copy, and about the backup that was kept with it.</summary>
    internal static string CopyText(bool kept, string? keptBackup = null) =>
        !kept ? "A copy couldn't be made, so the file is left untouched and changes to it aren't saved."
        : keptBackup is null ? "A copy was kept next to it."
        : $"A copy was kept next to it, and so was its last backup: {keptBackup}";

    private const string DamagedMark = ".corrupt-";
    // Neither name ends in .json, so the library and its watcher don't take such a file for one of theirs.
    private const string KeptBackupMark = ".kept-backup-";

    /// <summary>The backups <see cref="Quarantine(string)"/> kept for this file: only names made here, not others that begin the same.</summary>
    internal static IReadOnlyList<string> KeptBackups(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) return [];
        var start = Path.GetFileName(path) + KeptBackupMark;
        return Directory.EnumerateFiles(folder, start + "*")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f)[start.Length..], @"^[0-9]{8}-[0-9]{6}( \([0-9]+\))?\z"))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> next to <paramref name="path"/> as <c>file.corrupt-yyyyMMdd-HHmmss</c> (then <c> (2)</c>, <c> (3)</c> ...),
    /// never over an existing file, and checks the copy by reading it back. An earlier copy with the same bytes is enough.
    /// </summary>
    internal static bool KeepCopy(string path, byte[] bytes) => Keep(path, bytes, DamagedMark) is not null;

    /// <summary>The file name of the copy, or of an earlier one of either kind with the same bytes. Null when there is none.</summary>
    private static string? Keep(string path, byte[] bytes, string mark)
    {
        foreach (var known in new[] { mark, mark == DamagedMark ? KeptBackupMark : DamagedMark })
        {
            try
            {
                foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + known + "*"))
                    if (HasBytes(old, bytes)) return Path.GetFileName(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* make a new one */ }
        }
        var stem = path + mark + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (var n = 1; n < 1000; n++)
        {
            var target = n == 1 ? stem : stem + " (" + n + ")";
            if (File.Exists(target) || Directory.Exists(target)) continue;
            var created = false;
            try
            {
                using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    fs.Write(bytes);
                    AtomicFile.ToDisk(fs);
                }
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return Path.GetFileName(target);
            }
            catch (IOException) when (!created && File.Exists(target)) { continue; /* lost a race for the name */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            // Only the incomplete copy this call made (CreateNew) is removed.
            if (created) { try { File.Delete(target); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
            return null;
        }
        return null;
    }

    /// <summary>One that can't be read now counts as another file, and the search goes on.</summary>
    private static bool HasBytes(string file, byte[] bytes)
    {
        try { return new FileInfo(file).Length == bytes.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
