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
        _unreadable = false; LoadError = null; LoadProblem = c.Problem;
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
                _unreadable = StoreGuard.KeepDamagedCopy(_paths.SettingsFile, c) is null;
                LoadError = $"settings.json is damaged ({c.Detail}). "
                    + (_unreadable ? "A copy could not be made, so the file is left untouched and defaults are used." : "A copy was kept next to it and defaults are used.");
                break;
        }
        if (LoadError is not null) StoreDiagnostics.Report(LoadError);
        if (c.Value is not { } loaded) return new AppSettings { SettingsVersion = AppSettings.CurrentVersion };
        if (Migrate(loaded)) { try { StoreFile.WriteText(_paths.SettingsFile, AutomationPortalJson.Serialize(loaded, indented: true)); } catch (IOException) { } }
        return loaded;
    }

    /// <summary>Writes <see cref="_current"/>, unless the file on disk has meanwhile been saved by a newer version (then changes stay in memory from here on).</summary>
    private void Save()
    {
        var c = StoreGuard.Read(_paths.SettingsFile, AppSettings.CurrentVersion, _ => new object(), VersionProperty);
        if (c.Problem == SettingsLoadProblem.NewerVersion) { Load(); return; }
        if (c.Problem == SettingsLoadProblem.CantRead || (c.Problem == SettingsLoadProblem.Damaged && StoreGuard.KeepDamagedCopy(_paths.SettingsFile, c) is null))
            throw new IOException(StoreGuard.MessageFor(c.Problem, Path.GetFileName(_paths.SettingsFile)));
        StoreFile.WriteText(_paths.SettingsFile, AutomationPortalJson.Serialize(_current, indented: true), backup: c.Problem == SettingsLoadProblem.None);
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
            if (_unreadable)
            {
                // The real file may hold the library location and more; only write once we have actually read it.
                var again = Load();
                if (!_unreadable) _current = again;
            }
            change(_current);
            if (!_unreadable) Save();
            snapshot = _current;
        }
        Changed?.Invoke(this, snapshot);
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

    /// <summary>Why the saved keys can't be read or changed (None when they can). Set by the last read; "can't be unlocked" counts as <see cref="SettingsLoadProblem.CantRead"/>, never as empty.</summary>
    public SettingsLoadProblem LoadProblem { get; private set; }
    /// <summary>The same in one plain sentence for the person; null when there is no problem.</summary>
    public string? LoadError { get; private set; }

    /// <summary>
    /// What this version can read of the file. With a <see cref="LoadProblem"/> the file must not be written: a file that can't be unlocked
    /// may be whole for another Windows account, so it is never replaced, moved or copied over. Messages never hold a key or its value.
    /// </summary>
    private Dictionary<string, JsonElement> Read()
    {
        var name = Path.GetFileName(_file);
        var r = StoreFile.ReadBytes(_file);
        if (r.Status == StoreReadStatus.Missing) return Found(new(), SettingsLoadProblem.None, null);
        if (r.Status == StoreReadStatus.Unreadable) return Found(new(), SettingsLoadProblem.CantRead, StoreGuard.MessageFor(SettingsLoadProblem.CantRead, name));
        byte[] plain;
        try { plain = ProtectedData.Unprotect(r.Bytes!, Entropy, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return Found(new(), SettingsLoadProblem.CantRead, Strings.Format("StoreGuard_SecretsLocked", name)); }
        var c = StoreGuard.Parse(plain, 1, Entries);
        return c.Problem switch
        {
            SettingsLoadProblem.None => Found(c.Value!, c.Problem, null),
            SettingsLoadProblem.NewerVersion => Found(c.Root.ValueKind == JsonValueKind.Object ? Entries(c.Root) : new(), c.Problem, StoreGuard.MessageFor(c.Problem, name)),
            _ => Found(new(), c.Problem, Strings.Format("StoreGuard_SecretsDamaged", name)),
        };
    }

    private static Dictionary<string, JsonElement> Entries(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Not a list of saved keys.");
        var d = new Dictionary<string, JsonElement>();
        foreach (var p in root.EnumerateObject()) d[p.Name] = p.Value.Clone();
        return d;
    }

    private Dictionary<string, JsonElement> Found(Dictionary<string, JsonElement> data, SettingsLoadProblem problem, string? message)
    {
        // Keys are read often: say it once, not on every read.
        if (message is not null && message != LoadError) StoreDiagnostics.Report(message);
        LoadProblem = problem;
        LoadError = message;
        return data;
    }

    private Dictionary<string, JsonElement> ReadForWrite()
    {
        var d = Read();
        return LoadError is { } why ? throw new LibraryException(why) : d;
    }

    private void Write(Dictionary<string, JsonElement> data)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(data);
        StoreFile.WriteBytes(_file, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
    }
    public string? Get(string name) { lock (_gate) return Read().TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }

    public void Set(string name, string value) { lock (_gate) { var d = ReadForWrite(); d[name] = JsonSerializer.SerializeToElement(value); Write(d); } }

    public void Remove(string name) { lock (_gate) { var d = ReadForWrite(); if (d.Remove(name)) Write(d); } }
}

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
        if (entries is not null || c.Missing)
        {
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
        var copy = c.Problem == SettingsLoadProblem.Damaged ? StoreGuard.KeepDamagedCopy(_file, c) : null;
        var message = c.Problem == SettingsLoadProblem.None ? null : StoreGuard.MessageFor(c.Problem, name, copy);
        if (message is not null && message != _blocked) StoreDiagnostics.Report(message);
        _blocked = copy is null ? message : null;
    }

    private static List<KeyValuePair<string, JsonElement>> Entries(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
            ? root.EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value.Clone())).ToList()
            : throw new JsonException("Not a list of saved values.");

    public ContentValue? Get(string key) { lock (_gate) return _data.TryGetValue(key, out var v) ? v.Value : null; }
    public IReadOnlyList<string> Keys { get { lock (_gate) return _data.Keys.ToList(); } }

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
    private List<Reminder> _items;
    private Timer? _timer;
    private bool _started;

    public ReminderStore(AutomationPortalPaths paths)
    {
        _file = paths.RemindersFile;
        _items = new();
        LoadFromDisk();
    }

    /// <summary>Why the file must not be written; null when it may be.</summary>
    private string? _blocked;
    private bool _newer;

    private void LoadFromDisk()
    {
        var (c, items) = StoreGuard.ReadList<Reminder>(_file, Reminder.CurrentSchemaVersion);
        _newer = c.Problem == SettingsLoadProblem.NewerVersion;
        var copy = c.Problem == SettingsLoadProblem.Damaged ? StoreGuard.KeepDamagedCopy(_file, c) : null;
        var message = c.Problem == SettingsLoadProblem.None ? null : StoreGuard.MessageFor(c.Problem, Path.GetFileName(_file), copy);
        if (message is not null && message != _blocked) StoreDiagnostics.Report(message);
        _blocked = copy is null ? message : null;
        if (c.Problem is SettingsLoadProblem.CantRead or SettingsLoadProblem.Damaged) return;
        // A newer version's file can't be updated, so one that is already overdue would fire again at every start.
        var now = DateTimeOffset.Now;
        _items = _newer ? items.Where(r => r.When > now).ToList() : items;
    }

    public event EventHandler<Reminder>? Due;

    public Reminder Schedule(Reminder reminder)
    {
        if (reminder.Id == Guid.Empty) reminder.Id = Guid.NewGuid();
        lock (_gate)
        {
            var before = _items.ToList();
            _items.RemoveAll(r => r.Id == reminder.Id);
            _items.Add(reminder);
            try { Save(); } catch { _items = before; throw; }
            Arm();
        }
        return reminder;
    }

    public bool Cancel(Guid id)
    {
        lock (_gate)
        {
            var before = _items.ToList();
            var removed = _items.RemoveAll(r => r.Id == id) > 0;
            if (removed) { try { Save(); } catch { _items = before; throw; } Arm(); }
            return removed;
        }
    }

    public IReadOnlyList<Reminder> List() { lock (_gate) return _items.OrderBy(r => r.When).ToList(); }

    /// <summary>Starts the timer. Reminders that came due while Automation Portal was closed fire immediately.</summary>
    public void Start() { lock (_gate) { _started = true; Arm(); } }

    private void Save()
    {
        if (_blocked is not null)
        {
            var mine = _items;
            LoadFromDisk();
            if (_blocked is { } why) { _items = mine; throw new LibraryException(why); }
            foreach (var r in mine) if (_items.All(x => x.Id != r.Id)) _items.Add(r);
        }
        StoreGuard.CheckItems(_file, Reminder.CurrentSchemaVersion, _items.Select(r => r.SchemaVersion));
        var healthy = StoreGuard.CheckBeforeWrite(_file, Reminder.CurrentSchemaVersion);
        StoreFile.WriteText(_file, AutomationPortalJson.Serialize(_items, indented: true), backup: healthy);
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
                        try { if (!_newer) Save(); }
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
