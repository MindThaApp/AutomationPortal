using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutomationPortal.Core;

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
    private enum Found { Usable, Locked, Damaged }
    /// <summary>settings.json holds settings that were read, or written and read back. Only then may it take the place of the backup.</summary>
    private bool _mainIsGood = true;
    private string BackupFile => _paths.SettingsFile + ".bak";
    /// <summary>What settings.json held when it was last read or written here; null when there was none.</summary>
    private byte[]? _seen;
    /// <summary>settings.json was written here since it was last loaded, so what it held before has been dealt with.</summary>
    private bool _written;
    /// <summary>The changes made while settings.json couldn't be written, oldest first. They are made again on what the file holds once it can be used.</summary>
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

    private AppSettings Load(Reading how)
    {
        var settings = LoadFile(how);
        if (_found != Found.Locked) _waitedAt = null;
        return settings;
    }

    private AppSettings LoadFile(Reading how)
    {
        var r = Read(_paths.SettingsFile, how);
        LoadError = null;
        _seen = r.Bytes;
        _written = false;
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
        _openError = r.Error;
        LoadError = $"{what} can't be read right now ({r.Error}). Automation Portal is using default settings and won't overwrite your file.";
        return ChoiceUnknown(CrashChoiceProblem.CantOpen);
    }

    /// <summary>
    /// settings.json is gone or damaged, but its .bak still has the settings before the last change: go on from those. That change may have
    /// been the choice for crash reports, so they are off until the user chooses again. Null when the .bak is damaged too.
    /// </summary>
    private static AppSettings? FromBackup(StoreRead bak)
    {
        if (Parse(bak.Text!) is not { } last) return null;
        Migrate(last);
        last.CrashReportsChoice = false;
        last.CrashChoiceLost = true;
        last.CrashChoiceProblem = CrashChoiceProblem.DamagedOrMissing;
        last.FileNotice = SettingsFileNotice.FromBackup;
        return last;
    }

    /// <summary>settings.json is damaged and there is no copy of it yet, so it must not be written.</summary>
    private static bool HasNoCopy(AppSettings s) => s.FileNotice is SettingsFileNotice.NotSaved or SettingsFileNotice.NotSavedFromBackup;

    /// <summary>Null when the text holds no settings.</summary>
    private static AppSettings? Parse(string text)
    {
        try { return AutomationPortalJson.Deserialize<AppSettings>(text); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Whether a save may put the present settings.json in the place of settings.json.bak. Never over one from a newer version, and over a
    /// damaged one only once that has been copied. Tries the file once, without waiting: when in doubt the backup stays.
    /// </summary>
    private bool BackupMayBeReplaced()
    {
        var bak = StoreFile.ReadText(BackupFile, 1);
        if (bak.Status != StoreReadStatus.Ok) return bak.Status == StoreReadStatus.Missing;
        if (IsNewer(bak.Text!)) return false;
        return IsGood(bak) || _keepCopy(_paths.SettingsFile, bak.Bytes!);
    }

    private static bool IsGood(StoreRead r) => Parse(r.Text!) is not null && System.Text.Unicode.Utf8.IsValid(r.Bytes);

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>Saved by a version with newer settings, even if this one can't make sense of the rest.</summary>
    private static bool IsNewer(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("settingsVersion", out var v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var version) && version > AppSettings.CurrentVersion;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    private void Save(AppSettings settings)
    {
        var text = AutomationPortalJson.Serialize(settings, indented: true);
        var onDisk = StoreFile.ReadText(_paths.SettingsFile, 1);
        if (onDisk.Status == StoreReadStatus.Unreadable) throw new IOException(onDisk.Error);
        var backup = false;
        if (onDisk.Status == StoreReadStatus.Missing) _mainIsGood = false;
        else if (Same(onDisk.Bytes, _seen))
        {
            backup = _mainIsGood && BackupMayBeReplaced();
            if (!_written && IsNewer(onDisk.Text!))
            {
                KeepNewer(onDisk, backup);
                backup = false;
            }
        }
        else KeepForeign(onDisk);
        _write(_paths.SettingsFile, text, backup);
        _seen = new UTF8Encoding(false).GetBytes(text);
        _written = true;
        // After a damaged, missing or foreign file the backup waits for the save after this one, and only if this one can be read back.
        if (!_mainIsGood) _mainIsGood = StoreFile.ReadText(_paths.SettingsFile, 1).Text == text;
    }

    /// <summary>
    /// settings.json comes from a newer version, so it may hold more than this one can take along. It becomes the backup, where it is never
    /// replaced. When that isn't possible, because the backup is from a newer version too or can't be written, it is copied under its own
    /// name. Without either nothing may be written, so this throws.
    /// </summary>
    private void KeepNewer(StoreRead onDisk, bool asBackup)
    {
        if (asBackup)
        {
            StoreFile.Backup(_paths.SettingsFile);
            if (Same(StoreFile.ReadText(BackupFile, 1).Bytes, onDisk.Bytes)) return;
        }
        if (!_keepCopy(_paths.SettingsFile, onDisk.Bytes!)) throw new IOException(Strings.Get("SettingsStore_NewerNotCopied"));
    }

    /// <summary>
    /// settings.json is not what was last read or written here: someone else put it there. It is copied under its own name, a good one too:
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
        _mainIsGood = false;
        var kept = _keepCopy(_paths.SettingsFile, r.Bytes!);
        settings.FileNotice = kept ? SettingsFileNotice.None : SettingsFileNotice.NotSaved;
        return StoreFile.CopyText(kept);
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
                    if (!System.Text.Unicode.Utf8.IsValid(r.Bytes))
                    {
                        // Damaged, although the rest can be used as read. Bytes that aren't text may have been the name of the choice for crash
                        // reports, so "never chose" can't be trusted; a choice that is there counts.
                        var copy = KeepDamaged(r, loaded);
                        if (!HasNoCopy(loaded)) loaded.FileNotice = SettingsFileNotice.DamagedInPart;
                        if (loaded.CrashReportsChoice is null) loaded.CrashChoiceLost = true;
                        LoadError = "settings.json is damaged (it holds bytes that aren't UTF-8 text). The settings that could be read are used. "
                            + (loaded.CrashChoiceLost ? "Crash reports are off until the user chooses again. " : "The choice for crash reports could be read and still counts. ") + copy;
                    }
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
        };

    /// <summary>Whether a kept damaged copy says that a missing settings.json is no first start (a backup was looked at before).</summary>
    private bool HadEarlierFile()
    {
        var name = Path.GetFileName(_paths.SettingsFile);
        try
        {
            return Directory.EnumerateFiles(_paths.RoamingRoot, name + ".*").Select(Path.GetFileName).Any(f =>
                f!.StartsWith(name + ".corrupt-", StringComparison.OrdinalIgnoreCase));
        }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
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
                if (_unreadable && ReadAgain(Reading.Once))
                {
                    tell = _current;   // what the file holds, with the changes that waited
                    CrashReportsDecided?.Invoke(_current.SendCrashReports);
                }
                if (_unreadable) throw new IOException(_found == Found.Locked ? _openError : "settings.json is damaged and couldn't be copied.");
                var next = _current.Copy();
                change(next);
                if (next.CrashReportsChoice != _current.CrashReportsChoice) throw new ArgumentException("The choice for crash reports has to go through Update.", nameof(change));
                othersWait = _unsaved;
                Save(next);
                othersWait = false;
                _unsaved = false;   // the others were in it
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
                var readAgain = _unreadable && ReadAgain(change is null ? Reading.Once : Reading.WithChange);
                if (readAgain) tell = _current;   // even when the save fails: everything on screen has to follow
                try
                {
                    if (change is not null)
                    {
                        change(_current);
                        _unsaved = true;
                        if (_unreadable) _waiting.Add(change);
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
                }
            }
        }
        finally
        {
            if (failed && change is not null) SaveFailed?.Invoke();
            if (tell is not null) Tell(tell, failed);
        }
    }

    /// <summary>
    /// Loads settings.json again and makes the waiting changes on what it holds. False when it is still locked: then everything stays as it is,
    /// and the same when a try without a new change finds it still damaged and not copied, so that such tries can go on without a word.
    /// The choice couldn't be read before, so reading it now doesn't turn crash reports on: only the user's own choice, which is then among
    /// those changes, does that in this run. A stored "off" is a plain off. A stored "on" stays in the file and counts from the next start.
    /// After a start with a locked file they stay off until the next start. Reports that are on already, because the choice in a damaged file
    /// could be read, stay on.
    /// </summary>
    private bool ReadAgain(Reading how)
    {
        var again = Load(how);
        if (_found == Found.Locked) return false;
        if (how == Reading.Once && HasNoCopy(again) && again.FileNotice == _current.FileNotice) return false;
        if (_current.CrashChoiceProblem == CrashChoiceProblem.CantOpen) again.CrashChoiceProblem = CrashChoiceProblem.CantOpen;
        else if (!_current.SendCrashReports && again is { CrashChoiceProblem: CrashChoiceProblem.None, CrashReportsChoice: not false }) again.CrashChoiceProblem = CrashChoiceProblem.DamagedOrMissing;
        foreach (var change in _waiting)
        {
            try { change(again); }
            catch (Exception ex) { StoreDiagnostics.Report("A settings change couldn't be made again.", ex); }   // the others still count
        }
        _current = again;
        if (!_unreadable) _waiting.Clear();
        return true;
    }
}

