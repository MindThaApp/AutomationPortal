using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>Why settings.json was not loaded as written.</summary>
public enum SettingsLoadProblem { None, CantRead, Damaged, NewerVersion }

public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly AutomationPortalPaths _paths;
    private readonly object _gate = new();
    private AppSettings _current;
    private bool _unreadable;
    /// <summary>What Windows said when settings.json or its backup couldn't be opened the last time.</summary>
    private string? _openError;

    /// <summary>Set when settings.json couldn't be used as it is: what was wrong and what is used instead. For the log; the user gets <see cref="AppSettings.FileNotice"/>.</summary>
    public string? LoadError { get; private set; }

    /// <summary>How long after a wait for a locked file the next changes only try it once, so a series of changes doesn't hold up the window.</summary>
    internal const int WaitAgainAfterMs = 5000;
    private readonly Action<int>? _wait;
    private readonly Func<long> _clock;
    private long? _waitedAt;
    private readonly Func<string, byte[], bool> _keepCopy;
    private readonly Action<string, string, bool> _write;
    /// <summary>What the last <see cref="Load"/> came upon.</summary>
    private Found _found;
    private enum Found { Usable, Locked, Damaged, Newer }
    private const string VersionProperty = "settingsVersion";

    /// <summary>Why settings.json isn't used as it was written (None when it is).</summary>
    public SettingsLoadProblem LoadProblem { get; private set; }

    /// <summary>The copy kept next to settings.json when it was saved by a newer version; null when no copy was made.</summary>
    public string? NewerVersionBackup { get; private set; }

    /// <summary>What to tell the person when settings.json is from a newer version, so changes are not saved; null when it isn't.</summary>
    public string? NewerVersionMessage { get { lock (_gate) return LoadProblem == SettingsLoadProblem.NewerVersion ? StoreGuard.MessageFor(LoadProblem, Path.GetFileName(_paths.SettingsFile)) : null; } }

    private bool _newerBackupTried;
    /// <summary>settings.json holds settings that were read, or written and read back. Only then may it take the place of the backup.</summary>
    private bool _mainIsGood = true;
    private string BackupFile => _paths.SettingsFile + ".bak";
    /// <summary>What settings.json held when it was last read or written here; null when there was none.</summary>
    private byte[]? _seen;
    /// <summary>The changes that aren't saved yet, oldest first. They are made again on what the file holds whenever it is read again.</summary>
    private readonly List<Action<AppSettings>> _waiting = new();
    /// <summary>A change was made that no save has taken along yet.</summary>
    private bool _unsaved;

    /// <summary>How a locked file is tried again: patiently at the start, briefly with a change, and without any wait in between and at exit.</summary>
    private enum Reading { AtStart, WithChange, Once }

    public JsonSettingsStore(AutomationPortalPaths paths) : this(paths, wait: null) { }

    /// <param name="wait">Waits between two tries to open a locked file (tests).</param>
    /// <param name="clock">Milliseconds that only go up (tests).</param>
    /// <param name="keepCopy">Keeps the bytes of a damaged file next to it and says whether that worked (tests).</param>
    /// <param name="write">Writes the text to the file, with or without a backup of the old one (tests: a full disk).</param>
    internal JsonSettingsStore(AutomationPortalPaths paths, Action<int>? wait, Func<long>? clock = null, Func<string, byte[], bool>? keepCopy = null,
        Action<string, string, bool>? write = null)
    {
        _paths = paths;
        _wait = wait;
        _clock = clock ?? (() => Environment.TickCount64);
        _keepCopy = keepCopy ?? StoreFile.KeepCopy;
        _write = write ?? StoreFile.WriteText;
        _current = Load(Reading.AtStart);
    }

    public AppSettings Current { get { lock (_gate) return _current; } }
    /// <summary>False while changes stay in memory because settings.json can't be read, or is damaged and couldn't be copied.</summary>
    public bool ChangesAreSaved { get { lock (_gate) return !_unreadable; } }
    /// <summary>
    /// Something in the settings is different now. Comes outside the store's lock, also for a change that couldn't be saved: it counts for this
    /// run. Then it comes once, before the error reaches the caller, and not again for the tries to save it.
    /// </summary>
    public event EventHandler<AppSettings>? Changed;

    /// <summary>
    /// Whether crash reports are on, each time that may have become different: after a change of it, and after settings.json could be read
    /// again. Comes before anything is saved, in the order of the changes. It is raised inside the store's lock, so handlers must be quick.
    /// </summary>
    public event Action<bool>? CrashReportsDecided;

    /// <summary>
    /// A change couldn't be saved although settings.json could be read, so it waits in memory for <see cref="SaveWaiting"/>. Comes on the
    /// thread that made the change, outside the store's lock, before the error reaches the caller. After a failed <see cref="UpdateIfSaved"/>
    /// it comes only when other changes wait.
    /// </summary>
    public event Action? SaveFailed;

    /// <param name="taken">What was just read of settings.json, when the caller did.</param>
    private AppSettings Load(Reading how, StoreRead? taken = null)
    {
        var settings = LoadFile(how, taken);
        if (_found != Found.Locked) _waitedAt = null;
        return settings;
    }

    private AppSettings LoadFile(Reading how, StoreRead? taken)
    {
        var r = taken ?? Read(_paths.SettingsFile, how);
        LoadError = null;
        LoadProblem = SettingsLoadProblem.None;
        _seen = r.Bytes;
        if (r.Status == StoreReadStatus.Unreadable) return CantOpen("settings.json", r);
        if (r.Status == StoreReadStatus.Missing)
        {
            var bak = Read(BackupFile, how);
            if (bak.Status == StoreReadStatus.Unreadable) return CantOpen("settings.json is missing and settings.json.bak", bak);
            if (bak.Status == StoreReadStatus.Ok)
            {
                var last = FromBackup(bak);
                LoadError = last is null
                    ? "settings.json is missing and settings.json.bak is damaged. Defaults are used."
                    : "settings.json is missing. The settings come from settings.json.bak.";
                last ??= ChoiceUnknown(CrashChoiceProblem.DamagedOrMissing);
                _found = Found.Usable;
                _mainIsGood = false;
                _unreadable = false;
                return last;
            }
        }
        if (r.Status == StoreReadStatus.Ok && IsNewer(r.Bytes!)) return FromNewer(r);
        _found = Found.Usable;
        _mainIsGood = r.Status == StoreReadStatus.Ok;
        var settings = Interpret(r, how);
        _unreadable = _found == Found.Locked || HasNoCopy(settings);   // only now: had anything above failed, the next save would write the defaults over the real file
        return settings;
    }

    private AppSettings CantOpen(string what, StoreRead r)
    {
        _unreadable = true;
        _found = Found.Locked;
        LoadProblem = SettingsLoadProblem.CantRead;
        _openError = r.Error;
        LoadError = $"{what} can't be read right now ({r.Error}). Automation Portal is using default settings and won't overwrite your file.";
        return ChoiceUnknown(CrashChoiceProblem.CantOpen);
    }

    /// <summary>
    /// Saved by a newer version: this one would drop what it doesn't know with the next save. One copy is kept, defaults are used, and the
    /// file is never written; changes count for this session only.
    /// </summary>
    private AppSettings FromNewer(StoreRead r)
    {
        _unreadable = true;
        _found = Found.Newer;
        LoadProblem = SettingsLoadProblem.NewerVersion;
        var version = StoreGuard.Parse(r.Bytes!, AppSettings.CurrentVersion, _ => new object(), VersionProperty).Version;
        if (!_newerBackupTried) { _newerBackupTried = true; NewerVersionBackup = StoreFile.KeepCopy(_paths.SettingsFile, r.Bytes!, "newer-v" + version); }
        LoadError = $"settings.json was saved by a newer version of Automation Portal (settings version {version}; this version reads up to {AppSettings.CurrentVersion}). "
            + "The file is left untouched" + (NewerVersionBackup is null ? " (a copy could not be made)" : $" and a copy was kept as {Path.GetFileName(NewerVersionBackup)}")
            + ". Changes count for this session only.";
        var s = ChoiceUnknown(CrashChoiceProblem.CantOpen);
        s.FileNotice = SettingsFileNotice.None;   // LoadProblem says it
        s.LibraryUnknown = SettingsLoadProblem.NewerVersion;
        return s;
    }

    /// <summary>
    /// settings.json is gone or damaged, but its .bak still has the settings before the last change: go on from those. That change may have
    /// been the choice for crash reports, so they are off until the user chooses again, or the place of the library, so that is asked. Null when the .bak is damaged too.
    /// </summary>
    private static AppSettings? FromBackup(StoreRead bak)
    {
        if (Parse(bak.Text!) is not { } last) return null;
        Migrate(last);
        last.CrashReportsChoice = false;
        last.CrashChoiceLost = true;
        last.CrashChoiceProblem = CrashChoiceProblem.DamagedOrMissing;
        // That change may also have taken access away from an app or from links, so nothing keeps it without being asked again.
        last.ShareWithPortalApps = false;
        last.LinksMode = last.LinksMode == LinkMode.Never ? LinkMode.Never : LinkMode.Ask;
        last.ShortcutLinkModes = (last.ShortcutLinkModes ?? new()).Where(m => m.Value == LinkMode.Never).ToDictionary(m => m.Key, m => m.Value);
        last.LinkTrustedShortcutIds = new();
        last.AllowedCallers = new();
        last.AllowedCallerShortcuts = new();
        last.AllowedCallerPrograms = new();
        last.FileNotice = SettingsFileNotice.FromBackup;
        last.LibraryUnknown = SettingsLoadProblem.Damaged;
        last.SettingsVersion = AppSettings.CurrentVersion;   // a newer one stays in the .bak, which is never replaced; what is saved from here is this version's
        return last;
    }

    /// <summary>settings.json is damaged and there is no copy of it yet, so it must not be written.</summary>
    private static bool HasNoCopy(AppSettings s) => s.FileNotice is SettingsFileNotice.NotSaved or SettingsFileNotice.NotSavedFromBackup;

    /// <summary>Null when the text holds no settings.</summary>
    private static AppSettings? Parse(string text)
    {
        try { return AutomationPortalJson.Deserialize<AppSettings>(text) is { } s && HoldsSettings(text, s) ? s : null; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Whether the text has at least one setting this app knows. A file without any ("{}") is never one it wrote: whatever was chosen is lost,
    /// which is not the same as "never chose".
    /// </summary>
    private static bool HoldsSettings(string text, AppSettings read)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.EnumerateObject().Any(p => read.ExtraFields?.ContainsKey(p.Name) != true);
    }

    /// <summary>
    /// Whether a save may put the present settings.json in the place of settings.json.bak. Never over one from a newer version, and over a
    /// damaged one only once that has been copied. Tries the file once, without waiting: when in doubt the backup stays.
    /// </summary>
    private bool BackupMayBeReplaced()
    {
        var bak = StoreFile.ReadText(BackupFile, 1);
        if (bak.Status != StoreReadStatus.Ok) return bak.Status == StoreReadStatus.Missing;
        if (IsNewer(bak.Bytes!)) return false;
        return IsGood(bak) || _keepCopy(_paths.SettingsFile, bak.Bytes!);
    }

    private static bool IsGood(StoreRead r) => Parse(r.Text!) is not null && System.Text.Unicode.Utf8.IsValid(r.Bytes);

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>Saved by a version with newer settings, even if this one can't make sense of the rest.</summary>
    private static bool IsNewer(byte[] bytes) =>
        StoreGuard.Parse(bytes, AppSettings.CurrentVersion, _ => new object(), VersionProperty).Problem == SettingsLoadProblem.NewerVersion;

    private void Save(AppSettings settings)
    {
        var text = AutomationPortalJson.Serialize(settings, indented: true);
        var onDisk = StoreFile.ReadText(_paths.SettingsFile, 1);
        if (onDisk.Status == StoreReadStatus.Unreadable) throw new IOException(onDisk.Error);
        // Came just now: the next change finds it when it is made. Nothing here writes over it.
        if (onDisk.Status == StoreReadStatus.Ok && IsNewer(onDisk.Bytes!)) throw new IOException(StoreGuard.MessageFor(SettingsLoadProblem.NewerVersion, Path.GetFileName(_paths.SettingsFile)));
        var backup = false;
        if (onDisk.Status == StoreReadStatus.Missing) _mainIsGood = false;
        else if (Same(onDisk.Bytes, _seen)) backup = _mainIsGood && BackupMayBeReplaced();
        else KeepForeign(onDisk);
        _write(_paths.SettingsFile, text, backup);
        _seen = AutomationPortalJson.Utf8NoBom.GetBytes(text);
        // After a damaged, missing or foreign file the backup waits for the save after this one, and only if this one can be read back.
        if (!_mainIsGood) _mainIsGood = StoreFile.ReadText(_paths.SettingsFile, 1).Text == text;
    }

    /// <summary>
    /// settings.json is not what was last read or written here: someone else put it there since <see cref="TakeOver"/> looked, or it is damaged. It is copied under its own name, a good one too:
    /// as the backup it would be gone with the save after this one. Without a copy nothing may be written, so this throws. The same bytes
    /// are copied only once, so two programs that write by turns leave one copy for each different file.
    /// </summary>
    private void KeepForeign(StoreRead onDisk)
    {
        _mainIsGood = false;
        if (!_keepCopy(_paths.SettingsFile, onDisk.Bytes!)) throw new IOException(Strings.Get("SettingsStore_ForeignNotCopied"));
    }

    /// <summary>
    /// Update comes here on every call while the file can't be opened, so it waits less than the start does, and not every time. The wait
    /// counts for settings.json and its backup together: only a <see cref="Load"/> that found neither locked ends it.
    /// </summary>
    private StoreRead Read(string file, Reading how)
    {
        if (how == Reading.AtStart) return StoreFile.ReadText(file, 5, _wait);
        var waits = how == Reading.WithChange && (_waitedAt is not { } at || _clock() - at >= WaitAgainAfterMs);
        var r = StoreFile.ReadText(file, waits ? 3 : 1, _wait);
        if (waits && r.Status == StoreReadStatus.Unreadable) _waitedAt = _clock();
        return r;
    }

    /// <summary>Keeps a copy of a damaged settings.json. Without one nothing is written to the file; <see cref="Update"/> tries again.</summary>
    private string KeepDamaged(StoreRead r, AppSettings settings)
    {
        _found = Found.Damaged;
        LoadProblem = SettingsLoadProblem.Damaged;
        _mainIsGood = false;
        var kept = _keepCopy(_paths.SettingsFile, r.Bytes!) && LastBackupIsKept();
        settings.FileNotice = kept ? SettingsFileNotice.None : SettingsFileNotice.NotSaved;
        return kept ? "A copy was kept next to it." : "A copy couldn't be made, so the file is left untouched and changes to it aren't saved.";
    }

    /// <summary>Keeps settings.json.bak too: it may be the last good one, and the second save from now on writes over it.</summary>
    private bool LastBackupIsKept()
    {
        var bak = StoreFile.ReadText(BackupFile, 1);
        return bak.Status == StoreReadStatus.Missing || (bak.Status == StoreReadStatus.Ok && StoreFile.KeepCopy(_paths.SettingsFile, bak.Bytes!, "before-damage") is not null);
    }

    private AppSettings Interpret(StoreRead r, Reading how)
    {
        switch (r.Status)
        {
            case StoreReadStatus.Missing when how != Reading.AtStart || HadEarlierFile():
                LoadError = "settings.json is missing although there was one before, and there is no settings.json.bak. Defaults are used.";
                return ChoiceUnknown(CrashChoiceProblem.DamagedOrMissing);
            case StoreReadStatus.Ok:
                try
                {
                    var loaded = AutomationPortalJson.Deserialize<AppSettings>(r.Text!) ?? throw new JsonException("The file holds no settings.");
                    if (!HoldsSettings(r.Text!, loaded)) throw new JsonException("The file holds no settings.");
                    if (!System.Text.Unicode.Utf8.IsValid(r.Bytes))
                    {
                        // Damaged, although the rest can be used as read. Bytes that aren't text may have been the name of the choice for crash
                        // reports, so "never chose" can't be trusted; a choice that is there counts.
                        var copy = KeepDamaged(r, loaded);
                        if (!HasNoCopy(loaded)) loaded.FileNotice = SettingsFileNotice.DamagedInPart;
                        if (loaded.CrashReportsChoice is null) loaded.CrashChoiceLost = true;
                        if (loaded.LibraryFolder?.Contains('\uFFFD') ?? true) loaded.LibraryUnknown = SettingsLoadProblem.Damaged;   // the same for the place of the library
                        LoadError = "settings.json is damaged (it holds bytes that aren't UTF-8 text). The settings that could be read are used. "
                            + (loaded.CrashChoiceLost ? "Crash reports are off until the user chooses again. " : "The choice for crash reports could be read and still counts. ") + copy;
                    }
                    // "Can't be read" and "newer" were true for a moment, not for this file; only the person's choice ends the question.
                    if (loaded.LibraryUnknown != SettingsLoadProblem.None) loaded.LibraryUnknown = SettingsLoadProblem.Damaged;
                    if (loaded.CrashChoiceLost)
                    {
                        loaded.CrashReportsChoice = false;
                        loaded.CrashChoiceProblem = CrashChoiceProblem.DamagedOrMissing;
                    }
                    if (Migrate(loaded) && !HasNoCopy(loaded))
                    {
                        // Not saved now is fine: the next save takes it along. A file that others are reading gives the second error.
                        try { Save(loaded); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                    return loaded;
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException)   // the second one: half an escaped character
                {
                    var bak = Read(BackupFile, how);
                    if (bak.Status == StoreReadStatus.Unreadable) return CantOpen("settings.json is damaged and settings.json.bak", bak);
                    if (bak.Status == StoreReadStatus.Ok && FromBackup(bak) is { } last)
                    {
                        LoadError = $"settings.json is damaged ({ex.Message}). The settings come from settings.json.bak. " + KeepDamaged(r, last);
                        last.FileNotice = HasNoCopy(last) ? SettingsFileNotice.NotSavedFromBackup : SettingsFileNotice.DamagedFromBackup;
                        return last;
                    }
                    var defaults = ChoiceUnknown(CrashChoiceProblem.DamagedOrMissing);
                    LoadError = $"settings.json is damaged ({ex.Message}). Defaults are used. " + KeepDamaged(r, defaults);
                    if (!HasNoCopy(defaults)) defaults.FileNotice = SettingsFileNotice.Defaults;
                    return defaults;
                }
        }
        return new AppSettings { SettingsVersion = AppSettings.CurrentVersion };
    }

    /// <summary>Defaults, but with crash reports explicitly off, so that a later save doesn't turn a lost "off" into "never chose".</summary>
    private static AppSettings ChoiceUnknown(CrashChoiceProblem problem) =>
        new()
        {
            SettingsVersion = AppSettings.CurrentVersion, CrashReportsChoice = false, CrashChoiceProblem = problem, CrashChoiceLost = problem == CrashChoiceProblem.DamagedOrMissing,
            FileNotice = problem == CrashChoiceProblem.CantOpen ? SettingsFileNotice.CantOpen : SettingsFileNotice.Defaults,
            LibraryUnknown = problem == CrashChoiceProblem.CantOpen ? SettingsLoadProblem.CantRead : SettingsLoadProblem.Damaged,
        };

    /// <summary>Whether a kept damaged copy says that a missing settings.json is no first start (a backup was looked at before).</summary>
    private bool HadEarlierFile()
    {
        var name = Path.GetFileName(_paths.SettingsFile);
        try
        {
            return Directory.EnumerateFiles(_paths.RoamingRoot, name + ".*").Select(Path.GetFileName).Any(f =>
                new[] { ".corrupt-", ".before-damage-", ".newer-v" }.Any(tag => f!.StartsWith(name + tag, StringComparison.OrdinalIgnoreCase)));
        }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Reads settings.json again after it couldn't be read. True when it is in use now.</summary>
    public bool TryAgain()
    {
        lock (_gate)
        {
            if (!_unreadable) return LoadProblem == SettingsLoadProblem.None;
            if (!File.Exists(_paths.SettingsFile)) return false;
        }
        try { Apply(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // it was read; what waits is still tried
        lock (_gate) return !_unreadable && LoadProblem == SettingsLoadProblem.None;
    }

    /// <summary>
    /// Takes over what something else (the command line, a second copy of the app) saved since, so the change is made to that and not to an
    /// older copy. What isn't saved here yet is made again on it. True when there was something new. The caller holds the lock.
    /// </summary>
    private bool TakeOver()
    {
        if (_unreadable) return false;
        // Missing, locked or damaged now: what is in memory stays, and Save decides what may happen to the file.
        var onDisk = StoreFile.ReadText(_paths.SettingsFile, 1);
        if (onDisk.Status != StoreReadStatus.Ok || Same(onDisk.Bytes, _seen) || !(IsNewer(onDisk.Bytes!) || IsGood(onDisk))) return false;
        return ReadAgain(Reading.Once, onDisk);   // not read twice: it could be locked by then
    }

    /// <summary>Moves defaults forward, but only for people still on the old default. Returns true when something changed.</summary>
    private static bool Migrate(AppSettings s)
    {
        if (s.SettingsVersion >= AppSettings.CurrentVersion) return false;
        if (string.Equals(s.QuickRunHotkey?.Replace(" ", ""), AppSettings.OldQuickRunHotkey, StringComparison.OrdinalIgnoreCase))
            s.QuickRunHotkey = AppSettings.DefaultQuickRunHotkey;
        s.SettingsVersion = AppSettings.CurrentVersion;
        return true;
    }

    /// <summary>
    /// Makes a change and saves it. While settings.json can't be written the change is kept, and made once more on what the file holds as soon
    /// as it can be used. So <paramref name="change"/> may run several times, later, and on any thread: it has to set values (not switch
    /// them over), and must not read controls.
    /// </summary>
    public void Update(Action<AppSettings> change) => Apply(change);

    /// <summary>
    /// Makes a change only if it can be saved now. Otherwise this throws an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>,
    /// and the change is gone: it doesn't count, isn't announced, and no later save takes it along. Other changes that wait go on waiting.
    /// For a change that something else follows at once, such as a restart. Tries the file once, without waiting. <paramref name="change"/> may
    /// only set whole values (not alter a list), and not the choice for crash reports.
    /// </summary>
    public void UpdateIfSaved(Action<AppSettings> change)
    {
        AppSettings? tell = null;
        var othersWait = false;
        var saved = false;
        try
        {
            lock (_gate)
            {
                if (_unreadable ? ReadAgain(Reading.Once) : TakeOver())
                {
                    tell = _current;   // what the file holds, with the changes that waited
                    CrashReportsDecided?.Invoke(_current.SendCrashReports);
                }
                if (_unreadable) throw new IOException(_found switch
                {
                    Found.Locked => _openError,
                    Found.Newer => StoreGuard.MessageFor(SettingsLoadProblem.NewerVersion, Path.GetFileName(_paths.SettingsFile)),
                    _ => "settings.json is damaged and couldn't be copied.",
                });
                var next = _current.Copy();
                change(next);
                if (next.CrashReportsChoice != _current.CrashReportsChoice) throw new ArgumentException("The choice for crash reports has to go through Update.", nameof(change));
                othersWait = _unsaved;
                Save(next);
                othersWait = false;
                _unsaved = false;   // the others were in it
                _waiting.Clear();
                tell = _current = next;
                saved = true;
            }
        }
        finally
        {
            if (othersWait) SaveFailed?.Invoke();
            if (tell is not null) Tell(tell, failed: !saved);
        }
    }

    /// <summary>Raises <see cref="Changed"/>. While an error is on its way to the caller, one from a listener must not take its place.</summary>
    private void Tell(AppSettings now, bool failed)
    {
        try { Changed?.Invoke(this, now); }
        catch (Exception ex) when (failed) { StoreDiagnostics.Report("Something that follows a settings change failed.", ex); }
    }

    /// <summary>
    /// Tries once, without waiting, to save what couldn't be saved so far, also when nothing new was changed. False when changes are still
    /// only in memory.
    /// </summary>
    public bool SaveWaiting()
    {
        lock (_gate) if (!_unreadable && !_unsaved) return true;
        try { Apply(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        lock (_gate) return !_unsaved;
    }

    /// <summary>
    /// Before a restart: true when the next start finds settings.json or its backup, after a try to save when neither is there. Without them
    /// it would take itself for the very first start, with automations running, the default library and no choice about crash reports.
    /// </summary>
    public bool NextStartFindsSettings()
    {
        bool Found() => File.Exists(_paths.SettingsFile) || File.Exists(BackupFile);
        if (Found()) return true;
        SaveWaiting();
        return Found();
    }

    private void Apply(Action<AppSettings>? change)
    {
        AppSettings? tell = null;
        var failed = false;
        try
        {
            lock (_gate)
            {
                var reportsWere = _current.SendCrashReports;
                // The real file may hold the library location and more; only write once we have actually read it.
                var readAgain = _unreadable ? ReadAgain(change is null ? Reading.Once : Reading.WithChange) : TakeOver();
                if (readAgain) tell = _current;   // even when the save fails: everything on screen has to follow
                try
                {
                    if (change is not null)
                    {
                        change(_current);
                        _unsaved = true;
                        _waiting.Add(change);
                        tell = _current;   // it counts from now on, saved or not
                    }
                }
                finally { if (readAgain || _current.SendCrashReports != reportsWere) CrashReportsDecided?.Invoke(_current.SendCrashReports); }
                if (_unsaved && !_unreadable)
                {
                    failed = true;
                    Save(_current);
                    failed = false;
                    _unsaved = false;
                    _waiting.Clear();
                }
            }
        }
        finally
        {
            if (failed && change is not null) SaveFailed?.Invoke();
            if (tell is not null) Tell(tell, failed);
        }
    }

    /// <summary>What the line in Settings says once the settings in use stay although settings.json is gone or damaged.</summary>
    /// <param name="was">What it said about the settings in use.</param>
    /// <param name="now">What it would say about the file that is there now.</param>
    private static SettingsFileNotice NoticeWhenKept(SettingsFileNotice was, SettingsFileNotice now)
    {
        if (now is SettingsFileNotice.NotSaved or SettingsFileNotice.NotSavedFromBackup)
            return was == SettingsFileNotice.NotSavedFromBackup ? was : SettingsFileNotice.NotSaved;
        return was switch
        {
            // They are saved again, so only where they came from is left to say.
            SettingsFileNotice.NotSavedFromBackup => SettingsFileNotice.DamagedFromBackup,
            SettingsFileNotice.NotSaved => now == SettingsFileNotice.DamagedInPart ? now : SettingsFileNotice.Defaults,
            SettingsFileNotice.CantOpen => SettingsFileNotice.Defaults,
            _ => was,
        };
    }

    /// <summary>The person had switched crash reports off here before a newer version's file came.</summary>
    private bool _reportsOffHere;

    /// <summary>
    /// Loads settings.json again and makes the waiting changes on what it holds. False when it is still locked: then everything stays as it is,
    /// and the same when a try without a new change finds it still damaged and not copied, so that such tries can go on without a word.
    /// The choice couldn't be read before, so reading it now doesn't turn crash reports on: only the user's own choice, which is then among
    /// those changes, does that in this run. A stored "off" is a plain off. A stored "on" stays in the file and counts from the next start.
    /// After a start with a locked file they stay off until the next start. Reports that are on already, because the choice in a damaged file
    /// could be read, stay on.
    /// </summary>
    /// <param name="taken">Something else saved this while the file was in use here, so nothing was wrong with it. A choice that is off here stays off.</param>
    private bool ReadAgain(Reading how, StoreRead? taken = null)
    {
        var before = LoadProblem;
        var again = Load(how, taken);
        if (_found == Found.Locked) return false;
        if (_found == Found.Newer)
        {
            // Nothing in it is used, so what is in use stays: defaults would, for one, start automations the person has paused.
            if (_current is { CrashChoiceProblem: CrashChoiceProblem.None, CrashChoiceLost: false, CrashReportsChoice: false }) _reportsOffHere = true;
            if (before == SettingsLoadProblem.NewerVersion) return false;
            again = _current.Copy();
            again.CrashChoiceProblem = CrashChoiceProblem.CantOpen;
            again.FileNotice = SettingsFileNotice.None;   // LoadProblem says it
            if (again.LibraryUnknown == SettingsLoadProblem.CantRead) again.LibraryUnknown = SettingsLoadProblem.NewerVersion;
            _current = again;
            return true;
        }
        if (how == Reading.Once && HasNoCopy(again) && again.FileNotice == _current.FileNotice) return false;
        if (!_mainIsGood && _current.LibraryUnknown == SettingsLoadProblem.None)
        {
            // Real settings are in use, and what is there now is gone, damaged or an older backup: they stay, with every change in them.
            _current = _current.Copy();
            _current.FileNotice = NoticeWhenKept(_current.FileNotice, again.FileNotice);
            if (!_unreadable) _unsaved = true;   // the file doesn't hold them
            return true;
        }
        // Gone since it couldn't be opened. Saved at once, so that the next start doesn't take itself for the very first one.
        if (_seen is null) _unsaved = true;
        if (_reportsOffHere) again.CrashReportsChoice = false;   // may not be in the file yet, and can't be set again below
        if (_current.CrashChoiceProblem == CrashChoiceProblem.CantOpen) again.CrashChoiceProblem = CrashChoiceProblem.CantOpen;
        else if (taken is not null && _current.CrashChoiceProblem == CrashChoiceProblem.None)
        {
            if (!_current.SendCrashReports && again is { CrashChoiceProblem: CrashChoiceProblem.None }) again.CrashReportsChoice = false;
        }
        else if (!_current.SendCrashReports && again is { CrashChoiceProblem: CrashChoiceProblem.None, CrashReportsChoice: not false }) again.CrashChoiceProblem = CrashChoiceProblem.DamagedOrMissing;
        foreach (var change in _waiting)
        {
            try { change(again); }
            catch (Exception ex) { StoreDiagnostics.Report("A settings change couldn't be made again.", ex); }   // the others still count
        }
        _current = again;
        return true;
    }
}

/// <summary>
/// Secrets protected with Windows DPAPI for the current user (secrets.dat). Reading throws <see cref="LibraryException"/> while the file
/// can't be read: "couldn't read it" must never look like "there is no such key".
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore : ISecretStore
{
    // Stays as it was before the rename: changing it would make saved keys unreadable.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Flowmate.Secrets.v1");
    private readonly string _file;
    private readonly object _gate = new();

    public DpapiSecretStore(AutomationPortalPaths paths) { _file = paths.SecretsFile; }

    private SettingsLoadProblem _problem;
    private string? _error;
    /// <summary>Why the saved keys can't be read or changed right now (None when they can). "Can't be unlocked" counts as <see cref="SettingsLoadProblem.CantRead"/>, never as empty.</summary>
    public SettingsLoadProblem LoadProblem { get { lock (_gate) { Read(); return _problem; } } }
    /// <summary>The same in one plain sentence for the person; null when there is no problem.</summary>
    public string? LoadError { get { lock (_gate) { Read(); return _error; } } }

    /// <summary>
    /// What this version can read of the file. With a <see cref="LoadProblem"/> the file must not be written: a file that can't be unlocked
    /// may be whole for another Windows account, so it is never replaced, moved or copied over. Messages never hold a key or its value.
    /// </summary>
    private Dictionary<string, JsonElement> Read()
    {
        var name = Path.GetFileName(_file);
        // One screen asks many times: after the first full wait, a file that stays locked is only tried once per question for a while.
        var full = _lockedAt is not { } at || Environment.TickCount64 - at >= 5000;
        var r = StoreFile.ReadBytes(_file, full ? 5 : 1);
        _lockedAt = r.Status != StoreReadStatus.Unreadable ? null : full ? Environment.TickCount64 : _lockedAt;
        if (r.Status == StoreReadStatus.Missing) return Found(new(), SettingsLoadProblem.None, null);
        if (r.Status == StoreReadStatus.Unreadable) return Found(new(), SettingsLoadProblem.CantRead, StoreGuard.MessageFor(SettingsLoadProblem.CantRead, name));
        if (!LooksProtected(r.Bytes!)) return Found(new(), SettingsLoadProblem.Damaged, Strings.Format("StoreGuard_SecretsDamaged", name), canStartAgain: true);
        byte[] plain;
        try { plain = Unprotect(r.Bytes!); }
        catch (CryptographicException ex)
        {
            // Anything else (a work account away from its network, a temporary profile, the service still starting) may work later.
            return IsFinal(ex) ? Found(new(), SettingsLoadProblem.CantRead, Strings.Format("StoreGuard_SecretsLocked", name), canStartAgain: true)
                : Found(new(), SettingsLoadProblem.CantRead, Strings.Get("StoreGuard_SecretsNotNow"));
        }
        var c = StoreGuard.Parse(plain, 1, Entries);
        return c.Problem switch
        {
            SettingsLoadProblem.None => Found(c.Value!, c.Problem, null),
            SettingsLoadProblem.NewerVersion => Found(c.Root.ValueKind == JsonValueKind.Object ? Entries(c.Root) : new(), c.Problem, StoreGuard.MessageFor(c.Problem, name)),
            _ => Found(new(), c.Problem, Strings.Format("StoreGuard_SecretsDamaged", name), canStartAgain: true),
        };
    }

    private long? _lockedAt;

    /// <summary>Windows' unlocking, replaceable in tests.</summary>
    internal Func<byte[], byte[]> Unprotect { get; set; } = b => ProtectedData.Unprotect(b, Entropy, DataProtectionScope.CurrentUser);

    /// <summary>The codes that mean a wrong key or bad data: NTE_BAD_KEY_STATE, NTE_BAD_DATA and ERROR_INVALID_DATA.</summary>
    private static bool IsFinal(CryptographicException ex) => unchecked((uint)ex.HResult) is 0x8009000B or 0x80090005 or 0x8007000D;

    private static Dictionary<string, JsonElement> Entries(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Not a list of saved keys.");
        var d = new Dictionary<string, JsonElement>();
        foreach (var p in root.EnumerateObject()) d[p.Name] = p.Value.Clone();
        return d;
    }

    /// <summary>What Windows protected starts with (a version number and the DPAPI provider's id). An empty or overwritten file doesn't, and that isn't the account's fault.</summary>
    private static readonly byte[] ProtectedStart = { 1, 0, 0, 0, 0xD0, 0x8C, 0x9D, 0xDF, 0x01, 0x15, 0xD1, 0x11, 0x8C, 0x7A, 0x00, 0xC0, 0x4F, 0xC2, 0x97, 0xEB };
    private static bool LooksProtected(byte[] bytes) => bytes.AsSpan().StartsWith(ProtectedStart);

    /// <summary>True when the saved keys can't come back by waiting or updating (another Windows account's file, or a damaged one), so <see cref="StartAgain"/> is the way on.</summary>
    public bool CanStartAgain { get { lock (_gate) { Read(); return _canStartAgain; } } }
    private bool _canStartAgain;

    /// <summary>
    /// Puts the file that can't be opened (and its .bak) aside under a name not used yet, so new keys can be saved. Nothing is deleted or
    /// overwritten. Only for a person who was told what is lost and agreed. Returns the new name of the file.
    /// </summary>
    public string StartAgain()
    {
        lock (_gate)
        {
            Read();
            if (!_canStartAgain) throw new LibraryException(_error ?? Strings.Get("StoreGuard_SecretsFine"));
            // The .bak first: left in place, it would be written over by the second new key.
            string? bak = null;
            try
            {
                if (File.Exists(_file + ".bak")) bak = PutAside(_file + ".bak");
                var aside = PutAside(_file);
                Read();
                return Path.GetFileName(aside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (bak is not null && File.Exists(_file)) { try { File.Move(bak, _file + ".bak", overwrite: false); } catch (Exception back) when (back is IOException or UnauthorizedAccessException) { } }
                throw new LibraryException(StoreGuard.MessageFor(SettingsLoadProblem.CantRead, Path.GetFileName(_file)), ex);
            }
        }
    }

    /// <summary>True when the keys can't be used but the copy from before the last change (secrets.dat.bak) still opens and holds some.</summary>
    public bool HasLastGoodKeys { get { lock (_gate) { Read(); return _canStartAgain && LastGood() is not null; } } }

    /// <summary>The bytes of the .bak when this account can open it, this version can read all of it, and there are keys in it.</summary>
    private byte[]? LastGood()
    {
        var r = StoreFile.ReadBytes(_file + ".bak", 1);
        if (r.Status != StoreReadStatus.Ok || !LooksProtected(r.Bytes!)) return null;
        try { return StoreGuard.Parse(Unprotect(r.Bytes!), 1, Entries) is { Problem: SettingsLoadProblem.None, Value.Count: > 0 } ? r.Bytes : null; }
        catch (CryptographicException) { return null; }
    }

    /// <summary>
    /// Puts the copy from before the last change in place of the file that can't be used, which is put aside under a name not used yet.
    /// The copy itself stays. Nothing is deleted or overwritten. Returns the new name of the file that was put aside.
    /// </summary>
    public string UseLastGoodKeys()
    {
        lock (_gate)
        {
            Read();
            if (!_canStartAgain || LastGood() is not { } good) throw new LibraryException(_error ?? Strings.Get("StoreGuard_SecretsFine"));
            var temp = _file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            var created = false;
            string? aside = null;
            try
            {
                // Written and checked first: without the file, "no keys" would be true for a moment.
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    fs.Write(good);
                    fs.Flush(flushToDisk: true);
                }
                if (!File.ReadAllBytes(temp).AsSpan().SequenceEqual(good)) throw new IOException("The copy didn't match.");
                aside = PutAside(_file);
                File.Move(temp, _file, overwrite: false);
                created = false;
                Read();
                return Path.GetFileName(aside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (aside is not null && !File.Exists(_file)) { try { File.Move(aside, _file, overwrite: false); } catch (Exception back) when (back is IOException or UnauthorizedAccessException) { } }
                // Only the temp file this call made (CreateNew) is removed.
                if (created) { try { File.Delete(temp); } catch (Exception gone) when (gone is IOException or UnauthorizedAccessException) { } }
                throw new LibraryException(StoreGuard.MessageFor(SettingsLoadProblem.CantRead, Path.GetFileName(_file)), ex);
            }
        }
    }

    private static string PutAside(string file)
    {
        var stem = file + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (var n = 1; ; n++)
        {
            var target = n == 1 ? stem : $"{stem} ({n})";
            try { File.Move(file, target, overwrite: false); return target; }
            catch (IOException) when (n < 1000 && (File.Exists(target) || Directory.Exists(target))) { /* the name is taken: try the next one */ }
        }
    }

    private Dictionary<string, JsonElement> Found(Dictionary<string, JsonElement> data, SettingsLoadProblem problem, string? message, bool canStartAgain = false)
    {
        _canStartAgain = canStartAgain;
        // Keys are read often: say it once, not on every read.
        if (message is not null && message != _error) StoreDiagnostics.Report(message);
        _problem = problem;
        _error = message;
        return data;
    }

    private Dictionary<string, JsonElement> ReadForWrite()
    {
        var d = Read();
        return _error is { } why ? throw new LibraryException(why) : d;
    }

    private void Write(Dictionary<string, JsonElement> data)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(data);
        StoreFile.WriteBytes(_file, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
    }

    public string? Get(string name)
    {
        lock (_gate)
        {
            var d = Read();
            if (d.TryGetValue(name, out var v)) return v.ValueKind == JsonValueKind.String ? v.GetString() : throw new LibraryException(_error ?? StoreGuard.MessageFor(SettingsLoadProblem.NewerVersion, Path.GetFileName(_file)));
            // A newer version's file was read whole, so what isn't in it isn't there.
            return _problem is SettingsLoadProblem.None or SettingsLoadProblem.NewerVersion ? null : throw new LibraryException(_error!);
        }
    }

    public void Set(string name, string value) { lock (_gate) { var d = ReadForWrite(); d[name] = JsonSerializer.SerializeToElement(value); Write(d); } }

    public void Remove(string name) { lock (_gate) { var d = ReadForWrite(); if (d.Remove(name)) Write(d); } }
}

/// <summary>
/// Saved values (saved-values.json). Every read looks at the file, because another copy of the app may have changed it, and throws
/// <see cref="LibraryException"/> while it can't be read: a counter that sees "nothing saved" would start again from zero.
/// </summary>
public sealed class JsonKeyValueStore : IKeyValueStore
{
    /// <summary>A value, and how it was stored when it hasn't been set since (so fields this version doesn't know are written back).</summary>
    private readonly record struct Entry(ContentValue Value, JsonElement? Stored);

    private readonly string _file;
    private readonly object _gate = new();
    private Dictionary<string, Entry> _data = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Entries this version can't read; written back as they were.</summary>
    private List<KeyValuePair<string, JsonElement>> _other = new();
    /// <summary>Why the file must not be written; null when it may be.</summary>
    private string? _blocked;
    private StoreContent<List<KeyValuePair<string, JsonElement>>> _read = new();
    private bool _saidUnreadable;
    private bool _hadFile;

    public JsonKeyValueStore(AutomationPortalPaths paths)
    {
        _file = paths.SavedValuesFile;
        LoadFromDisk();
    }

    private void LoadFromDisk()
    {
        var name = Path.GetFileName(_file);
        var c = _read = StoreGuard.Read(_file, 1, Entries);
        var entries = c.Problem == SettingsLoadProblem.NewerVersion && c.Root.ValueKind == JsonValueKind.Object ? Entries(c.Root) : c.Value;
        // A file that was there before and isn't now keeps what is in memory: it is being replaced, or its folder is away for a moment.
        if (entries is not null || (c.Missing && !_hadFile))
        {
            _hadFile = entries is not null;
            _data = new(StringComparer.OrdinalIgnoreCase);
            _other = new();
            var unreadable = false;
            foreach (var e in entries ?? new())
            {
                ContentValue? value = null;
                if (e.Value.ValueKind == JsonValueKind.Array)
                {
                    try { value = e.Value.Deserialize<ContentValue>(AutomationPortalJson.Options); }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException) { unreadable = true; }
                }
                if (value is null || !_data.TryAdd(e.Key, new(value, e.Value))) _other.Add(e);
            }
            if (unreadable && !_saidUnreadable && c.Problem == SettingsLoadProblem.None) { _saidUnreadable = true; StoreDiagnostics.Report(Strings.Format("StoreGuard_ValueUnreadable", name)); }
        }
        // Otherwise (locked or damaged) what is in memory stays.
        KeptCopies? kept = c.Problem == SettingsLoadProblem.Damaged ? StoreGuard.KeepDamagedCopy(_file, c) : null;
        var message = c.Problem == SettingsLoadProblem.None ? null : StoreGuard.MessageFor(c.Problem, name, kept);
        if (message is not null && message != _blocked) StoreDiagnostics.Report(message);
        _blocked = kept is null ? message : null;
    }

    private static List<KeyValuePair<string, JsonElement>> Entries(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
            ? root.EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value.Clone())).ToList()
            : throw new JsonException("Not a list of saved values.");

    public ContentValue? Get(string key)
    {
        lock (_gate)
        {
            ReadNow();
            if (_data.TryGetValue(key, out var v)) return v.Value;
            return _other.Any(o => o.Value.ValueKind == JsonValueKind.Array && string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))
                ? throw new LibraryException(Strings.Format("StoreGuard_ValueUnreadable", Path.GetFileName(_file))) : null;
        }
    }

    public IReadOnlyList<string> Keys { get { lock (_gate) { ReadNow(); return _data.Keys.ToList(); } } }

    /// <summary>A newer version's file can still be read, just not changed.</summary>
    private void ReadNow()
    {
        LoadFromDisk();
        if (_blocked is { } why && _read.Problem != SettingsLoadProblem.NewerVersion) throw new LibraryException(why);
    }

    public void Set(string key, ContentValue value)
    {
        lock (_gate)
        {
            ReadForWrite();
            // Takes the place of one this version couldn't read: keep that first, and the .bak, which may still hold it whole.
            if (_other.Any(o => o.Key == key) && StoreGuard.KeepDamagedCopy(_file, _read) is null)
                throw new LibraryException(StoreGuard.MessageFor(SettingsLoadProblem.Damaged, Path.GetFileName(_file)));
            Save(d => d[key] = new(value, null));
        }
    }

    public bool Remove(string key)
    {
        lock (_gate)
        {
            ReadForWrite();
            if (!_data.ContainsKey(key)) return false;
            Save(d => d.Remove(key));
            return true;
        }
    }

    /// <summary>Another copy of the app (the command line, say) may have saved values since: always change what is in the file now.</summary>
    private void ReadForWrite()
    {
        LoadFromDisk();
        if (_blocked is { } why) throw new LibraryException(why);
    }

    /// <summary>Writes the changed values first and keeps them in memory only once that worked.</summary>
    private void Save(Action<Dictionary<string, Entry>> change)
    {
        var next = new Dictionary<string, Entry>(_data, _data.Comparer);
        change(next);
        var file = new Dictionary<string, object>();
        foreach (var (k, e) in next) file[k] = e.Stored is { } stored ? stored : e.Value;
        foreach (var (k, e) in _other) file.TryAdd(k, e);
        StoreFile.WriteText(_file, AutomationPortalJson.Serialize(file, indented: true), backup: _read.Problem == SettingsLoadProblem.None && _other.Count == 0);   // while a value can't be read, the .bak may be the only place that has it whole
        _data = next;
    }
}

/// <summary>Run history as monthly JSONL files; keeps the newest <see cref="MaxRecords"/> runs.</summary>
public sealed class JsonlRunHistory : IRunHistory
{
    public const int MaxRecords = 1000;
    private readonly AutomationPortalPaths _paths;
    private readonly object _gate = new();
    private int _count = -1;
    /// <summary>Writes a history file's text; a test seam for simulating a failed write.</summary>
    internal Action<string, byte[]> WriteBytes = File.WriteAllBytes;
    /// <summary>Runs just before a trimmed file takes the old one's place; a test seam for another copy of the app that adds a run then.</summary>
    internal Action? BeforeSwap;

    public JsonlRunHistory(AutomationPortalPaths paths) { _paths = paths; }

    private IEnumerable<string> Files() =>
        Directory.Exists(_paths.HistoryFolder) ? Directory.EnumerateFiles(_paths.HistoryFolder, "runs-*.jsonl").OrderBy(f => f, StringComparer.Ordinal) : Enumerable.Empty<string>();

    private static IEnumerable<RunRecord> ReadFile(string file, Action? damaged = null)
    {
        // Shared, so reading never keeps another copy of the app from adding a run.
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            RunRecord? r = null;
            try { r = AutomationPortalJson.Deserialize<RunRecord>(line); } catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            // Without a start time it is no run this version understands (the trim leaves such lines alone too).
            if (r is not null && r.Started != default) yield return r;
            else damaged?.Invoke();
        }
    }

    public void Add(RunRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_paths.HistoryFolder);
            using var turn = Turn.Take(_paths.HistoryFolder);
            Append(_paths.HistoryFile(record.Started), AutomationPortalJson.Serialize(record));
            // Counted after the run is saved, so an old file that can't be read never keeps new runs out.
            _count = _count < 0 ? Files().Sum(f => File.ReadLines(f).Count(l => l.Length > 0)) : _count + 1;
            if (_count <= MaxRecords + 100 || !turn.Mine) return;
            _count = MaxRecords;   // when the trim fails, the next try is a hundred runs away
            Trim();
        }
    }

    private static void Append(string file, string line)
    {
        using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // An earlier write may have stopped halfway: its half line stays on its own instead of spoiling this one.
        var cutOff = false;
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            cutOff = stream.ReadByte() != '\n';
        }
        stream.Seek(0, SeekOrigin.End);
        stream.Write(System.Text.Encoding.UTF8.GetBytes((cutOff ? "\n" : "") + line + "\n"));
    }

    /// <summary>One copy of the app at a time changes the history (the app and the command line can run together, also in different sessions).</summary>
    internal sealed class Turn : IDisposable
    {
        private readonly Mutex? _mutex;
        /// <summary>False when it stayed taken or can't be had: then a run may still be added, but nothing is taken out.</summary>
        public bool Mine { get; }

        private Turn(Mutex? mutex, bool mine) { _mutex = mutex; Mine = mine; }

        public static Turn Take(string folder)
        {
            var name = @"Global\AutomationPortal-history-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToUpperInvariant())))[..16];
            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(false, name);
                return new Turn(mutex, mutex.WaitOne(TimeSpan.FromSeconds(3)));
            }
            catch (AbandonedMutexException) { return new Turn(mutex, true); }   // the other copy ended while it had it
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { return new Turn(null, false); }
        }

        public void Dispose()
        {
            if (Mine) _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
    }

    /// <summary>
    /// Takes the oldest runs out, keeping the newest <see cref="MaxRecords"/>. Only whole lines of runs this version understands are ever
    /// taken out; every other line stays in its file exactly as it is.
    /// </summary>
    internal void Trim()
    {
        // Everything is read before anything is changed, so a file that can't be opened stops the trim.
        var files = Files().Select(f => (Path: f, Bytes: File.ReadAllBytes(f))).Select(f => (f.Path, f.Bytes.Length, Lines: Lines(f.Bytes))).ToList();
        var runs = files.SelectMany(f => f.Lines).Where(l => l.Started is not null).OrderBy(l => l.Started).ToList();
        var old = runs.Take(Math.Max(0, runs.Count - MaxRecords)).ToHashSet();
        foreach (var (path, length, lines) in files.Where(f => f.Lines.Any(old.Contains)))
        {
            var keep = lines.Where(l => !old.Contains(l)).ToList();
            // Another copy of the app (the command line, say) may have added a run since: that file waits for the next trim.
            bool Changed() { BeforeSwap?.Invoke(); return new FileInfo(path).Length != length; }
            if (keep.Count == 0)
            {
                if (!Changed()) File.Delete(path);
                continue;
            }
            var text = new MemoryStream(length + 1);
            foreach (var line in keep) { text.Write(line.Bytes); text.WriteByte((byte)'\n'); }
            var bytes = text.ToArray();
            try
            {
                // Replaced in one step from a verified temp file, so the old version is never gone before the new one is complete.
                PathSafety.WriteViaTemp(path, temp =>
                {
                    WriteBytes(temp, bytes);
                    if (!File.ReadAllBytes(temp).AsSpan().SequenceEqual(bytes))
                        throw new IOException("The trimmed run history didn't verify, so the existing history was left as it was.");
                    if (Changed()) throw new HistoryChangedException();
                });
            }
            catch (HistoryChangedException) { }
        }
        _count = Math.Min(runs.Count, MaxRecords);
    }

    private sealed class HistoryChangedException : Exception { }

    /// <summary>One line of a history file as it is on disk; <see cref="Started"/> is null when it isn't a run this version understands.</summary>
    private sealed class HistoryLine(byte[] bytes, DateTimeOffset? started)
    {
        public byte[] Bytes => bytes;
        public DateTimeOffset? Started => started;
    }

    private static List<HistoryLine> Lines(byte[] file)
    {
        var lines = new List<HistoryLine>();
        for (var at = 0; at < file.Length;)
        {
            var end = Array.IndexOf(file, (byte)'\n', at);
            if (end < 0) end = file.Length;
            var bytes = file[at..end];
            at = end + 1;
            DateTimeOffset? started = null;
            try { started = AutomationPortalJson.Deserialize<RunRecord>(System.Text.Encoding.UTF8.GetString(bytes))?.Started; } catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            lines.Add(new HistoryLine(bytes, started == default(DateTimeOffset) ? null : started));
        }
        return lines;
    }

    public IReadOnlyList<RunRecord> Query(RunHistoryFilter? filter = null)
    {
        lock (_gate) return Select(Files().Reverse().SelectMany(f => ReadFile(f).Reverse()), filter ?? new RunHistoryFilter());
    }

    /// <summary>What can be read is there also when another file can't be opened.</summary>
    public RunHistoryRead Read(RunHistoryFilter? filter = null)
    {
        lock (_gate)
        {
            var all = new List<RunRecord>();
            var damaged = 0;
            string? problem = null;
            try
            {
                foreach (var file in Files().Reverse())
                {
                    var before = damaged;
                    try { all.AddRange(ReadFile(file, () => damaged++).Reverse()); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { damaged = before; problem ??= ex.Message; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem ??= ex.Message; }
            return new RunHistoryRead(Select(all, filter ?? new RunHistoryFilter()), damaged, problem);
        }
    }

    /// <summary>The runs of <paramref name="all"/> that fit, newest first: for a page that already has them.</summary>
    public static List<RunRecord> Select(IEnumerable<RunRecord> all, RunHistoryFilter filter)
    {
        var result = new List<RunRecord>();
        foreach (var r in all)
        {
            if (filter.ShortcutId is { } id && r.ShortcutId != id) continue;
            if (filter.Status is { } st && r.Status != st) continue;
            if (filter.Since is { } since && r.Started < since) continue;
            if (!string.IsNullOrWhiteSpace(filter.Text) && !r.ShortcutName.Contains(filter.Text, StringComparison.CurrentCultureIgnoreCase)) continue;
            result.Add(r);
        }
        return result.OrderByDescending(r => r.Started).Take(Math.Min(filter.Limit, MaxRecords)).ToList();
    }

    public void Clear()
    {
        lock (_gate)
        {
            using var turn = Turn.Take(_paths.HistoryFolder);
            if (!turn.Mine) throw new IOException(Strings.Get("RunHistory_ClearBusy"));
            foreach (var f in Files()) File.Delete(f);
            _count = 0;
        }
    }
}

/// <summary>Reminders persisted to reminders.json, with a timer that raises <see cref="Due"/>. Call <see cref="Start"/> once the host is ready to show them.</summary>
public sealed class ReminderStore : IReminderService, IDisposable
{
    private readonly string _file;
    private readonly object _gate = new();
    private List<Reminder> _items = new();
    /// <summary>Hash of the file as last read or written here ("" = there was none).</summary>
    private string _known = "";
    /// <summary>Reminders already shown that are still in the file because it couldn't be written then: never shown again, and removed by the next save.</summary>
    private readonly HashSet<(Guid Id, DateTimeOffset When)> _shown = new();
    private SettingsLoadProblem _problem;
    /// <summary>Why the file must not be written; null when it may be.</summary>
    private string? _blocked;
    private Timer? _timer;
    private bool _started;
    private int _retries;

    public ReminderStore(AutomationPortalPaths paths)
    {
        _file = paths.RemindersFile;
        Refresh();
    }

    /// <summary>How long to wait before looking again at a file that couldn't be read (doubled each time, up to a minute).</summary>
    internal TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Takes in the file when it isn't the one last read or written here. When it can't be read, what is in memory stays.</summary>
    private void Refresh()
    {
        var (c, items) = StoreGuard.ReadList<Reminder>(_file, Reminder.CurrentSchemaVersion);
        var unchanged = _blocked is null && c.Problem == SettingsLoadProblem.None && c.Hash == _known;
        var name = Path.GetFileName(_file);
        _problem = c.Problem;
        KeptCopies? kept = c.Problem == SettingsLoadProblem.Damaged ? StoreGuard.KeepDamagedCopy(_file, c) : null;
        var message = c.Problem == SettingsLoadProblem.None ? null : StoreGuard.MessageFor(c.Problem, name, kept);
        var newProblem = message is not null && message != _blocked;
        if (newProblem) StoreDiagnostics.Report(message!);
        _blocked = kept is null ? message : null;
        if (c.Problem != SettingsLoadProblem.CantRead) _retries = 0;
        if (unchanged || c.Problem is SettingsLoadProblem.CantRead or SettingsLoadProblem.Damaged) return;
        if (c.Missing) return;   // never there: still empty. There before: being replaced, so what is in memory stays.
        _known = c.Hash;
        items.RemoveAll(r => _shown.Contains((r.Id, r.When)));
        if (c.Problem == SettingsLoadProblem.NewerVersion)
        {
            // This file can't be updated, so one that is already overdue would come back at every start. It waits for the newer version.
            var now = DateTimeOffset.Now;
            var waiting = items.RemoveAll(r => r.When <= now);
            if (waiting > 0 && newProblem) StoreDiagnostics.Report(Strings.Format("StoreGuard_RemindersWaiting", waiting));
            foreach (var r in items) r.SchemaVersion = Math.Max(r.SchemaVersion, Reminder.CurrentSchemaVersion + 1);
        }
        _items = items;
    }

    /// <summary>Makes a change to what is in the file now and saves it. Nothing changes in memory unless that worked.</summary>
    private void Save(Action<List<Reminder>> change)
    {
        Refresh();
        if (_blocked is { } why) throw new LibraryException(why);
        var next = _items.Where(r => !_shown.Contains((r.Id, r.When))).ToList();
        change(next);
        StoreGuard.CheckItems(_file, Reminder.CurrentSchemaVersion, next.Select(r => r.SchemaVersion));
        var healthy = StoreGuard.CheckBeforeWrite(_file, Reminder.CurrentSchemaVersion, expected: _known);
        var text = AutomationPortalJson.Serialize(next, indented: true);
        StoreFile.WriteText(_file, text, backup: healthy);
        _known = StoreGuard.HashOf(AutomationPortalJson.Utf8NoBom.GetBytes(text));
        _items = next;
        _shown.Clear();
    }

    /// <summary>Throws when something else changed this reminder since it was read here (the new one is in the list then).</summary>
    private void CheckNotChangedElsewhere(Guid id)
    {
        string? Now() => _items.Find(r => r.Id == id) is { } r ? AutomationPortalJson.Serialize(r) : null;
        var before = Now();
        Refresh();
        if (_blocked is null && Now() != before) { Arm(); throw new LibraryException(Strings.Format("StoreGuard_ChangedElsewhere", Path.GetFileName(_file))); }
    }

    public event EventHandler<Reminder>? Due;

    public Reminder Schedule(Reminder reminder)
    {
        if (reminder.Id == Guid.Empty) reminder.Id = Guid.NewGuid();
        lock (_gate)
        {
            CheckNotChangedElsewhere(reminder.Id);
            Save(items =>
            {
                items.RemoveAll(r => r.Id == reminder.Id);
                items.Add(reminder);
            });
            Arm();
        }
        return reminder;
    }

    public bool Cancel(Guid id)
    {
        lock (_gate)
        {
            CheckNotChangedElsewhere(id);
            if (!_items.Any(r => r.Id == id)) return _blocked is { } why && _problem == SettingsLoadProblem.CantRead ? throw new LibraryException(why) : false;
            Save(items => items.RemoveAll(r => r.Id == id));
            Arm();
            return true;
        }
    }

    public IReadOnlyList<Reminder> List() { lock (_gate) return _items.OrderBy(r => r.When).ToList(); }

    /// <summary>Starts the timer. Reminders that came due while Automation Portal was closed fire immediately.</summary>
    public void Start() { lock (_gate) { _started = true; Arm(); } }

    private void Arm()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_started) return;
        TimeSpan? wait = null;
        if (_items.Count > 0) wait = _items.Min(r => r.When) - DateTimeOffset.Now;
        if (_problem == SettingsLoadProblem.CantRead)
        {
            // There may be reminders in it: look again soon, whatever else is planned.
            var retry = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(1).Ticks, RetryAfter.Ticks << Math.Min(_retries, 4)));
            if (wait is null || retry < wait) wait = retry;
        }
        if (wait is not { } w) return;
        if (w < TimeSpan.Zero) w = TimeSpan.Zero;
        if (w > TimeSpan.FromHours(1)) w = TimeSpan.FromHours(1);
        _timer = new Timer(_ => Tick(), null, w, Timeout.InfiniteTimeSpan);
    }

    // Timer callback: nothing may escape (it would take the whole app down) and the timer must always be re-armed.
    private void Tick()
    {
        List<Reminder> due = new();
        try
        {
            lock (_gate)
            {
                if (_timer is null) return;   // stopped meanwhile
                try
                {
                    if (_problem == SettingsLoadProblem.CantRead) { _retries++; Refresh(); }
                    var now = DateTimeOffset.Now;
                    due = _items.Where(r => r.When <= now).OrderBy(r => r.When).ToList();
                    if (due.Count > 0)
                    {
                        foreach (var r in due) _shown.Add((r.Id, r.When));
                        _items = _items.Except(due).ToList();
                        try { if (_problem != SettingsLoadProblem.NewerVersion) Save(_ => { }); }
                        catch (Exception ex) { StoreDiagnostics.Report("Couldn't save reminders after one came due.", ex); }
                    }
                }
                finally { try { Arm(); } catch (Exception ex) { StoreDiagnostics.Report("Couldn't schedule the next reminder.", ex); } }
            }
        }
        catch (Exception ex) { StoreDiagnostics.Report("Reminder timer failed.", ex); }
        foreach (var r in due)
        {
            try { Due?.Invoke(this, r); } catch (Exception ex) { StoreDiagnostics.Report("A reminder listener failed.", ex); }
        }
    }
    public void Dispose() { lock (_gate) { _timer?.Dispose(); _timer = null; } }
}
