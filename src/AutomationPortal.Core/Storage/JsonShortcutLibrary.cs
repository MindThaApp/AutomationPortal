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
/// <remarks>Names <see cref="IShortcutLibrary"/> itself: a member the base class doesn't have, like <see cref="WhyReadOnly(LibraryChange)"/>, would otherwise never be reached through it.</remarks>
public sealed class JsonShortcutLibrary : ShortcutLibraryBase, IShortcutLibrary, IDisposable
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
    private bool _reportedPaused;
    /// <summary>Hash of each file as this library last read or wrote it ("" = there was none), so a change made by something else is never written over.</summary>
    private readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Shortcuts something else changed since they were last saved here: the next save keeps that version in the history whatever the merge window says.</summary>
    private readonly HashSet<Guid> _editedElsewhere = new();
    /// <summary>While it isn't <see cref="LibraryFolderState.Ready"/> (drive removed, sync folder moved or emptied) everything stays in memory and nothing is saved.</summary>
    private LibraryFolderState _folder;
    private bool FolderGone => _folder != LibraryFolderState.Ready;
    /// <summary>What wasn't seen yet in a folder that came back. When it turns up with other contents, what is here is kept first.</summary>
    private readonly HashSet<string> _awaitedLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _awaitedShortcuts = new();
    private string? _arrived;
    private long _arrivedAt;
    private bool _shortcutsMissing;
    /// <summary>Sync apps' conflict copies that were already told.</summary>
    private readonly HashSet<string> _conflictsTold = new(StringComparer.OrdinalIgnoreCase);
    private bool _watch;
    private volatile bool _watcherLost;
    private int _explained;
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

    /// <summary>What is known from the last read or save; a locked file is looked at again by itself, and <see cref="IShortcutLibrary.Changed"/> tells when that changes this.</summary>
    public string? WhyReadOnly(LibraryChange what)
    {
        lock (Gate)
        {
            if (FolderGone) return FolderMessage;
            var file = what switch
            {
                LibraryChange.Folders => _paths.FoldersFile,
                LibraryChange.Automations => _paths.AutomationsFile,
                LibraryChange.Snippets => SnippetsFile,
                _ => null,   // each shortcut has its own file
            };
            if (file is null || !_unsafe.TryGetValue(file, out var b)) return null;
            return what == LibraryChange.Automations && b.Problem == SettingsLoadProblem.NewerVersion
                ? Strings.Format("StoreGuard_AutomationsPaused", b.Label) : StoreGuard.MessageFor(b.Problem, b.Label);
        }
    }

    /// <summary>
    /// True while the library folder isn't where it should be. Nothing is saved then. At start (nothing was ever loaded) it is for the person
    /// to say what to do: look again (<see cref="Reload"/>), use another folder, or start with an empty one (<see cref="CreateLibraryFolder"/>).
    /// </summary>
    public bool IsLibraryMissing { get { lock (Gate) return FolderGone; } }

    /// <summary>The same with the reason.</summary>
    public LibraryFolderState FolderState { get { lock (Gate) return _folder; } }

    private string FolderMessage => _paths.LibraryMessage(_folder, _loadedOnce);

    /// <summary>The settings could be read after all, and the library folder they name is the one this library has.</summary>
    public void SettingsWereRead()
    {
        lock (Gate) _paths.SettingsProblem = SettingsLoadProblem.None;
        Reload();
        if (_watch) ScheduleReload(FolderCheckMs);
    }

    /// <summary>Makes the library folder where it should be. Only for a person who chose to start a new library, or to use a folder that holds only lists. Changes nothing that is there.</summary>
    public void CreateLibraryFolder()
    {
        try { Directory.CreateDirectory(_paths.ShortcutsFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new LibraryException(ex.Message, ex); }
        Reload();
    }

    /// <summary>How many of the <see cref="LoadErrors"/> already had a message of their own (newer version, damaged list), so a summary doesn't count them again.</summary>
    public int ExplainedLoadErrors { get { lock (Gate) return _explained; } }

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
        _watch = watch;
        if (paths.LibraryMustExist && paths.LookAtLibrary() is not LibraryFolderState.Ready and var state)
        {
            // Moved, not synced yet, or on a drive that isn't connected. An empty library in its place would look as if everything was lost, and saves would go there.
            lock (Gate) NoteFolder(state);
            if (watch) ScheduleReload(FolderCheckMs);
            return;
        }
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
        public LibraryFolderState Folder;
        public List<string> Conflicts = new();
        public int Explained;
        public readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase);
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
            Dictionary<string, string> known;
            bool first;
            List<string> messages = new();
            lock (Gate)
            {
                start = _rev;
                first = !_loadedOnce;
                known = new(_known, StringComparer.OrdinalIgnoreCase);
                prevByFile = new(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, s) in ShortcutMap)
                    if (_fileOf.TryGetValue(id, out var f)) prevByFile[f] = s;
            }

            var snap = ReadAll(prevByFile, known, first);

            lock (Gate)
            {
                if (_rev != start) continue;
                if (snap.Folder != LibraryFolderState.Ready) { NoteFolder(snap.Folder); return true; }
                // Back again: what it replaces here may be newer than what is in it. When that can't be kept, stay as if it were still gone.
                if (!KeepWhatArrivalsReplace(snap, messages)) { NoteFolder(LibraryFolderState.CantKeep); return true; }
                NoteFolder(LibraryFolderState.Ready);
                foreach (var (k, v) in snap.Known) _known[k] = v;
                if (snap.Map is not null)
                {
                    foreach (var (id, file) in snap.FileOf)
                        if (known.TryGetValue(file, out var was) && snap.Known.TryGetValue(file, out var now) && was != now) _editedElsewhere.Add(id);
                    ShortcutMap = snap.Map;
                    _fileOf.Clear(); foreach (var (k, v) in snap.FileOf) _fileOf[k] = v;
                    _dupFiles.Clear(); foreach (var (k, v) in snap.Dups) _dupFiles[k] = v;
                }
                if (snap.Folders is not null) FolderList = snap.Folders;
                if (snap.Automations is not null) AutomationList = snap.Automations;
                if (snap.Snippets is not null) SnippetList = snap.Snippets;
                _unsafe.Clear(); foreach (var (k, v) in snap.Unsafe) _unsafe[k] = v;
                _shortcutsIncomplete = snap.Incomplete;
                _explained = snap.Explained;
                LoadErrors.Clear();
                LoadErrors.AddRange(snap.Errors);
                // An old conflict copy isn't news at every start; one that turns up while the app runs is.
                snap.Conflicts.RemoveAll(c => !_conflictsTold.Add(c) || (first && File.GetLastWriteTimeUtc(c) < DateTime.UtcNow.AddDays(-14)));
                if (snap.Conflicts.Count > 0) messages.Add(Strings.Format("StoreGuard_ConflictCopies", string.Join(", ", snap.Conflicts.Select(c => "\"" + Path.GetFileName(c) + "\""))));
                _loadedOnce = true;
                if (!CanRetry(snap.Unsafe)) _retries = 0;
            }
            foreach (var m in messages) StoreDiagnostics.Report(m);
            var newer = snap.Unsafe.Where(b => b.Value.Problem == SettingsLoadProblem.NewerVersion).ToList();
            ReportNewer(newer.Where(b => !Same(b.Key, _paths.AutomationsFile)).Select(b => b.Value.Label).ToList(), automations: newer.Any(b => Same(b.Key, _paths.AutomationsFile)));
            if (CanRetry(snap.Unsafe))
                StoreDiagnostics.Report("Some library files can't be read right now, so Automation Portal won't change them: " + string.Join("; ", snap.Errors));
            return true;
        }
        return false;
    }

    /// <summary>One message however many files it is, and only when it changed since the last load. Automations stop running then, so they have their own.</summary>
    private void ReportNewer(List<string> labels, bool automations)
    {
        if (automations && !_reportedPaused) StoreDiagnostics.Report(Strings.Format("StoreGuard_AutomationsPaused", Path.GetFileName(_paths.AutomationsFile)));
        _reportedPaused = automations;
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
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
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

    /// <summary>Says once why the library folder can't be used, and keeps looking at it. The caller holds the lock.</summary>
    private void NoteFolder(LibraryFolderState state)
    {
        if (_folder == state) return;
        _folder = state;
        if (state == LibraryFolderState.Ready) return;
        _watcherLost = true;   // a watcher doesn't come back by itself, and one on a renamed folder follows that folder
        if (state != LibraryFolderState.ComingBack) StoreDiagnostics.Report(FolderMessage);
    }

    /// <summary>The folder is there again: until it is used it isn't missing any more, but being looked at. The caller holds the lock.</summary>
    private void NoteBack() { if (FolderGone && _folder != LibraryFolderState.CantKeep) NoteFolder(LibraryFolderState.ComingBack); }

    /// <summary>Throws while the library folder is gone. A save would make a new, nearly empty library in its place.</summary>
    private void CheckFolder()
    {
        var look = _paths.LookAtLibrary();
        var there = look == LibraryFolderState.Ready;
        if (there && !FolderGone) return;
        if (!FolderGone) ReadAgain |= All;
        // Just back: read it before anything is saved to it. With a watcher that waits until the folder has stopped filling (see BackgroundReload).
        if (there && !_watch) { Load(); if (!FolderGone) { ReadAgain |= All; return; } }
        else if (there) NoteBack();
        else NoteFolder(look);
        if (_watch) ScheduleReload(FolderCheckMs);
        throw new LibraryException(FolderMessage);
    }

    private string? _returning;

    /// <summary>The names, sizes and times of the library's files; null when they can't be listed.</summary>
    private string? FolderLook()
    {
        try
        {
            return string.Join("|", new DirectoryInfo(_paths.LibraryFolder).EnumerateFiles("*.json", SearchOption.AllDirectories)
                .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Select(f => $"{f.FullName}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// A folder that is back may have other contents (the drive was pulled before the last writes were stored, or a sync client rolled it
    /// back), and may fill up bit by bit. Whenever a part of it is first read, everything in memory that it doesn't have is kept: lists as
    /// files next to theirs, changed shortcuts in the version history. Shortcuts that aren't there stay in the library until it has
    /// stopped filling, and then go to Recently deleted. False when something couldn't be kept. The caller holds the lock.
    /// </summary>
    private bool KeepWhatArrivalsReplace(Snapshot snap, List<string> messages)
    {
        if (FolderGone && _loadedOnce)
        {
            foreach (var f in new[] { _paths.FoldersFile, _paths.AutomationsFile, SnippetsFile }) { _awaitedLists.Add(f); _selfWrites.TryRemove(f, out _); }
            foreach (var s in ShortcutMap.Values.Where(s => s.SchemaVersion <= Shortcut.CurrentSchemaVersion))
            {
                _awaitedShortcuts.Add(s.Id);
                if (_fileOf.TryGetValue(s.Id, out var f)) _selfWrites.TryRemove(f, out _);
            }
            _arrived = null;
        }
        _shortcutsMissing = false;
        if (_awaitedLists.Count + _awaitedShortcuts.Count == 0) return true;

        var lists = new List<string>();
        var seenLists = new List<string>();
        var seenShortcuts = new List<Guid>();
        var gone = new List<string>();
        var changed = 0;
        // What was saved here meanwhile isn't theirs: theirs may still come.
        bool Ours(string file) => _selfWrites.TryGetValue(file, out var mine) && snap.Known.TryGetValue(file, out var now) && mine == now;
        bool See<T>(string file, List<T> mine, List<T>? theirs, int current)
        {
            if (theirs is null || !_awaitedLists.Contains(file) || Ours(file)) return true;
            seenLists.Add(file);
            return KeepList(file, mine, theirs, current, lists);
        }
        try
        {
            if (!See(_paths.FoldersFile, FolderList, snap.Folders, ShortcutFolder.CurrentSchemaVersion)
                || !See(_paths.AutomationsFile, AutomationList, snap.Automations, Automation.CurrentSchemaVersion)
                || !See(SnippetsFile, SnippetList, snap.Snippets, Snippet.CurrentSchemaVersion)) return false;
            if (snap.Map is { } map)
            {
                var now = DateTimeOffset.Now;
                var missing = new List<Shortcut>();
                foreach (var id in _awaitedShortcuts)
                {
                    if (!ShortcutMap.TryGetValue(id, out var mine)) seenShortcuts.Add(id);   // deleted here meanwhile
                    else if (!map.TryGetValue(id, out var theirs)) missing.Add(mine);
                    else if (!ReferenceEquals(mine, theirs) && !Ours(snap.FileOf[id]))       // the same object: its file couldn't be read yet
                    {
                        seenShortcuts.Add(id);
                        if (SameContent(mine, theirs)) continue;
                        Versions.Keep(id, Bytes(mine), now, onlyIfNew: true);
                        changed++;
                    }
                }
                if (missing.Count > 0)
                {
                    // One more shortcut or list since the last look: it is still filling.
                    var arrived = string.Join("|", map.Keys.Order()) + "|" + (_awaitedLists.Count - seenLists.Count);
                    if (arrived != _arrived) { _arrived = arrived; _arrivedAt = Environment.TickCount64; }
                    var wait = _awaitedLists.Except(seenLists, StringComparer.OrdinalIgnoreCase).Any(f => !File.Exists(f)) ? 2L * ArrivalWaitMs : ArrivalWaitMs;
                    var stopped = Environment.TickCount64 - _arrivedAt >= wait;
                    var deleted = stopped ? RecentlyDeleted.List() : new List<DeletedShortcut>();
                    foreach (var s in missing)
                    {
                        if (!stopped)
                        {
                            map[s.Id] = s;
                            snap.FileOf[s.Id] = _fileOf.TryGetValue(s.Id, out var file) ? file : _paths.ShortcutFile(s.Id);
                            _shortcutsMissing = true;
                            continue;
                        }
                        var bytes = Bytes(s);
                        if (!deleted.Any(d => d.ShortcutId == s.Id && !d.Damaged && RecentlyDeleted.ReadData(d).AsSpan().SequenceEqual(bytes)))
                            RecentlyDeleted.AddContent(bytes, s.Id.ToString("D") + ".json", s.Id, s.Name, AutomationList.Count(a => a.ShortcutId == s.Id), now);
                        seenShortcuts.Add(s.Id);
                        gone.Add("\"" + s.Name + "\"");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            StoreDiagnostics.Report("What was here before the library folder came back couldn't be kept. " + ex.Message, ex);
            return false;
        }
        _awaitedLists.ExceptWith(seenLists);
        _awaitedShortcuts.ExceptWith(seenShortcuts);
        if (lists.Count + changed > 0) messages.Add(ReturnedMessage(lists));
        if (gone.Count > 0) messages.Add(Strings.Format("StoreGuard_ShortcutsNotBack", string.Join(", ", gone)));
        return true;
    }

    private static string ReturnedMessage(List<string> lists) =>
        Strings.Get("StoreGuard_ReturnedDifferent") + (lists.Count > 0 ? " " + Strings.Format("StoreGuard_ReturnedLists", string.Join(", ", lists)) : "");

    private static byte[] Bytes(Shortcut s) => AutomationPortalJson.Utf8NoBom.GetBytes(AutomationPortalJson.Serialize(s, indented: true));

    /// <summary>Keeps the list in memory next to its file when the one in the file is another one. False when it couldn't.</summary>
    private static bool KeepList<T>(string file, List<T> mine, List<T> theirs, int current, List<string> kept)
    {
        if (mine.Count == 0 || mine.Any(i => VersionOf(i) > current) || Compared(mine) == Compared(theirs)) return true;
        if (StoreFile.KeepCopy(file, AutomationPortalJson.Utf8NoBom.GetBytes(AutomationPortalJson.Serialize(mine, indented: true)), "before-return") is not { } copy) return false;
        kept.Add("\"" + Path.GetFileName(copy) + "\"");
        return true;
    }

    private static int VersionOf(object? item) => item switch
    {
        ShortcutFolder f => f.SchemaVersion,
        Automation a => a.SchemaVersion,
        Snippet s => s.SchemaVersion,
        _ => 0,
    };

    /// <summary>When an automation last ran isn't something a person would miss, and it differs every time a library moves between two PCs.</summary>
    private static string Compared<T>(List<T> list) => AutomationPortalJson.Serialize(list is not List<Automation> automations ? list
        : (object)automations.Select(a => { var c = a.Clone(); c.LastRun = null; return c; }).ToList());

    private protected override (string Name, string? Message) KeepReplaced(LibraryChange list)
    {
        var (file, mine) = list switch
        {
            LibraryChange.Folders => (_paths.FoldersFile, AutomationPortalJson.Serialize(FolderList, indented: true)),
            LibraryChange.Automations => (_paths.AutomationsFile, AutomationPortalJson.Serialize(AutomationList, indented: true)),
            _ => (SnippetsFile, AutomationPortalJson.Serialize(SnippetList, indented: true)),
        };
        var r = StoreFile.ReadBytes(file);
        var copy = r.Status == StoreReadStatus.Unreadable ? null : StoreFile.KeepCopy(file, r.Bytes ?? AutomationPortalJson.Utf8NoBom.GetBytes(mine), "replaced");
        if (copy is null) throw new LibraryException(Strings.Format("StoreGuard_ReplacedNotKept", Path.GetFileName(file)));
        return (Path.GetFileName(copy), Strings.Format("StoreGuard_ReplacedKept", Path.GetFileName(file), Path.GetFileName(copy)));
    }

    private protected override (string Name, string? Message) KeepReplaced(Shortcut other)
    {
        KeepInHistory(other);
        _editedElsewhere.Remove(other.Id);
        return (other.Name, Strings.Format("StoreGuard_ReplacedInHistory", other.Name));
    }

    private void KeepInHistory(Shortcut other)
    {
        try { Versions.Keep(other.Id, Bytes(other), DateTimeOffset.Now, onlyIfNew: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            throw new LibraryException(Strings.Format("StoreGuard_ReplacedNotKept", other.Name), ex);
        }
    }

    /// <summary>How often to look for a library folder that is gone.</summary>
    internal int FolderCheckMs { get; set; } = 5000;

    /// <summary>How long nothing more may arrive in a folder that came back before a shortcut that isn't in it counts as deleted; twice that while a list isn't there either.</summary>
    internal int ArrivalWaitMs { get; set; } = 5 * 60_000;

    private Snapshot ReadAll(Dictionary<string, Shortcut> prevByFile, Dictionary<string, string> known, bool first)
    {
        var snap = new Snapshot();
        if ((!first || _paths.LibraryMustExist) && _paths.LookAtLibrary() is not LibraryFolderState.Ready and var state) { snap.Folder = state; return snap; }
        List<string>? files = null;
        try
        {
            files = Directory.EnumerateFiles(_paths.ShortcutsFolder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            snap.Conflicts = Directory.EnumerateFiles(_paths.LibraryFolder, "*.json").Concat(files).Where(ConflictCopy.Is).ToList();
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
                if (c.Problem != SettingsLoadProblem.CantRead) snap.Known[file] = c.Hash;
                var s = c.Value;
                switch (c.Problem)
                {
                    case SettingsLoadProblem.NewerVersion:
                        s = ReadNewer(c);
                        snap.Errors.Add($"{Path.GetFileName(file)}: saved by a newer version (format {c.Version}).");
                        snap.Unsafe[file] = new(c.Problem, s?.Name ?? Path.GetFileName(file));
                        snap.Explained++;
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

        snap.Folders = ReadList<ShortcutFolder>(_paths.FoldersFile, ShortcutFolder.CurrentSchemaVersion, snap, known, first);
        snap.Automations = ReadList<Automation>(_paths.AutomationsFile, Automation.CurrentSchemaVersion, snap, known, first);
        snap.Snippets = ReadList<Snippet>(SnippetsFile, Snippet.CurrentSchemaVersion, snap, known, first);
        // An automation may have limits this version doesn't know, so none from a newer version runs here. Only in memory: the file stays as it is.
        if (snap.Unsafe.TryGetValue(_paths.AutomationsFile, out var b) && b.Problem == SettingsLoadProblem.NewerVersion) PauseNewer(snap.Automations);
        return snap;
    }

    private static void PauseNewer(List<Automation>? automations)
    {
        foreach (var a in automations ?? new())
        {
            a.Enabled = false;
            a.PausedReason = Strings.Get("StoreGuard_AutomationNewerVersion");
            a.SchemaVersion = Math.Max(a.SchemaVersion, Automation.CurrentSchemaVersion + 1);
        }
    }

    /// <summary>
    /// Null = keep what's in memory: the file can't be read, is damaged while the app was running (it is copied aside first), or was there before and isn't now (a sync client replacing it, say).
    /// </summary>
    private static List<T>? ReadList<T>(string file, int version, Snapshot snap, Dictionary<string, string> known, bool first)
    {
        var (c, items) = StoreGuard.ReadList<T>(file, version);
        if (c.Missing && !first && known.TryGetValue(file, out var was) && was.Length > 0) return null;
        if (c.Problem != SettingsLoadProblem.CantRead) snap.Known[file] = c.Hash;
        if (c.Problem == SettingsLoadProblem.None) return items;
        var name = Path.GetFileName(file);
        snap.Errors.Add(c.Problem == SettingsLoadProblem.NewerVersion ? $"{name}: saved by a newer version (format {c.Version})." : $"{name}: {c.Detail}");
        // Damaged when the app starts: start again with an empty list, but only once a copy of the file is safe. Damaged while it runs: what
        // is loaded stays, and may only be saved once there is a copy. A save can't tell by itself: the JSON may be whole.
        if (c.Problem == SettingsLoadProblem.Damaged && StoreGuard.KeepDamagedCopy(file, c) is { } kept)
        {
            snap.Explained++;
            if (first || !known.TryGetValue(file, out var before) || before != c.Hash) StoreDiagnostics.Report(StoreGuard.MessageFor(c.Problem, name, kept));
            return first ? new() : null;
        }
        if (c.Problem == SettingsLoadProblem.NewerVersion) snap.Explained++;
        snap.Unsafe[file] = new(c.Problem, name);
        if (c.Problem == SettingsLoadProblem.Damaged) snap.Known.Remove(file);   // still news when the copy is made after all
        return c.Problem == SettingsLoadProblem.NewerVersion ? items : null;
    }

    private protected override void PrepareListChange(LibraryChange list, Guid id)
    {
        CheckFolder();
        switch (list)
        {
            case LibraryChange.Folders: FolderList = Current(_paths.FoldersFile, ShortcutFolder.CurrentSchemaVersion, FolderList, f => f.Id == id, list); break;
            case LibraryChange.Automations: AutomationList = Current(_paths.AutomationsFile, Automation.CurrentSchemaVersion, AutomationList, a => a.Id == id, list); break;
            case LibraryChange.Snippets: SnippetList = Current(SnippetsFile, Snippet.CurrentSchemaVersion, SnippetList, s => s.Id == id, list); break;
        }
    }

    /// <summary>
    /// The list as it is in the file now: <paramref name="mine"/> when nothing else wrote the file since it was read or saved here. Throws
    /// when it can't be read or saved, or when the item about to change was changed by something else (then the new one is in the library).
    /// </summary>
    private List<T> Current<T>(string file, int version, List<T> mine, Predicate<T> item, LibraryChange what)
    {
        var r = StoreFile.ReadBytes(file);
        var blocked = _unsafe.ContainsKey(file);
        if (!blocked && (r.Status == StoreReadStatus.Missing || (r.Status == StoreReadStatus.Ok && _known.TryGetValue(file, out var was) && was == Hash(r.Bytes!)))) return mine;

        var snap = new Snapshot();
        var list = ReadList<T>(file, version, snap, _known, first: false);
        _unsafe.Remove(file);
        if (snap.Unsafe.TryGetValue(file, out var b))
        {
            _unsafe[file] = b;
            if (b.Problem == SettingsLoadProblem.NewerVersion && list is not null)
            {
                // Taken in at once: its automations must not go on running as the older ones did.
                PauseNewer(list as List<Automation>);
                foreach (var (k, v) in snap.Known) _known[k] = v;
                Assign(list);
            }
            if (!blocked) { ReadAgain |= what; if (_watch) ScheduleReload(5000); }   // the screens turn off what can't be saved now, and a reload finds out when it can again
            throw new LibraryException(StoreGuard.MessageFor(b.Problem, b.Label));
        }
        if (list is not null && _awaitedLists.Contains(file))
        {
            var kept = new List<string>();
            if (!KeepList(file, mine, list, version, kept))
            {
                NoteFolder(LibraryFolderState.CantKeep);
                if (_watch) ScheduleReload(FolderCheckMs);
                throw new LibraryException(FolderMessage);
            }
            _awaitedLists.Remove(file);
            if (kept.Count > 0) StoreDiagnostics.Report(ReturnedMessage(kept));
        }
        foreach (var (k, v) in snap.Known) _known[k] = v;
        if (list is null) return mine;
        var before = mine.Find(item);
        var after = list.Find(item);
        ReadAgain |= what;
        if (AutomationPortalJson.Serialize(before) == AutomationPortalJson.Serialize(after)) return list;
        // Assigned here because the caller doesn't get it: the person should see what is there now.
        Assign(list);
        throw after is null ? DeletedElsewhere(Path.GetFileName(file)) : ChangedElsewhere(Path.GetFileName(file));
    }

    private void Assign<T>(List<T> list)
    {
        if (list is List<ShortcutFolder> folders) FolderList = folders;
        else if (list is List<Automation> automations) AutomationList = automations;
        else if (list is List<Snippet> snippets) SnippetList = snippets;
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

    /// <summary>
    /// Looks at the file a save would write, and at the one the shortcut was loaded from when that has another name. When something else
    /// changed it since, its version is taken into the library and the save is refused, so nobody's change is lost without being seen.
    /// </summary>
    private protected override void CheckCanPersist(Shortcut s)
    {
        base.CheckCanPersist(s);
        CheckFolder();
        var path = _paths.ShortcutFile(s.Id);
        CheckFile(path, s, own: !_fileOf.TryGetValue(s.Id, out var from) || Same(from, path));
        if (from is not null && !Same(from, path)) CheckFile(from, s, own: true);
    }

    private void CheckFile(string file, Shortcut s, bool own)
    {
        var c = StoreGuard.Read(file, Shortcut.CurrentSchemaVersion, r => r.Deserialize<Shortcut>(AutomationPortalJson.Options));
        if (c.Problem is SettingsLoadProblem.NewerVersion or SettingsLoadProblem.CantRead)
        {
            _unsafe[file] = new(c.Problem, s.Name);
            throw new LibraryException(StoreGuard.MessageFor(c.Problem, s.Name));
        }
        _unsafe.Remove(file);
        // Damaged: the save copies it aside first. Another file with the same id: the save keeps it in the version history.
        var seen = _known.TryGetValue(file, out var was) && was == c.Hash;
        _known[file] = c.Hash;
        if (c.Value is not { } there || !own || seen) return;
        there.Id = s.Id;
        ShortcutMap.TryGetValue(s.Id, out var mine);
        if (mine is not null && AutomationPortalJson.Serialize(mine) == AutomationPortalJson.Serialize(there)) return;
        // It only arrived now, after the folder came back: what is here may be newer.
        if (mine is not null && _awaitedShortcuts.Contains(s.Id)) { KeepInHistory(mine); _awaitedShortcuts.Remove(s.Id); }
        ShortcutMap[s.Id] = there;
        _fileOf[s.Id] = file;
        _editedElsewhere.Add(s.Id);
        ReadAgain |= LibraryChange.Shortcuts;
        throw ChangedElsewhere(s.Name);
    }

    private void Write(string path, string text, int version, bool backup, bool createNew = false, byte[]? encodedBytes = null)
    {
        CheckWritable(path);
        var healthy = StoreGuard.CheckBeforeWrite(path, version, expected: _known.GetValueOrDefault(path, ""));
        var bytes = encodedBytes ?? AutomationPortalJson.Utf8NoBom.GetBytes(text);
        var hash = Hash(bytes);
        _selfWrites[path] = hash;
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
        _known[path] = hash;
        _rev++;
    }

    /// <summary>Writes a file that must not exist yet: temp file, then a move that fails instead of replacing anything.</summary>
    private static void WriteNew(string path, byte[] bytes)
    {
        var temp = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes);
            AtomicFile.ToDisk(fs);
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
        var path = _paths.ShortcutFile(s.Id);
        var text = AutomationPortalJson.Serialize(s, indented: true);
        var bytes = AutomationPortalJson.Utf8NoBom.GetBytes(text);
        if (!_createOnly) KeepPreviousVersion(s.Id, path, bytes);
        Write(path, text, Shortcut.CurrentSchemaVersion, backup: false, createNew: _createOnly, encodedBytes: bytes);
        _fileOf[s.Id] = path;
    }

    /// <summary>Keeps the file a save is about to replace (with merge: true) plus any conflicting synced copies (with merge: false) in <see cref="Versions"/>. Never throws: a failure on one copy never stops the others or the save.</summary>
    private void KeepPreviousVersion(Guid id, string path, byte[] nextBytes)
    {
        var now = DateTimeOffset.Now;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Primary file being replaced keeps merge: true so rapid edits coalesce as before.
        var primary = File.Exists(path) ? path : _fileOf.TryGetValue(id, out var f) && File.Exists(f) ? f : null;
        // One that something else wrote is kept whatever the window says: it was never one of this session's own edits.
        var elsewhere = _editedElsewhere.Remove(id);
        if (primary is not null && seen.Add(primary))
            KeepOneVersion(id, primary, now, nextBytes, merge: !elsewhere, onlyIfNew: elsewhere);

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
        lock (Gate) if (ShortcutMap.ContainsKey(id) || _fileOf.ContainsKey(id) || _shortcutsIncomplete || FolderGone || !_loadedOnce) return true;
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
        Locked(() =>
        {
            if (!ShortcutMap.TryGetValue(version.ShortcutId, out var current))
                throw new LibraryException("That shortcut isn't in the library any more, so the version can't be restored. Use \"Open as copy\" instead.");
            var currentBytes = AutomationPortalJson.Utf8NoBom.GetBytes(AutomationPortalJson.Serialize(current, indented: true));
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
        });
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
        CheckFolder();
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
        byte[]? damaged = null;
        try
        {
            foreach (var p in paths.Where(File.Exists))
            {
                // Its file was damaged while the app ran: Recently deleted gets the shortcut as the app still has it, and the damaged file a copy next to where it was.
                if (Same(p, main) && Deleting is { } mine && StoreGuard.Read(p, Shortcut.CurrentSchemaVersion, r => r.Deserialize<Shortcut>(AutomationPortalJson.Options)) is { Problem: SettingsLoadProblem.Damaged } c)
                {
                    damaged = c.Bytes;
                    if (StoreGuard.KeepDamagedCopy(p, c) is null) throw new LibraryException(StoreGuard.MessageFor(c.Problem, mine.Name));
                    staged.Add((p, RecentlyDeleted.AddContent(AutomationPortalJson.Utf8NoBom.GetBytes(AutomationPortalJson.Serialize(mine, indented: true)), Path.GetFileName(p), id, mine.Name, automations, now)));
                }
                else staged.Add((p, RecentlyDeleted.Add(p, id, NameIn(p), automations, now)));
            }
            // Its file isn't there (it didn't come back with the folder, say): what the app still has is all there is.
            if (staged.Count == 0 && Deleting is { } last) RecentlyDeleted.AddContent(Bytes(last), Path.GetFileName(main), id, last.Name, automations, now);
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
            try
            {
                // A sync client may have repaired the damaged file just now: then what was kept isn't what would be deleted.
                if (damaged is not null && Same(p, main) && !damaged.AsSpan().SequenceEqual(File.ReadAllBytes(p))) throw new IOException("It changed just now.");
                File.Delete(p);
            }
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
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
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
        var text = AutomationPortalJson.Utf8NoBom.GetString(RecentlyDeleted.ReadData(entry)).TrimStart('﻿');
        Shortcut s;
        // A newer version's shortcut that this one can't parse is not damaged.
        if (StoreGuard.Parse(Encoding.UTF8.GetBytes(text), Shortcut.CurrentSchemaVersion, _ => new object()).Problem == SettingsLoadProblem.NewerVersion)
            throw new LibraryException(Strings.Format("StoreGuard_ShortcutNewerVersion", entry.Name));
        try { s = AutomationPortalJson.Deserialize<Shortcut>(text) ?? throw new LibraryException($"\"{entry.Name}\" is empty and can't be restored."); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new LibraryException($"\"{entry.Name}\" is damaged and can't be restored.", ex); }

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
        _watcher.Error += (_, _) => { _watcherLost = true; ScheduleReload(400); };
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
            LibraryFolderState was;
            var there = _paths.LookAtLibrary() == LibraryFolderState.Ready;
            lock (Gate) { was = _folder; if (there) NoteBack(); }
            if (was != LibraryFolderState.Ready && there && FolderLook() is var look && (look is null || look != _returning))
            {
                // It may still be filling (a sync client, a slow drive): use it once two looks in a row are the same.
                _returning = look;
                ScheduleReload(FolderCheckMs);
                TellIfFolderChanged(was);
                return;
            }
            _returning = null;
            // Before reading: a change that lands after the read is then seen by the new watcher.
            if (_watcherLost && there)
            {
                _watcherLost = false;
                _watcher?.Dispose();
                try { StartWatching(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { _watcherLost = true; }
            }
            var swapped = Load();
            bool gone, retry, missing;
            int tries;
            lock (Gate) { gone = FolderGone; missing = _shortcutsMissing; retry = CanRetry(_unsafe); tries = retry ? _retries++ : 0; }
            if (!swapped) ScheduleReload(200);
            else if (gone || _watcherLost) ScheduleReload(FolderCheckMs);
            // A file that can't be read may be free again any time: keep trying, up to once a minute.
            else if (retry) ScheduleReload(Math.Min(60_000, 5000 << Math.Min(tries, 4)));
            else if (missing) ScheduleReload(Math.Max(200, ArrivalWaitMs));
            if (swapped && !gone) RaiseChanged(All, external: true); else TellIfFolderChanged(was);
        }
        catch (Exception ex)
        {
            StoreDiagnostics.Report("Reloading the library failed. Automation Portal keeps using what it has.", ex);
        }
    }

    /// <summary>The screens say why the library can't be used, so they look again when that changes.</summary>
    private void TellIfFolderChanged(LibraryFolderState was)
    {
        bool changed;
        lock (Gate) changed = _folder != was;
        if (changed) RaiseChanged(All, external: true);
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