/// <summary>Secrets protected with Windows DPAPI for the current user (secrets.dat).</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore : ISecretStore
{
    // Stays as it was before the rename: changing it would make saved keys unreadable.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Flowmate.Secrets.v1");
    private readonly string _file;
    private readonly object _gate = new();

    public DpapiSecretStore(AutomationPortalPaths paths) { _file = paths.SecretsFile; }

    /// <summary>Null = the file exists but couldn't be read (never write over it).</summary>
    private Dictionary<string, string>? Read()
    {
        var r = StoreFile.ReadBytes(_file);
        if (r.Status == StoreReadStatus.Missing) return new();
        if (r.Status == StoreReadStatus.Unreadable) { StoreDiagnostics.Report($"secrets.dat can't be read right now ({r.Error})."); return null; }
        try
        {
            var plain = ProtectedData.Unprotect(r.Bytes!, Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            var kept = StoreFile.Quarantine(_file, out var backup);
            StoreDiagnostics.Report("secrets.dat couldn't be decrypted (a different Windows account?). " + StoreFile.CopyText(kept, backup), ex);
            return kept ? new() : null;
        }
    }

    private Dictionary<string, string> ReadForWrite() =>
        Read() ?? throw new LibraryException("Automation Portal couldn't read your saved keys just now, so nothing was changed (that could erase them). Try again in a moment.");

    private void Write(Dictionary<string, string> data)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(data);
        StoreFile.WriteBytes(_file, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
    }
    public string? Get(string name) { lock (_gate) return Read() is { } d && d.TryGetValue(name, out var v) ? v : null; }

    public void Set(string name, string value) { lock (_gate) { var d = ReadForWrite(); d[name] = value; Write(d); } }

    public void Remove(string name) { lock (_gate) { var d = ReadForWrite(); if (d.Remove(name)) Write(d); } }
}

public sealed class JsonKeyValueStore : IKeyValueStore
{
    private readonly string _file;
    private readonly object _gate = new();
    private readonly Dictionary<string, ContentValue> _data;

    private bool _unreadable;

    public JsonKeyValueStore(AutomationPortalPaths paths)
    {
        _file = paths.SavedValuesFile;
        _data = new(StringComparer.OrdinalIgnoreCase);
        LoadFromDisk();
    }

    private void LoadFromDisk()
    {
        var r = StoreFile.ReadText(_file);
        _unreadable = r.Status == StoreReadStatus.Unreadable;
        if (_unreadable) { StoreDiagnostics.Report($"saved-values.json can't be read right now ({r.Error})."); return; }
        if (r.Status != StoreReadStatus.Ok) return;
        try
        {
            foreach (var (k, v) in AutomationPortalJson.Deserialize<Dictionary<string, ContentValue>>(r.Text!) ?? new())
                _data.TryAdd(k, v);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)   // the second one: half an escaped character
        {
            _unreadable = !StoreFile.Quarantine(_file, out var backup);   // without a copy nothing is written, and the next change tries again
            StoreDiagnostics.Report("saved-values.json is damaged. " + StoreFile.CopyText(!_unreadable, backup), ex);
        }
    }
    public ContentValue? Get(string key) { lock (_gate) return _data.TryGetValue(key, out var v) ? v : null; }
    public IReadOnlyList<string> Keys { get { lock (_gate) return _data.Keys.ToList(); } }

    public void Set(string key, ContentValue value)
    {
        lock (_gate) { _data[key] = value; Save(); }
    }

    public bool Remove(string key)
    {
        lock (_gate) { var r = _data.Remove(key); if (r) Save(); return r; }
    }

    private void Save()
    {
        if (_unreadable)
        {
            LoadFromDisk();
            if (_unreadable) throw new LibraryException("Automation Portal couldn't read your saved values just now, so it won't change them (that could erase them). Try again in a moment.");
        }
        StoreFile.WriteText(_file, AutomationPortalJson.Serialize(_data, indented: true));
    }
}

/// <summary>Run history as monthly JSONL files; keeps the newest <see cref="MaxRecords"/> runs.</summary>
public sealed class JsonlRunHistory : IRunHistory
{
    public const int MaxRecords = 1000;
    private readonly AutomationPortalPaths _paths;
    private readonly object _gate = new();
    private int _count = -1;

    public JsonlRunHistory(AutomationPortalPaths paths) { _paths = paths; }

    private IEnumerable<string> Files() =>
        Directory.Exists(_paths.HistoryFolder) ? Directory.EnumerateFiles(_paths.HistoryFolder, "runs-*.jsonl").OrderBy(f => f, StringComparer.Ordinal) : Enumerable.Empty<string>();

    private static IEnumerable<RunRecord> ReadFile(string file)
    {
        foreach (var line in File.ReadLines(file))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            RunRecord? r = null;
            try { r = AutomationPortalJson.Deserialize<RunRecord>(line); } catch (JsonException) { }
            if (r is not null) yield return r;
        }
    }

    public void Add(RunRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_paths.HistoryFolder);
            if (_count < 0) _count = Files().Sum(f => File.ReadLines(f).Count(l => l.Length > 0));
            File.AppendAllText(_paths.HistoryFile(record.Started), AutomationPortalJson.Serialize(record) + "\n");
            if (++_count > MaxRecords + 100) Trim();
        }
    }

    private void Trim()
    {
        var all = Files().SelectMany(f => ReadFile(f)).OrderBy(r => r.Started).ToList();
        var keep = all.Skip(Math.Max(0, all.Count - MaxRecords)).ToList();
        foreach (var f in Files()) File.Delete(f);
        foreach (var g in keep.GroupBy(r => _paths.HistoryFile(r.Started)))
            File.WriteAllText(g.Key, string.Concat(g.Select(r => AutomationPortalJson.Serialize(r) + "\n")));
        _count = keep.Count;
    }

    public IReadOnlyList<RunRecord> Query(RunHistoryFilter? filter = null)
    {
        filter ??= new RunHistoryFilter();
        lock (_gate)
        {
            var result = new List<RunRecord>();
            foreach (var file in Files().Reverse())
            {
                foreach (var r in ReadFile(file).Reverse())
                {
                    if (filter.ShortcutId is { } id && r.ShortcutId != id) continue;
                    if (filter.Status is { } st && r.Status != st) continue;
                    if (filter.Since is { } since && r.Started < since) continue;
                    if (!string.IsNullOrWhiteSpace(filter.Text) && !r.ShortcutName.Contains(filter.Text, StringComparison.CurrentCultureIgnoreCase)) continue;
                    result.Add(r);
                }
            }
            return result.OrderByDescending(r => r.Started).Take(Math.Min(filter.Limit, MaxRecords)).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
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
    private List<Reminder> _items;
    private Timer? _timer;
    private bool _started;

    public ReminderStore(AutomationPortalPaths paths)
    {
        _file = paths.RemindersFile;
        _items = new();
        LoadFromDisk();
    }

    private bool _unreadable;

    private void LoadFromDisk()
    {
        var r = StoreFile.ReadText(_file);
        _unreadable = r.Status == StoreReadStatus.Unreadable;
        if (_unreadable) { StoreDiagnostics.Report($"reminders.json can't be read right now ({r.Error})."); return; }
        if (r.Status != StoreReadStatus.Ok) return;
        try { _items = AutomationPortalJson.Deserialize<List<Reminder>>(r.Text!) ?? new(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)   // the second one: half an escaped character
        {
            _unreadable = !StoreFile.Quarantine(_file, out var backup);   // without a copy nothing is written, and the next change tries again
            StoreDiagnostics.Report("reminders.json is damaged. " + StoreFile.CopyText(!_unreadable, backup), ex);
        }
    }

    public event EventHandler<Reminder>? Due;

    public Reminder Schedule(Reminder reminder)
    {
        if (reminder.Id == Guid.Empty) reminder.Id = Guid.NewGuid();
        lock (_gate)
        {
            _items.RemoveAll(r => r.Id == reminder.Id);
            _items.Add(reminder);
            Save();
            Arm();
        }
        return reminder;
    }

    public bool Cancel(Guid id)
    {
        lock (_gate)
        {
            var removed = _items.RemoveAll(r => r.Id == id) > 0;
            if (removed) { Save(); Arm(); }
            return removed;
        }
    }

    public IReadOnlyList<Reminder> List() { lock (_gate) return _items.OrderBy(r => r.When).ToList(); }

    /// <summary>Starts the timer. Reminders that came due while Automation Portal was closed fire immediately.</summary>
    public void Start() { lock (_gate) { _started = true; Arm(); } }

    private void Save()
    {
        if (_unreadable)
        {
            var mine = _items;
            _items = new();
            LoadFromDisk();
            if (_unreadable) { _items = mine; throw new LibraryException("Automation Portal couldn't read your reminders just now, so it won't change them. Try again in a moment."); }
            foreach (var r in mine) if (_items.All(x => x.Id != r.Id)) _items.Add(r);
        }
        StoreFile.WriteText(_file, AutomationPortalJson.Serialize(_items, indented: true));
    }

    private void Arm()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_started || _items.Count == 0) return;
        var next = _items.Min(r => r.When);
        var wait = next - DateTimeOffset.Now;
        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        if (wait > TimeSpan.FromHours(1)) wait = TimeSpan.FromHours(1);
        _timer = new Timer(_ => Tick(), null, wait, Timeout.InfiniteTimeSpan);
    }

    // Timer callback: nothing may escape (it would take the whole app down) and the timer must always be re-armed.
    private void Tick()
    {
        List<Reminder> due = new();
        try
        {
            lock (_gate)
            {
                try
                {
                    var now = DateTimeOffset.Now;
                    due = _items.Where(r => r.When <= now).OrderBy(r => r.When).ToList();
                    if (due.Count > 0)
                    {
                        _items.RemoveAll(r => due.Contains(r));
                        try { Save(); }
                        catch (Exception ex) { StoreDiagnostics.Report("Couldn't save reminders after one came due.", ex); }
                    }
                }
                finally { try { Arm(); } catch (Exception ex) { StoreDiagnostics.Report("Couldn't schedule the next reminder.", ex); } }
            }
        }
        catch (Exception ex) { StoreDiagnostics.Report("Reminder timer failed.", ex); }
        foreach (var r in due)
        {
            try { Due?.Invoke(this, r); } catch { }
        }
    }
    public void Dispose() { lock (_gate) { _timer?.Dispose(); _timer = null; } }
}
