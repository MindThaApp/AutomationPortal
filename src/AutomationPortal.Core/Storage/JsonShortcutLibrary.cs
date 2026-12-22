using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>
/// Library stored as files: shortcuts\&lt;id&gt;.json, folders.json, automations.json, snippets.json. Atomic writes; reloads when files change outside the app.
/// A file that exists but can't be read is never treated as empty: the previous in-memory data is kept and writes to that file are refused until a reload can read it.
/// A file saved by a newer version is shown as far as it can be read and never written (<see cref="StoreGuard"/>).
/// </summary>
public sealed class JsonShortcutLibrary : ShortcutLibraryBase, IDisposable
{
    private const LibraryChange All = LibraryChange.Shortcuts | LibraryChange.Folders | LibraryChange.Automations | LibraryChange.Snippets;

    private readonly AutomationPortalPaths _paths;
    // Last content we wrote per path (hash), "" = we deleted it. External edits differ, so they are never missed.
    private readonly ConcurrentDictionary<string, string> _selfWrites = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _timerGate = new();
    /// <summary>Files that must not be written, why, and the name to show for them.</summary>
    private readonly Dictionary<string, Blocked> _unsafe = new(StringComparer.OrdinalIgnoreCase);
    private readonly record struct Blocked(SettingsLoadProblem Problem, string Label);
    /// <summary>True when some shortcut file couldn't be read, so a shortcut that isn't in the library may still exist.</summary>
    private bool _shortcutsIncomplete;
    private string? _reportedNewer;
    private readonly Dictionary<Guid, string> _fileOf = new();
    private readonly Dictionary<Guid, List<string>> _dupFiles = new();
    private long _rev;
    private bool _loadedOnce;
    private int _retries;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private bool _disposed;
    // Set under Gate while Restore saves, so the shortcut file is only ever created, never replaced.
    private bool _createOnly;

    /// <summary>Problems found while loading (corrupt, locked or duplicate files are skipped, never deleted).</summary>
    public List<string> LoadErrors { get; } = new();

    /// <summary>Why the shortcut can't be edited or run here (a newer version saved it), in one plain sentence; null when it can.</summary>
    public static string? WhyReadOnly(Shortcut shortcut) =>
        shortcut.SchemaVersion > Shortcut.CurrentSchemaVersion ? Strings.Format("StoreGuard_ShortcutNewerVersion", shortcut.Name) : null;

    /// <summary>How many of the library's files were saved by a newer version. They are shown as far as this version understands them and never written.</summary>
    public int NewerVersionFiles { get { lock (Gate) return _unsafe.Values.Count(b => b.Problem == SettingsLoadProblem.NewerVersion); } }

    /// <summary>Where <see cref="ShortcutLibraryBase.Delete"/> puts shortcuts; see <see cref="Restore"/>.</summary>
    public RecentlyDeleted RecentlyDeleted { get; }

    /// <summary>Earlier versions of each shortcut, kept whenever a save replaces a shortcut's file; see <see cref="RestoreVersion"/>.</summary>
    public ShortcutVersions Versions { get; }

    public JsonShortcutLibrary(AutomationPortalPaths paths, ActionRegistry? registry = null, bool watch = true) : base(registry)
    {
        _paths = paths;
        RecentlyDeleted = new RecentlyDeleted(paths.DeletedFolder);
        Versions = new ShortcutVersions(paths.VersionsFolder) { InUse = IsShortcutInUse };
        RecentlyDeleted.RemovedForGood = OnRemovedForGood;
        Directory.CreateDirectory(paths.ShortcutsFolder);
        Load();
        if (watch) { StartWatching(); bool retry; lock (Gate) retry = CanRetry(_unsafe); if (retry) ScheduleReload(5000); }
    }

    private string SnippetsFile => Path.Combine(_paths.LibraryFolder, "snippets.json");

