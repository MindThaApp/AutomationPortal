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

    /// <summary>True when the library folder was chosen by the person, or was there before: when it is missing, it isn't made again without asking.</summary>
    public bool LibraryMustExist { get; private init; }

    /// <summary>Why the settings couldn't say where the library is; None when they could. <see cref="LibraryFolder"/> is only a guess then, so nothing in it is used.</summary>
    public SettingsLoadProblem SettingsProblem { get; internal set; }

    /// <summary>True when the folder holds a library: the app always makes "shortcuts" in one. Anything else would look like an empty library.</summary>
    public static bool HoldsLibrary(string folder) => Directory.Exists(Path.Combine(folder, "shortcuts"));

    /// <summary>
    /// True when "shortcuts" isn't there but folders, automations or snippets are. Some backup and clean-up tools drop empty folders, so it may
    /// be the library of someone without shortcuts; it may also still be syncing. Only for a person to decide.
    /// </summary>
    public static bool HoldsOnlyLists(string folder)
    {
        bool Any<T>(string name, int version) => StoreGuard.ReadList<T>(Path.Combine(folder, name), version).Content is { Problem: SettingsLoadProblem.None, Value.Count: > 0 };
        return !HoldsLibrary(folder) && (Any<Snippet>("snippets.json", Snippet.CurrentSchemaVersion) || Any<Automation>("automations.json", Automation.CurrentSchemaVersion)
            || Any<ShortcutFolder>("folders.json", ShortcutFolder.CurrentSchemaVersion));
    }

    internal LibraryFolderState LookAtLibrary() =>
        SettingsProblem != SettingsLoadProblem.None ? LibraryFolderState.SettingsUnreadable
        : HoldsLibrary(LibraryFolder) ? LibraryFolderState.Ready
        : Directory.Exists(LibraryFolder) ? LibraryFolderState.NotInFolder : LibraryFolderState.NotFound;

    /// <summary>One plain sentence for the person: why the library can't be used, and what to do.</summary>
    internal string LibraryMessage(LibraryFolderState state, bool loaded) => Strings.Get(state switch
    {
        LibraryFolderState.SettingsUnreadable => SettingsProblem switch
        {
            SettingsLoadProblem.NewerVersion => "StoreGuard_LibraryUnknownNewer",
            SettingsLoadProblem.Damaged => "StoreGuard_LibraryUnknownDamaged",
            _ => "StoreGuard_LibraryUnknownCantRead",
        },
        LibraryFolderState.NotInFolder => "StoreGuard_LibraryNotInFolder",
        LibraryFolderState.ComingBack => "StoreGuard_LibraryComingBack",
        LibraryFolderState.CantKeep => "StoreGuard_LibraryCantKeep",
        _ => loaded ? "StoreGuard_LibraryGone" : "StoreGuard_LibraryMissing",
    });

    /// <summary>With no roots given the real folders are used, and data from the folders used before the rename is copied over once.</summary>
    public AutomationPortalPaths(string? roamingRoot = null, string? localRoot = null, string? libraryFolder = null)
        : this(roamingRoot, localRoot, libraryFolder, LegacyRoots(roamingRoot, localRoot, UsesPackageFolders).Roaming, LegacyRoots(roamingRoot, localRoot, UsesPackageFolders).Local)
    {
    }

    /// <summary>
    /// Where data from the folders used before the rename may be copied from. A root that was given explicitly (tests, throwaway roots,
    /// the portable <c>Data</c> folder) never has a source, and neither does the Store package: only the default real folders do.
    /// </summary>
    internal static (string? Roaming, string? Local) LegacyRoots(string? roamingRoot, string? localRoot, bool usesPackageFolders) =>
        (roamingRoot is null && !usesPackageFolders ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataRootMigration.LegacyFolderName) : null,
         localRoot is null && !usesPackageFolders ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataRootMigration.LegacyFolderName) : null);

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
    /// <summary>The real folders, or <c>&lt;exe folder&gt;\Data</c> when the portable marker is beside the exe (never the real folders then, and no migration).</summary>
    public static AutomationPortalPaths Default => _default ??= PortableMode.MarkerOnly.PortableRoot is { } portable ? ForPortableRoot(portable) : new AutomationPortalPaths();

    /// <summary>The portable layout: <c>dataFolder\Roaming</c> and <c>dataFolder\Local</c>. Both roots are given, so nothing is migrated from the profile.</summary>
    public static AutomationPortalPaths ForPortableRoot(string dataFolder) =>
        new(Path.Combine(dataFolder, "Roaming"), Path.Combine(dataFolder, "Local"));

    /// <summary>Everything under one folder (<c>root\roaming</c>, <c>root\local</c>). Use in tests.</summary>
    public static AutomationPortalPaths ForRoot(string root) =>
        new(Path.Combine(root, "roaming"), Path.Combine(root, "local"));

    /// <summary>Same paths but with the library elsewhere (Settings › Library).</summary>
    public AutomationPortalPaths WithLibrary(string? libraryFolder) => new(RoamingRoot, LocalRoot, libraryFolder) { LibraryMustExist = !string.IsNullOrWhiteSpace(libraryFolder) };

    /// <summary>
    /// The paths a host uses: the library folder from the settings, or the default one. The default one must exist when the app has saved
    /// settings before (<paramref name="ranBefore"/>); on a first run it is made. Settings that couldn't be read name no folder, only a guess.
    /// </summary>
    public AutomationPortalPaths ForSettings(AppSettings settings, bool ranBefore) =>
        settings.LibraryUnknown != SettingsLoadProblem.None ? new(RoamingRoot, LocalRoot, settings.LibraryFolder) { LibraryMustExist = true, SettingsProblem = settings.LibraryUnknown }
        : !string.IsNullOrWhiteSpace(settings.LibraryFolder) ? WithLibrary(settings.LibraryFolder) : ranBefore ? new(RoamingRoot, LocalRoot, null) { LibraryMustExist = true } : this;

    /// <summary>A folder for a new library in the app's own data folder that holds nothing yet: "Library", then "Library (2)" ... An older library there is never taken for the new one.</summary>
    public string NewLibraryFolder()
    {
        for (var n = 1; ; n++)
        {
            var folder = Path.Combine(RoamingRoot, n == 1 ? "Library" : $"Library ({n})");
            if (File.Exists(folder)) continue;
            if (!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any()) return folder;
        }
    }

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

