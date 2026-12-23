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

    private const string VersionProperty = "settingsVersion";

    /// <summary>Set when settings.json exists but couldn't be read, is damaged, or was saved by a newer version: defaults are used in memory and the file is left untouched.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Why <see cref="LoadError"/> is set (None when it is not).</summary>
    public SettingsLoadProblem LoadProblem { get; private set; }

    /// <summary>The copy kept next to settings.json when it was saved by a newer version; null when no copy was made.</summary>
    public string? NewerVersionBackup { get; private set; }

    private bool _newerBackupTried;
    /// <summary>Hash of settings.json as last read or written here.</summary>
    private string _known = "";

    public JsonSettingsStore(AutomationPortalPaths paths)
    {
        _paths = paths;
        _current = Load();
    }

    public AppSettings Current { get { lock (_gate) return _current; } }
    public event EventHandler<AppSettings>? Changed;

    private AppSettings Load()
    {
        var c = StoreGuard.Read(_paths.SettingsFile, AppSettings.CurrentVersion, r => r.Deserialize<AppSettings>(AutomationPortalJson.Options), VersionProperty);
        _unreadable = false; LoadError = null; LoadProblem = c.Problem; _known = c.Hash;
        switch (c.Problem)
        {
            case SettingsLoadProblem.CantRead:
                _unreadable = true;
                LoadError = $"settings.json can't be read right now ({c.Detail}). Automation Portal is using default settings and won't overwrite your file.";
                break;
            case SettingsLoadProblem.NewerVersion:
                // Saved by a newer build: this class would drop the fields it doesn't know on the next save. Keep one copy, use defaults,
                // and never write the file (the unreadable path does the same: Update changes memory only).
                _unreadable = true;
                if (!_newerBackupTried) { _newerBackupTried = true; NewerVersionBackup = StoreFile.KeepCopy(_paths.SettingsFile, c.Bytes!, "newer-v" + c.Version, reuse: false); }
                LoadError = $"settings.json was saved by a newer version of Automation Portal (settings version {c.Version}; this version reads up to {AppSettings.CurrentVersion}). "
                    + "The file is left untouched" + (NewerVersionBackup is null ? " (a copy could not be made)" : $" and a copy was kept as {Path.GetFileName(NewerVersionBackup)}")
                    + ". Default settings are used for this session and changes are not saved.";
                break;
            case SettingsLoadProblem.Damaged:
                var kept = StoreGuard.KeepDamagedCopy(_paths.SettingsFile, c);
                _unreadable = kept is null;
                LoadError = $"settings.json is damaged ({c.Detail}). "
                    + (_unreadable ? "A copy could not be made, so the file is left untouched and defaults are used." : "A copy was kept next to it and defaults are used." + (kept?.LastGood is { } good ? $" The last good one was kept as {Path.GetFileName(good)}." : ""));
                break;
        }
        if (LoadError is not null) StoreDiagnostics.Report(LoadError);
        if (c.Missing && FromBackup() is { } last)
        {
            SyncCrashOptOut(last);
            return last;
        }
        if (c.Value is not { } loaded)
        {
            var backup = c.Problem == SettingsLoadProblem.Damaged ? LastBackup() : null;
            var optedOut = CrashReportCache.IsOptedOut(_paths.LocalRoot) || backup?.CrashReportsChoice == false;
            // After a damaged settings file, an unknown crash-report choice (including an ON value only in .bak) counts as OFF.
            bool? crashChoice = optedOut || c.Problem == SettingsLoadProblem.Damaged ? false : null;
            if (crashChoice == false) CrashReportCache.SetOptedOut(_paths.LocalRoot, true);
            return new AppSettings
            {
                SettingsVersion = AppSettings.CurrentVersion,
                LibraryUnknown = c.Problem,
                LibraryFolder = backup?.LibraryFolder,
                CrashReportsChoice = crashChoice,
            };
        }
        // "Can't be read" and "newer" were true for a moment, not for this file; only the person's choice ends the question.
        if (loaded.LibraryUnknown != SettingsLoadProblem.None)
        {
            loaded.LibraryUnknown = SettingsLoadProblem.Damaged;
            loaded.CrashReportsChoice ??= false;
        }
        SyncCrashOptOut(loaded);
        if (Migrate(loaded)) { try { Write(loaded, backup: true); } catch (IOException) { } }
        return loaded;
    }

    private void SyncCrashOptOut(AppSettings settings)
    {
        if (settings.CrashReportsChoice == false)
            CrashReportCache.SetOptedOut(_paths.LocalRoot, true);
        else if (CrashReportCache.IsOptedOut(_paths.LocalRoot))
            settings.CrashReportsChoice = false;
    }

    /// <summary>
    /// settings.json is gone, but its .bak says this isn't a first run: go on from the settings before the last change, and ask where the
    /// library is. Null when there is no .bak.
    /// </summary>
    private AppSettings? FromBackup()
    {
        var bak = StoreGuard.Read(_paths.SettingsFile + ".bak", AppSettings.CurrentVersion, r => r.Deserialize<AppSettings>(AutomationPortalJson.Options), VersionProperty);
        if (bak.Missing) return null;
        // One that can't be used here is kept: the second save from now on writes over it.
        if (bak.Value is null && bak.Bytes is { } bytes) StoreFile.KeepCopy(_paths.SettingsFile, bytes, "before-damage");
        var s = bak.Value ?? new AppSettings { SettingsVersion = AppSettings.CurrentVersion };
        Migrate(s);
        s.LibraryUnknown = SettingsLoadProblem.Damaged;
        s.CrashReportsChoice ??= false;
        return s;
    }

    /// <summary>
    /// Takes over what was read again. When the file couldn't be read at start there are only defaults in memory, so then also what it
    /// turned out to be: going on with "can't be read" would save that as the truth.
    /// </summary>
    private void Adopt(AppSettings again)
    {
        if (LoadProblem == SettingsLoadProblem.None
            || (_current.LibraryUnknown is SettingsLoadProblem.CantRead or SettingsLoadProblem.NewerVersion && again.LibraryUnknown != _current.LibraryUnknown)) _current = again;
    }

    /// <summary>The last good settings before the last change: worth proposing and preserving opt-outs, not worth relying on for the library.</summary>
    private AppSettings? LastBackup() =>
        StoreGuard.Read(_paths.SettingsFile + ".bak", AppSettings.CurrentVersion, r => r.Deserialize<AppSettings>(AutomationPortalJson.Options), VersionProperty).Value;

    /// <summary>Reads settings.json again after it couldn't be read. True when it is in use now.</summary>
    public bool TryAgain()
    {
        AppSettings snapshot;
        lock (_gate)
        {
            if (!_unreadable) return LoadProblem == SettingsLoadProblem.None;
            if (!File.Exists(_paths.SettingsFile)) return false;
            var before = _current;
            Adopt(Load());
            if (ReferenceEquals(_current, before)) return false;
            snapshot = _current;
        }
        Changed?.Invoke(this, snapshot);
        return LoadProblem == SettingsLoadProblem.None;
    }

    /// <summary>Writes <see cref="_current"/>, unless the file on disk has meanwhile been saved by a newer version (then changes stay in memory from here on).</summary>
    private void Save()
    {
        var c = StoreGuard.Read(_paths.SettingsFile, AppSettings.CurrentVersion, _ => new object(), VersionProperty);
        if (c.Problem == SettingsLoadProblem.NewerVersion) { Load(); return; }
        var name = Path.GetFileName(_paths.SettingsFile);
        if (c.Problem == SettingsLoadProblem.Damaged && StoreGuard.KeepDamagedCopy(_paths.SettingsFile, c) is { } kept) StoreDiagnostics.Report(StoreGuard.MessageFor(c.Problem, name, kept));
        else if (c.Problem != SettingsLoadProblem.None) throw new IOException(StoreGuard.MessageFor(c.Problem, name));
        Write(_current, backup: c.Problem == SettingsLoadProblem.None);
    }

    private void Write(AppSettings settings, bool backup)
    {
        var text = AutomationPortalJson.Serialize(settings, indented: true);
        StoreFile.WriteText(_paths.SettingsFile, text, backup);
        _known = StoreGuard.HashOf(new UTF8Encoding(false).GetBytes(text));
    }

    /// <summary>Takes over what something else (the command line, a second copy of the app) saved since, so the change is made to that and not to an older copy.</summary>
    private void TakeOver()
    {
        if (!_unreadable)
        {
            // Missing, locked or damaged now: what is in memory stays, and Save decides what may happen to the file.
            var c = StoreGuard.Read(_paths.SettingsFile, AppSettings.CurrentVersion, _ => new object(), VersionProperty);
            if (c.Missing || c.Problem is SettingsLoadProblem.CantRead or SettingsLoadProblem.Damaged || c.Hash == _known) return;
        }
        Adopt(Load());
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

    public void Update(Action<AppSettings> change)
    {
        AppSettings snapshot;
        lock (_gate)
        {
            // The real file may hold the library location and more; only write once we have actually read it.
            TakeOver();
            change(_current);
            if (_current.CrashReportsChoice == false)
                CrashReportCache.SetOptedOut(_paths.LocalRoot, true);
            if (!_unreadable)
            {
                Save();
                if (!_unreadable && _current.CrashReportsChoice == true)
                    CrashReportCache.SetOptedOut(_paths.LocalRoot, false);
            }
            snapshot = _current;
        }
        Changed?.Invoke(this, snapshot);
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
                    catch (JsonException) { unreadable = true; }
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
            // Takes the place of one this version couldn't read: keep that first.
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
        StoreFile.WriteText(_file, AutomationPortalJson.Serialize(file, indented: true), backup: _read.Problem == SettingsLoadProblem.None);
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
    internal Action<string, string> WriteText = File.WriteAllText;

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

    internal void Trim()
    {
        var all = Files().SelectMany(f => ReadFile(f)).OrderBy(r => r.Started).ToList();
        var keep = all.Skip(Math.Max(0, all.Count - MaxRecords)).ToList();
        var existing = Files().ToList();
        var rewritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Each kept file is replaced in one step from a verified temp file, so the old version is never gone before the new one is complete.
        foreach (var g in keep.GroupBy(r => _paths.HistoryFile(r.Started)))
        {
            var lines = g.Select(r => AutomationPortalJson.Serialize(r) + "\n").ToList();
            PathSafety.WriteViaTemp(g.Key, temp =>
            {
                WriteText(temp, string.Concat(lines));
                if (File.ReadLines(temp).Count(l => l.Length > 0) != lines.Count)
                    throw new IOException("The trimmed run history didn't verify, so the existing history was left as it was.");
            });
            rewritten.Add(Path.GetFullPath(g.Key));
        }
        // Only now are files left with no kept record (all of them older than the kept runs) removed.
        foreach (var f in existing.Where(f => !rewritten.Contains(Path.GetFullPath(f)))) File.Delete(f);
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
        _known = StoreGuard.HashOf(new UTF8Encoding(false).GetBytes(text));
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
            try { Due?.Invoke(this, r); } catch { }
        }
    }
    public void Dispose() { lock (_gate) { _timer?.Dispose(); _timer = null; } }
}