    private sealed class Snapshot
    {
        public Dictionary<Guid, Shortcut>? Map;
        public readonly Dictionary<Guid, string> FileOf = new();
        public readonly Dictionary<Guid, List<string>> Dups = new();
        public readonly Dictionary<string, Blocked> Unsafe = new(StringComparer.OrdinalIgnoreCase);
        public bool Incomplete;
        public readonly List<string> Errors = new();
        public List<ShortcutFolder>? Folders;
        public List<Automation>? Automations;
        public List<Snippet>? Snippets;
    }

    /// <summary>A file from a newer version stays that way; only the others may be readable a moment later.</summary>
    private static bool CanRetry(Dictionary<string, Blocked> files) => files.Values.Any(b => b.Problem != SettingsLoadProblem.NewerVersion);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads everything and swaps it in. Returns false when a local save raced the read and the result was discarded.</summary>
    private bool Load()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            long start;
            Dictionary<string, Shortcut> prevByFile;
            bool first;
            lock (Gate)
            {
                start = _rev;
                first = !_loadedOnce;
                prevByFile = new(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, s) in ShortcutMap)
                    if (_fileOf.TryGetValue(id, out var f)) prevByFile[f] = s;
            }

            var snap = ReadAll(prevByFile, first);

            lock (Gate)
            {
                if (_rev != start) continue;
                if (snap.Map is not null)
                {
                    ShortcutMap = snap.Map;
                    _fileOf.Clear(); foreach (var (k, v) in snap.FileOf) _fileOf[k] = v;
                    _dupFiles.Clear(); foreach (var (k, v) in snap.Dups) _dupFiles[k] = v;
                }
                if (snap.Folders is not null) FolderList = snap.Folders;
                if (snap.Automations is not null) AutomationList = snap.Automations;
                if (snap.Snippets is not null) SnippetList = snap.Snippets;
                _unsafe.Clear(); foreach (var (k, v) in snap.Unsafe) _unsafe[k] = v;
                _shortcutsIncomplete = snap.Incomplete;
                LoadErrors.Clear();
                LoadErrors.AddRange(snap.Errors);
                _loadedOnce = true;
                if (!CanRetry(snap.Unsafe)) _retries = 0;
            }
            ReportNewer(snap.Unsafe.Values.Where(b => b.Problem == SettingsLoadProblem.NewerVersion).Select(b => b.Label).ToList());
            if (CanRetry(snap.Unsafe))
                StoreDiagnostics.Report("Some library files can't be read right now, so Automation Portal won't change them: " + string.Join("; ", snap.Errors));
            return true;
        }
        return false;
    }

    /// <summary>One message however many files it is, and only when it changed since the last load.</summary>
    private void ReportNewer(List<string> labels)
    {
        var message = labels.Count switch
        {
            0 => null,
            1 => StoreGuard.MessageFor(SettingsLoadProblem.NewerVersion, labels[0]),
            var n => Strings.Format("StoreGuard_NewerVersionMany", n),
        };
        if (message is not null && message != _reportedNewer) StoreDiagnostics.Report(message);
        _reportedNewer = message;
    }

    /// <summary>
    /// What can be shown of a shortcut a newer version saved: everything this version can parse, else its name and id. It keeps its version
    /// number, so it is never saved, exported or run from here.
    /// </summary>
    private static Shortcut? ReadNewer(StoreContent<Shortcut> c)
    {
        Shortcut? s = null;
        try { s = c.Root.Deserialize<Shortcut>(AutomationPortalJson.Options); }
        catch (JsonException)
        {
            if (c.Root.ValueKind != JsonValueKind.Object) return null;
            Guid? id = null;
            string? name = null;
            foreach (var p in c.Root.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String) continue;
                if (p.Name.Equals("id", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetGuid(out var g)) id = g;
                else if (p.Name.Equals("name", StringComparison.OrdinalIgnoreCase)) name = p.Value.GetString();
            }
            if (id is { } known) s = new Shortcut { Id = known, Name = string.IsNullOrWhiteSpace(name) ? "?" : name };
        }
        if (s is not null) s.SchemaVersion = c.Version;
        return s;
    }

    private Snapshot ReadAll(Dictionary<string, Shortcut> prevByFile, bool first)
    {
        var snap = new Snapshot();
        List<string>? files = null;
        try
        {
            Directory.CreateDirectory(_paths.ShortcutsFolder);
            files = Directory.EnumerateFiles(_paths.ShortcutsFolder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            snap.Errors.Add($"The shortcuts folder can't be read: {ex.Message}");
            snap.Incomplete = true;
        }

        if (files is not null)
        {
            snap.Map = new();
            foreach (var file in files)
            {
                var c = StoreGuard.Read(file, Shortcut.CurrentSchemaVersion, r => r.Deserialize<Shortcut>(AutomationPortalJson.Options));
                if (c.Missing) continue;
                var s = c.Value;
                switch (c.Problem)
                {
                    case SettingsLoadProblem.NewerVersion:
                        s = ReadNewer(c);
                        snap.Errors.Add($"{Path.GetFileName(file)}: saved by a newer version (format {c.Version}).");
                        snap.Unsafe[file] = new(c.Problem, s?.Name ?? Path.GetFileName(file));
                        break;
                    case SettingsLoadProblem.CantRead:
                        snap.Errors.Add($"{Path.GetFileName(file)}: {c.Detail}");
                        snap.Unsafe[file] = new(c.Problem, Path.GetFileName(file));
                        snap.Incomplete = true;
                        break;
                    case SettingsLoadProblem.Damaged:
                        // Not blocked: a save copies the damaged file aside first (see Write).
                        snap.Errors.Add($"{Path.GetFileName(file)}: {c.Detail}");
                        snap.Incomplete = true;
                        break;
                }
                if (s is null && !prevByFile.TryGetValue(file, out s)) continue;

                if (snap.Map.TryGetValue(s.Id, out _))
                {
                    var current = snap.FileOf[s.Id];
                    var dups = snap.Dups.TryGetValue(s.Id, out var d) ? d : snap.Dups[s.Id] = new();
                    if (Same(file, _paths.ShortcutFile(s.Id)) && !Same(current, file))
                    {
                        dups.Add(current);
                        snap.Map[s.Id] = s; snap.FileOf[s.Id] = file;
                        snap.Errors.Add($"{Path.GetFileName(current)} has the same id as {Path.GetFileName(file)}; it is ignored.");
                    }
                    else
                    {
                        dups.Add(file);
                        snap.Errors.Add($"{Path.GetFileName(file)} has the same id as {Path.GetFileName(current)}; it is ignored.");
                    }
                    continue;
                }
                snap.Map[s.Id] = s;
                snap.FileOf[s.Id] = file;
            }
        }

        snap.Folders = ReadList<ShortcutFolder>(_paths.FoldersFile, ShortcutFolder.CurrentSchemaVersion, snap, first);
        snap.Automations = ReadList<Automation>(_paths.AutomationsFile, Automation.CurrentSchemaVersion, snap, first);
        snap.Snippets = ReadList<Snippet>(SnippetsFile, Snippet.CurrentSchemaVersion, snap, first);
        // An automation may have limits this version doesn't know, so none from a newer version runs here. Only in memory: the file stays as it is.
        if (snap.Unsafe.TryGetValue(_paths.AutomationsFile, out var b) && b.Problem == SettingsLoadProblem.NewerVersion)
            foreach (var a in snap.Automations ?? new())
            {
                a.Enabled = false;
                a.PausedReason = Strings.Get("StoreGuard_AutomationNewerVersion");
                a.SchemaVersion = Math.Max(a.SchemaVersion, Automation.CurrentSchemaVersion + 1);
            }
        return snap;
    }

    /// <summary>Null = keep what's in memory (unreadable, or damaged while the app was running; a save then copies the damaged file aside first, see Write).</summary>
    private static List<T>? ReadList<T>(string file, int version, Snapshot snap, bool first)
    {
        var (c, items) = StoreGuard.ReadList<T>(file, version);
        if (c.Problem == SettingsLoadProblem.None) return items;
        var name = Path.GetFileName(file);
        snap.Errors.Add(c.Problem == SettingsLoadProblem.NewerVersion ? $"{name}: saved by a newer version (format {c.Version})." : $"{name}: {c.Detail}");
        // Damaged when the app starts: start again with an empty list, but only once a copy of the file is safe.
        if (c.Problem == SettingsLoadProblem.Damaged && (!first || StoreGuard.KeepDamagedCopy(file, c) is not null)) return first ? new() : null;
        snap.Unsafe[file] = new(c.Problem, name);
        return c.Problem == SettingsLoadProblem.NewerVersion ? items : null;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private void CheckWritable(string path)
    {
        if (_unsafe.TryGetValue(path, out var b)) throw new LibraryException(StoreGuard.MessageFor(b.Problem, b.Label));
    }

    /// <summary>Also looks at the file itself: a synced folder may have brought in a newer version's file since the last load. Changes nothing.</summary>
    private void CheckUnchangedByNewer(string path, int version, string label)
    {
        CheckWritable(path);
        var c = StoreGuard.Read(path, version, _ => new object());
        if (c.Problem is SettingsLoadProblem.NewerVersion or SettingsLoadProblem.CantRead) throw new LibraryException(StoreGuard.MessageFor(c.Problem, label));
    }

    /// <summary>The file a save would write, and the one the shortcut was loaded from when that has another name.</summary>
    private protected override void CheckCanPersist(Shortcut s)
    {
        base.CheckCanPersist(s);
        var path = _paths.ShortcutFile(s.Id);
        CheckUnchangedByNewer(path, Shortcut.CurrentSchemaVersion, s.Name);
        if (_fileOf.TryGetValue(s.Id, out var from) && !Same(from, path)) CheckUnchangedByNewer(from, Shortcut.CurrentSchemaVersion, s.Name);
    }

    private void Write(string path, string text, int version, bool backup, bool createNew = false)
    {
        CheckWritable(path);
        var healthy = StoreGuard.CheckBeforeWrite(path, version);
        var bytes = new UTF8Encoding(false).GetBytes(text);
        _selfWrites[path] = Hash(bytes);
        try
        {
            if (createNew) WriteNew(path, bytes);
            else StoreFile.WriteText(path, text, backup && healthy);
        }
        catch (Exception ex) when (createNew && ex is IOException && File.Exists(path))
        {
            throw new LibraryException($"'{Path.GetFileName(path)}' appeared in the shortcuts folder just now, so nothing was overwritten. Try again.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"Couldn't save '{Path.GetFileName(path)}'. {ex.Message}", ex);
        }
        _rev++;
    }

    /// <summary>Writes a file that must not exist yet: temp file, then a move that fails instead of replacing anything.</summary>
    private static void WriteNew(string path, byte[] bytes)
    {
        var temp = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        try { File.Move(temp, path, overwrite: false); }
        catch
        {
            // The temp file was created above by this call (CreateNew).
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    protected override void PersistShortcut(Shortcut s)
    {
        CheckCanPersist(s);
        var path = _paths.ShortcutFile(s.Id);
        var text = AutomationPortalJson.Serialize(s, indented: true);
        if (!_createOnly) KeepPreviousVersion(s.Id, path, text);
        Write(path, text, Shortcut.CurrentSchemaVersion, backup: false, createNew: _createOnly);
        _fileOf[s.Id] = path;
    }

    /// <summary>Keeps the file a save is about to replace (with merge: true) plus any conflicting synced copies (with merge: false) in <see cref="Versions"/>. Never throws: a failure on one copy never stops the others or the save.</summary>
    private void KeepPreviousVersion(Guid id, string path, string next)
    {
        var nextBytes = new UTF8Encoding(false).GetBytes(next);
        var now = DateTimeOffset.Now;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Primary file being replaced keeps merge: true so rapid edits coalesce as before.
        var primary = File.Exists(path) ? path : _fileOf.TryGetValue(id, out var f) && File.Exists(f) ? f : null;
        if (primary is not null && seen.Add(primary))
            KeepOneVersion(id, primary, now, nextBytes, merge: true);

        // Conflicting synced copies each get their own version (merge: false); identical bytes are still deduplicated by hash.
        if (_fileOf.TryGetValue(id, out var tracked) && File.Exists(tracked) && seen.Add(tracked))
            KeepOneVersion(id, tracked, now, nextBytes, merge: false, onlyIfNew: true);

        if (_dupFiles.TryGetValue(id, out var dups))
        {
            foreach (var dup in dups)
            {
                if (File.Exists(dup) && seen.Add(dup))
                    KeepOneVersion(id, dup, now, nextBytes, merge: false, onlyIfNew: true);
            }
        }
    }

    private void KeepOneVersion(Guid id, string source, DateTimeOffset now, byte[] nextBytes, bool merge, bool onlyIfNew = false)
    {
        try
        {
            if (_unsafe.ContainsKey(source)) return;
            var r = StoreFile.ReadBytes(source);
            if (r.Status == StoreReadStatus.Unreadable)
                StoreDiagnostics.Report($"Couldn't keep the previous version of '{Path.GetFileName(source)}' in its history. {r.Error}");
            if (r.Status != StoreReadStatus.Ok) return;
            Versions.Keep(id, r.Bytes!, now, nextBytes, merge: merge, onlyIfNew: onlyIfNew);
        }
        catch (Exception ex)
        {
            StoreDiagnostics.Report($"Couldn't keep the previous version of a shortcut in its history. The shortcut was still saved. {ex.Message}", ex);
        }
    }

    /// <summary>True when the shortcut is in the library or still in Recently deleted, or when that can't be told for sure, so its version history must stay.</summary>
    private bool IsShortcutInUse(Guid id)
    {
        lock (Gate) if (ShortcutMap.ContainsKey(id) || _fileOf.ContainsKey(id) || _shortcutsIncomplete) return true;
        return File.Exists(_paths.ShortcutFile(id)) || RecentlyDeleted.MayHold(id);
    }

    /// <summary>A shortcut left Recently deleted for good: its versions go too, through the version history's own two-step purge.</summary>
    private void OnRemovedForGood(Guid id)
    {
        try
        {
            if (IsShortcutInUse(id)) return;
            Versions.MarkRemoved(id, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            StoreDiagnostics.Report($"Couldn't mark the version history of a removed shortcut for cleanup. {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Puts an earlier version back under the same id. The shortcut as it is now is kept in <see cref="Versions"/> first, so this can be
    /// undone; if that fails nothing is changed. Its folder, order, pin and automations stay as they are now. With
    /// <paramref name="keepCurrentSettings"/> its keyboard shortcut, Quick Run name and Send To setting stay too; otherwise the version's
    /// own come back, except a keyboard shortcut or Quick Run name another shortcut now uses. If another shortcut has the version's name,
    /// the current name is kept.
    /// </summary>
    public RestoreResult RestoreVersion(ShortcutVersion version, bool keepCurrentSettings = true)
    {
        var old = Versions.Read(version);
        string? renamedFrom = null, clearedHotkey = null, clearedAlias = null;
        lock (Gate)
        {
            if (!ShortcutMap.TryGetValue(version.ShortcutId, out var current))
                throw new LibraryException("That shortcut isn't in the library any more, so the version can't be restored. Use \"Open as copy\" instead.");
            var currentBytes = new UTF8Encoding(false).GetBytes(AutomationPortalJson.Serialize(current, indented: true));
            try { Versions.Keep(current.Id, currentBytes, DateTimeOffset.Now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
            {
                throw new LibraryException($"Couldn't keep the current version in the history first, so nothing was restored. {ex.Message}", ex);
            }

            old.Id = current.Id;
            old.FolderId = current.FolderId; old.SortOrder = current.SortOrder; old.Pinned = current.Pinned; old.CreatedAt = current.CreatedAt;
            if (keepCurrentSettings)
            {
                old.Hotkey = current.Hotkey; old.Alias = current.Alias; old.ShowInSendTo = current.ShowInSendTo;
            }
            else
            {
                var others = ShortcutMap.Values.Where(x => x.Id != current.Id).ToList();
                if (HotkeyKey(old.Hotkey) is { } hk && others.Any(x => HotkeyKey(x.Hotkey) == hk)) { clearedHotkey = old.Hotkey; old.Hotkey = null; }
                if (old.Alias is { } alias && !string.IsNullOrWhiteSpace(alias)
                    && others.Any(x => string.Equals(x.Alias?.Trim(), alias.Trim(), StringComparison.OrdinalIgnoreCase)))
                { clearedAlias = alias; old.Alias = null; }
            }
            if (string.IsNullOrWhiteSpace(old.Name) || IsNameTaken(old.Name, current.Id))
            {
                if (!string.IsNullOrWhiteSpace(old.Name)) renamedFrom = old.Name.Trim();
                old.Name = current.Name;
            }
            SaveLocked(old);
        }
        RaiseChanged(LibraryChange.Shortcuts);
        return new RestoreResult(GetById(old.Id) ?? old, asCopy: false, renamedFrom, removedFromDeleted: true, clearedHotkey, clearedAlias);
    }

    /// <summary>Adds an earlier version as a new shortcut (new id, unique name, no keyboard shortcut, Quick Run name or Send To). The shortcut it came from isn't touched.</summary>
    public ImportResult OpenVersionAsCopy(ShortcutVersion version)
    {
        var old = Versions.Read(version);
        old.Name = $"{(string.IsNullOrWhiteSpace(old.Name) ? "Shortcut" : old.Name.Trim())} (older version)";
        old.Pinned = false;
        return Import(old);
    }

    /// <summary>
    /// Moves the shortcut's file(s) into Recently deleted: copy, check the copy, and only then remove the original. Duplicate files with
    /// the same id (sync conflict copies) go the same way, or they would bring the shortcut back on the next reload. The file the
    /// library loaded it from is removed last, so a failure part-way leaves the shortcut in the library.
    /// </summary>
    protected override void PersistShortcutDeleted(Guid id)
    {
        var canonical = _paths.ShortcutFile(id);
        var main = _fileOf.TryGetValue(id, out var src) ? src : canonical;
        var paths = new List<string>();
        if (_dupFiles.TryGetValue(id, out var dups)) paths.AddRange(dups);
        if (!Same(main, canonical)) paths.Add(canonical);
        paths = paths.Where(p => !Same(p, main)).Distinct(StringComparer.OrdinalIgnoreCase).Append(main).ToList();
        foreach (var p in paths) CheckUnchangedByNewer(p, Shortcut.CurrentSchemaVersion, Path.GetFileName(p));
        var automations = AutomationList.Count(a => a.ShortcutId == id);
        var now = DateTimeOffset.Now;
        var staged = new List<(string Path, DeletedShortcut Entry)>();
        try
        {
            foreach (var p in paths.Where(File.Exists))
                staged.Add((p, RecentlyDeleted.Add(p, id, NameIn(p), automations, now)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            foreach (var (_, entry) in staged) TryDiscard(entry);
            throw ex as LibraryException ?? new LibraryException($"Couldn't move the shortcut to Recently deleted, so it wasn't deleted. {ex.Message}", ex);
        }
        for (var i = 0; i < staged.Count; i++)
        {
            var p = staged[i].Path;
            _selfWrites[p] = "";
            try { File.Delete(p); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _selfWrites.TryRemove(p, out _);
                for (var j = i; j < staged.Count; j++) TryDiscard(staged[j].Entry);
                throw new LibraryException($"Couldn't delete '{Path.GetFileName(p)}'. It may be open in another program.", ex);
            }
        }
        _dupFiles.Remove(id);
        _fileOf.Remove(id);
        _rev++;
    }

    private static string NameIn(string file)
    {
        var r = StoreFile.ReadText(file);
        try { if (r.Status == StoreReadStatus.Ok && AutomationPortalJson.Deserialize<Shortcut>(r.Text!) is { Name: { Length: > 0 } name }) return name; }
        catch (JsonException) { }
        return Path.GetFileNameWithoutExtension(file);
    }

    private void TryDiscard(DeletedShortcut entry)
    {
        try { RecentlyDeleted.DeletePermanently(entry); }
        catch (LibraryException ex) { StoreDiagnostics.Report(ex.Message); }
    }

    /// <summary>
    /// Brings a shortcut back from Recently deleted. Nothing that exists is overwritten: if its id is in use (in the library or as a
    /// file) it comes back as a copy with a new id and no keyboard shortcut, Quick Run name or Send To entry; if its name is taken it
    /// gets a number. When it keeps its id, a keyboard shortcut or Quick Run name another shortcut now uses is left off. Automations
    /// that used it work again only when it keeps its id.
    /// </summary>
    public RestoreResult Restore(DeletedShortcut entry)
    {
        var text = new UTF8Encoding(false).GetString(RecentlyDeleted.ReadData(entry)).TrimStart('﻿');
        Shortcut s;
        try { s = AutomationPortalJson.Deserialize<Shortcut>(text) ?? throw new LibraryException($"\"{entry.Name}\" is empty and can't be restored."); }
        catch (JsonException ex) { throw new LibraryException($"\"{entry.Name}\" is damaged and can't be restored.", ex); }

        var asCopy = false;
        string? renamedFrom = null, clearedHotkey = null, clearedAlias = null;
        lock (Gate)
        {
            if (s.Id == Guid.Empty || ShortcutMap.ContainsKey(s.Id) || _fileOf.ContainsKey(s.Id) || File.Exists(_paths.ShortcutFile(s.Id)))
            {
                do s.Id = Guid.NewGuid(); while (File.Exists(_paths.ShortcutFile(s.Id)));
                s.Hotkey = null; s.Alias = null; s.ShowInSendTo = false;
                asCopy = true;
            }
            else
            {
                if (HotkeyKey(s.Hotkey) is { } hk && ShortcutMap.Values.Any(x => HotkeyKey(x.Hotkey) == hk)) { clearedHotkey = s.Hotkey; s.Hotkey = null; }
                if (s.Alias is { } alias && !string.IsNullOrWhiteSpace(alias)
                    && ShortcutMap.Values.Any(x => string.Equals(x.Alias?.Trim(), alias.Trim(), StringComparison.OrdinalIgnoreCase)))
                { clearedAlias = alias; s.Alias = null; }
            }
            var baseName = string.IsNullOrWhiteSpace(s.Name) ? "Restored shortcut" : s.Name.Trim();
            var name = NameClash.Unique(baseName, n => IsNameTaken(n));
            if (name != baseName) renamedFrom = baseName;
            s.Name = name;
            if (s.FolderId is { } fid && !FolderList.Any(f => f.Id == fid)) s.FolderId = null;

            _createOnly = true;
            try { SaveLocked(s); }
            finally { _createOnly = false; }
        }
        RaiseChanged(LibraryChange.Shortcuts);

        var removed = true;
        try { RecentlyDeleted.DeletePermanently(entry); }
        catch (LibraryException ex) { removed = false; StoreDiagnostics.Report(ex.Message); }
        return new RestoreResult(GetById(s.Id) ?? s, asCopy, renamedFrom, removed, clearedHotkey, clearedAlias);
    }

    /// <summary>A hotkey in a form where the same keys compare equal ("Alt + Ctrl+K" and "ctrl+alt+k").</summary>
    private static string? HotkeyKey(string? hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey)) return null;
        return string.Join("+", hotkey.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.ToLowerInvariant() switch { "control" => "ctrl", "windows" or "lwin" or "rwin" => "win", var x => x })
            .Order(StringComparer.Ordinal));
    }

    protected override void PersistFolders()
    {
        StoreGuard.CheckItems(_paths.FoldersFile, ShortcutFolder.CurrentSchemaVersion, FolderList.Select(x => x.SchemaVersion));
        Write(_paths.FoldersFile, AutomationPortalJson.Serialize(FolderList, indented: true), ShortcutFolder.CurrentSchemaVersion, backup: true);
    }

    protected override void PersistAutomations()
    {
        StoreGuard.CheckItems(_paths.AutomationsFile, Automation.CurrentSchemaVersion, AutomationList.Select(x => x.SchemaVersion));
        Write(_paths.AutomationsFile, AutomationPortalJson.Serialize(AutomationList, indented: true), Automation.CurrentSchemaVersion, backup: true);
    }

    protected override void PersistSnippets()
    {
        StoreGuard.CheckItems(SnippetsFile, Snippet.CurrentSchemaVersion, SnippetList.Select(x => x.SchemaVersion));
        Write(SnippetsFile, AutomationPortalJson.Serialize(SnippetList, indented: true), Snippet.CurrentSchemaVersion, backup: true);
    }


    private void StartWatching()
    {
        Directory.CreateDirectory(_paths.LibraryFolder);
        _watcher = new FileSystemWatcher(_paths.LibraryFolder, "*.json") { IncludeSubdirectories = true, EnableRaisingEvents = true };
        FileSystemEventHandler h = (_, e) => OnFileEvent(e.FullPath);
        _watcher.Changed += h; _watcher.Created += h; _watcher.Deleted += h;
        _watcher.Renamed += (_, e) => OnFileEvent(e.FullPath);
        _watcher.Error += (_, e) => { StoreDiagnostics.Report("The library folder watcher stopped.", e.GetException()); ScheduleReload(400); };
    }

    private bool IsOurOwnWrite(string path)
    {
        if (!_selfWrites.TryGetValue(path, out var expected)) return false;
        if (expected.Length == 0) return !File.Exists(path);
        try { return Hash(File.ReadAllBytes(path)) == expected; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void OnFileEvent(string path)
    {
        try
        {
            if (path.StartsWith(RecentlyDeleted.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(Versions.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || IsOurOwnWrite(path)) return;
            ScheduleReload(400);
        }
        catch (Exception ex) { StoreDiagnostics.Report("Library file change handling failed.", ex); }
    }

    private void ScheduleReload(int delayMs)
    {
        lock (_timerGate)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            _debounce = new Timer(_ => BackgroundReload(), null, delayMs, Timeout.Infinite);
        }
    }

    /// <summary>Runs on a thread-pool timer: nothing may escape, or the whole app goes down.</summary>
    private void BackgroundReload()
    {
        try
        {
            var swapped = Load();
            bool again;
            lock (Gate) again = !swapped || (CanRetry(_unsafe) && _retries++ < 6);
            if (again) ScheduleReload(swapped ? 5000 : 200);
            if (swapped) RaiseChanged(All, external: true);
        }
        catch (Exception ex)
        {
            StoreDiagnostics.Report("Reloading the library failed. Automation Portal keeps using what it has.", ex);
        }
    }

    /// <summary>Re-reads everything from disk and raises Changed.</summary>
    public void Reload()
    {
        Load();
        RaiseChanged(All, external: true);
    }

    public void Dispose()
    {
        lock (_timerGate) { _disposed = true; _debounce?.Dispose(); _debounce = null; }
        _watcher?.Dispose();
    }
}