/// <summary>Whether the library can be used, and if not, why.</summary>
public enum LibraryFolderState
{
    Ready,
    NotFound,
    /// <summary>The folder is there without a library in it: a sync client may still have to bring it, or it is an old, emptied place.</summary>
    NotInFolder,
    /// <summary>It is back, and is used once it has stopped filling.</summary>
    ComingBack,
    /// <summary>It is back, but what it would replace here can't be kept, so it isn't used.</summary>
    CantKeep,
    /// <summary>The settings couldn't be read, so it isn't known where the library is.</summary>
    SettingsUnreadable,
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

    public static StoreRead ReadBytes(string path) => ReadBytes(path, Attempts);

    /// <summary>With fewer tries for a file that was found locked a moment ago: each full round waits over half a second.</summary>
    /// <param name="wait">Instead of the real wait between two tries (tests).</param>
    internal static StoreRead ReadBytes(string path, int attempts, Action<int>? wait = null)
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

    internal static byte[] StripBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? b[3..] : b;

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
        var r = ReadBytes(path);
        if (r.Status != StoreReadStatus.Ok || StoreGuard.KeepDamagedCopy(path, new StoreContent<object> { Problem = SettingsLoadProblem.Damaged, Bytes = r.Bytes }) is not { } kept) return false;
        keptBackup = kept.LastGood is { } good ? Path.GetFileName(good) : null;
        return true;
    }

    /// <summary>Keeps the bytes of a damaged or foreign file next to it (<c>file.corrupt-…</c>). An earlier copy with the same bytes is enough.</summary>
    internal static bool KeepCopy(string path, byte[] bytes) => KeepCopy(path, bytes, "corrupt") is not null;

    /// <summary>
    /// Writes <paramref name="bytes"/> next to <paramref name="path"/> as <c>file.{tag}-yyyyMMdd-HHmmss</c> (then <c> (2)</c>, <c> (3)</c> ...),
    /// never over an existing file, and checks the copy by reading it back. With <paramref name="reuse"/>, an earlier copy with the same
    /// bytes is enough. Returns the copy, or null when none could be made.
    /// </summary>
    internal static string? KeepCopy(string path, byte[] bytes, string tag, bool reuse = true)
    {
        try
        {
            if (reuse)
                foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "." + tag + "-*"))
                    if (HasBytes(old, bytes)) return old;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* make a new one */ }
        var stem = path + "." + tag + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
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
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return target;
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
