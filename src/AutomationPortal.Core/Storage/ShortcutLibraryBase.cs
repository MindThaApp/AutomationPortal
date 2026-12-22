using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary><c>.autoportal</c> file format: {"format":"autoportal.shortcut","version":1,"shortcut":{…}}.</summary>
public static class ShortcutPackage
{
    public const string Format = "autoportal.shortcut";
    public const int Version = 1;
    /// <summary>The file extension shortcut files are written with.</summary>
    public const string Extension = ".autoportal";
    // The format name and extension used before the rename. Files with them still import; nothing is written with them.
    internal const string LegacyFormat = "flowmate.shortcut";
    internal const string LegacyExtension = ".flowmate";

    /// <summary>True for a shortcut file name: <c>.autoportal</c>, or the older <c>.flowmate</c>, which still imports.</summary>
    public static bool HasPackageExtension(string? path) =>
        path is not null && (path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(LegacyExtension, StringComparison.OrdinalIgnoreCase));

    public static string Serialize(Shortcut shortcut)
    {
        var obj = new Dictionary<string, object> { ["format"] = Format, ["version"] = Version, ["shortcut"] = shortcut };
        return AutomationPortalJson.Serialize(obj, indented: true);
    }

    public static Shortcut Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.GetString() is not (Format or LegacyFormat))
                throw new LibraryException("This file isn't an Automation Portal shortcut.");
            if (root.TryGetProperty("version", out var v) && v.TryGetInt32(out var ver) && ver > Version)
                throw new LibraryException("This shortcut was made with a newer version of Automation Portal. Update Automation Portal to open it.");
            var stored = root.GetProperty("shortcut");
            if (stored.ValueKind == JsonValueKind.Object && stored.EnumerateObject().Any(p => StoreGuard.IsVersion(p) && p.Value.GetDouble() > Shortcut.CurrentSchemaVersion))
                throw new LibraryException("This shortcut was made with a newer version of Automation Portal. Update Automation Portal to open it.");
            return stored.Deserialize<Shortcut>(AutomationPortalJson.Options)
                   ?? throw new LibraryException("This shortcut file is empty.");
        }
        catch (JsonException ex) { throw new LibraryException("This file is damaged and can't be opened as an Automation Portal shortcut.", ex); }
        catch (KeyNotFoundException ex) { throw new LibraryException("This file isn't an Automation Portal shortcut.", ex); }
    }

    /// <summary>Reads a <c>.autoportal</c> file. Throws <see cref="LibraryException"/> with a readable message when it isn't one.</summary>
    public static Shortcut Load(Stream stream)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        return Parse(reader.ReadToEnd());
    }

    public static Shortcut Load(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Load(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LibraryException($"Couldn't open '{Path.GetFileName(path)}'. Check it still exists and isn't open in another program.", ex);
        }
    }

    /// <summary>Writes the shortcut as <c>.autoportal</c> text (UTF-8, no BOM).</summary>
    public static void Save(Shortcut shortcut, Stream stream)
    {
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
        writer.Write(Serialize(shortcut));
    }

    /// <summary>Writes to a temporary file next to <paramref name="path"/> and then replaces it, so a failed save never leaves half a file.</summary>
    public static void Save(Shortcut shortcut, string path)
    {
        var full = Path.GetFullPath(path);
        var temp = $"{full}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(temp, Serialize(shortcut), new System.Text.UTF8Encoding(false));
            File.Move(temp, full, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch { }
            throw new LibraryException($"Couldn't save '{Path.GetFileName(path)}'. Check the folder exists and you can save there.", ex);
        }
    }

    /// <summary>
    /// Steps worth a warning before keeping someone else's shortcut: steps that run or open programs or files, download files, send
    /// files or data off the PC, delete or change things, advanced steps, and steps this version doesn't know.
    /// </summary>
    public static IReadOnlyList<ImportWarning> Inspect(Shortcut shortcut, ActionRegistry? registry)
    {
        var list = new List<ImportWarning>();
        if (registry is null) return list;
        foreach (var a in shortcut.Actions)
        {
            if (a.Flow is { Role: not FlowRole.Start }) continue;
            var d = registry.Describe(a.ActionId);
            if (d is null) { list.Add(new(a.Uid, a.ActionId, a.ActionId, ImportWarningKind.Unknown)); continue; }
            var risk = d.ImportRiskOf(a);
            var target = TargetOf(a);
            var title = target is null ? d.Title : $"{d.Title}: {target}";
            if (risk.HasFlag(ImportRisk.RunsPrograms)) list.Add(new(a.Uid, a.ActionId, title, ImportWarningKind.RunsPrograms));
            if (risk.HasFlag(ImportRisk.DownloadsFiles)) list.Add(new(a.Uid, a.ActionId, title, ImportWarningKind.DownloadsFiles));
            if (risk.HasFlag(ImportRisk.SendsData)) list.Add(new(a.Uid, a.ActionId, title, ImportWarningKind.SendsData));
            if (risk.HasFlag(ImportRisk.ControlsApps)) list.Add(new(a.Uid, a.ActionId, title, ImportWarningKind.ControlsApps));
            if (d.IsDestructiveFor(a)) list.Add(new(a.Uid, a.ActionId, d.Title, ImportWarningKind.Destructive));
            else if (d.IsAdvanced && risk == ImportRisk.None) list.Add(new(a.Uid, a.ActionId, d.Title, ImportWarningKind.Advanced));
        }
        return list;
    }

    /// <summary>What the step really points at, so a friendly name can't hide it: an app's program path, a file, or a web site.</summary>
    internal static string? TargetOf(ActionInstance a)
    {
        foreach (var v in a.Parameters.Values)
        {
            if (v is AppValue app && !string.IsNullOrWhiteSpace(app.Id)) return app.Id.Trim();
            if (v is FileValue f && !string.IsNullOrWhiteSpace(f.Path)) return f.Path.Trim();
        }
        foreach (var key in new[] { "url", "topic", "to" })
        {
            if (!a.Parameters.TryGetValue(key, out var v) || v is not TextValue t) continue;
            var text = t.ToLiteralText().Trim();
            if (text.Length == 0) continue;
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0) return uri.Host;
            return text.Length > 80 ? text[..80] + "…" : text;
        }
        return null;
    }
}

/// <summary>In-memory library logic shared by the JSON store and test fakes. Subclasses persist via the protected hooks.</summary>
public abstract class ShortcutLibraryBase : IShortcutLibrary
{
    protected readonly object Gate = new();
    protected Dictionary<Guid, Shortcut> ShortcutMap = new();
    protected List<ShortcutFolder> FolderList = new();
    protected List<Automation> AutomationList = new();
    protected List<Snippet> SnippetList = new();
    protected readonly ActionRegistry? Registry;

    protected ShortcutLibraryBase(ActionRegistry? registry) { Registry = registry; }

    public event EventHandler<LibraryChangedEventArgs>? Changed;
    protected void RaiseChanged(LibraryChange what, bool external = false) => Changed?.Invoke(this, new LibraryChangedEventArgs(what, external));

    protected virtual void PersistShortcut(Shortcut s) { }
    protected virtual void PersistShortcutDeleted(Guid id) { }
    protected virtual void PersistFolders() { }
    protected virtual void PersistAutomations() { }
    protected virtual void PersistSnippets() { }

    /// <summary>Throws when the shortcut's file must not be changed. Called before anything is, so a change to several shortcuts never stops half-way. The caller holds <see cref="Gate"/>.</summary>
    private protected virtual void CheckCanPersist(Shortcut s) => CheckVersion(s);

    private protected static void CheckVersion(Shortcut s)
    {
        if (s.SchemaVersion > Shortcut.CurrentSchemaVersion) throw new LibraryException(Strings.Format("StoreGuard_ShortcutNewerVersion", s.Name));
    }

    public IReadOnlyList<Shortcut> All { get { lock (Gate) return ShortcutMap.Values.OrderBy(s => s.SortOrder).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<ShortcutFolder> Folders { get { lock (Gate) return FolderList.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<Automation> Automations { get { lock (Gate) return AutomationList.ToList(); } }
    public IReadOnlyList<Snippet> Snippets { get { lock (Gate) return SnippetList.ToList(); } }

    public Shortcut? GetById(Guid id) { lock (Gate) return ShortcutMap.TryGetValue(id, out var s) ? s : null; }

    public Shortcut? FindByName(string name)
    {
        lock (Gate) return ShortcutMap.Values.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
    }

    public bool IsNameTaken(string name, Guid? exceptId = null)
    {
        lock (Gate) return ShortcutMap.Values.Any(s => s.Id != exceptId && string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
    }

    public void Save(Shortcut shortcut)
    {
        lock (Gate) SaveLocked(shortcut);
        RaiseChanged(LibraryChange.Shortcuts);
    }

    public void SaveMany(IEnumerable<Shortcut> shortcuts)
    {
        var any = false;
        LibraryException? refused = null;
        lock (Gate)
            foreach (var s in shortcuts)
            {
                // One shortcut that can't be written (locked, or from a newer version) doesn't cost the others their change.
                try { SaveLocked(s); any = true; }
                catch (LibraryException ex) { refused ??= ex; }
            }
        if (any) RaiseChanged(LibraryChange.Shortcuts);
        if (refused is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refused);
    }

    /// <summary>Validates and persists; the caller holds <see cref="Gate"/>.</summary>
    private protected void SaveLocked(Shortcut shortcut)
    {
        CheckVersion(shortcut);
        if (string.IsNullOrWhiteSpace(shortcut.Name)) throw new LibraryException("Give the shortcut a name first.");
        if (IsNameTaken(shortcut.Name, shortcut.Id))
            throw new LibraryException($"A shortcut named \"{shortcut.Name.Trim()}\" already exists. Choose a different name.");
        shortcut.Name = shortcut.Name.Trim();
        shortcut.ModifiedAt = DateTimeOffset.Now;
        var copy = shortcut.Clone();
        ShortcutMap.TryGetValue(copy.Id, out var previous);
        ShortcutMap[copy.Id] = copy;
        try { PersistShortcut(copy); }
        catch
        {
            if (previous is null) ShortcutMap.Remove(copy.Id); else ShortcutMap[copy.Id] = previous;
            throw;
        }
    }

    public void Delete(Guid id)
    {
        lock (Gate)
        {
            if (!ShortcutMap.Remove(id, out var old)) return;
            try { PersistShortcutDeleted(id); }
            catch { ShortcutMap[id] = old; throw; }
        }
        RaiseChanged(LibraryChange.Shortcuts);
    }

    public void SaveFolder(ShortcutFolder folder)
    {
        lock (Gate)
        {
            var copy = AutomationPortalJson.Clone(folder);
            var before = FolderList.ToList();
            var i = FolderList.FindIndex(f => f.Id == copy.Id);
            if (i >= 0) FolderList[i] = copy; else FolderList.Add(copy);
            try { PersistFolders(); } catch { FolderList = before; throw; }
        }
        RaiseChanged(LibraryChange.Folders);
    }

    public void DeleteFolder(Guid id)
    {
        var moved = new List<Shortcut>();
        lock (Gate)
        {
            if (!FolderList.Any(f => f.Id == id)) return;
            foreach (var s in ShortcutMap.Values.Where(s => s.FolderId == id)) CheckCanPersist(s);
            var before = FolderList.ToList();
            FolderList.RemoveAll(f => f.Id == id);
            try { PersistFolders(); } catch { FolderList = before; throw; }
            foreach (var s in ShortcutMap.Values.Where(s => s.FolderId == id)) { s.FolderId = null; moved.Add(s); }
            foreach (var s in moved) PersistShortcut(s);
        }
        RaiseChanged(LibraryChange.Folders | LibraryChange.Shortcuts);
    }

    public void SaveAutomation(Automation automation)
    {
        lock (Gate)
        {
            var copy = automation.Clone();
            var before = AutomationList.ToList();
            var i = AutomationList.FindIndex(a => a.Id == copy.Id);
            if (i >= 0) AutomationList[i] = copy; else AutomationList.Add(copy);
            try { PersistAutomations(); } catch { AutomationList = before; throw; }
        }
        RaiseChanged(LibraryChange.Automations);
    }

    public void DeleteAutomation(Guid id)
    {
        lock (Gate)
        {
            var before = AutomationList.ToList();
            if (AutomationList.RemoveAll(a => a.Id == id) == 0) return;
            try { PersistAutomations(); } catch { AutomationList = before; throw; }
        }
        RaiseChanged(LibraryChange.Automations);
    }

    public void SaveSnippet(Snippet snippet)
    {
        lock (Gate)
        {
            var copy = snippet.Clone();
            var before = SnippetList.ToList();
            var i = SnippetList.FindIndex(s => s.Id == copy.Id);
            if (i >= 0) SnippetList[i] = copy; else SnippetList.Add(copy);
            try { PersistSnippets(); } catch { SnippetList = before; throw; }
        }
        RaiseChanged(LibraryChange.Snippets);
    }

    public void DeleteSnippet(Guid id)
    {
        lock (Gate)
        {
            var before = SnippetList.ToList();
            if (SnippetList.RemoveAll(s => s.Id == id) == 0) return;
            try { PersistSnippets(); } catch { SnippetList = before; throw; }
        }
        RaiseChanged(LibraryChange.Snippets);
    }

    public ImportResult Import(Shortcut shortcut)
    {
        var copy = shortcut.Clone();
        string? renamedFrom = null;
        // Imported shortcuts are inert until the user reviews them: no global hotkey, Quick Run alias or Send To entry.
        var pendingHotkey = copy.Hotkey; var pendingAlias = copy.Alias; var pendingSendTo = copy.ShowInSendTo;
        copy.Hotkey = null; copy.Alias = null; copy.ShowInSendTo = false;
        lock (Gate)
        {
            copy.Id = Guid.NewGuid();
            copy.CreatedAt = DateTimeOffset.Now;
            var baseName = string.IsNullOrWhiteSpace(copy.Name) ? "Imported Shortcut" : copy.Name.Trim();
            var name = NameClash.Unique(baseName, n => IsNameTaken(n));
            if (name != baseName) renamedFrom = baseName;
            copy.Name = name;
            if (copy.FolderId is { } fid && !FolderList.Any(f => f.Id == fid)) copy.FolderId = null;
            copy.SortOrder = ShortcutMap.Count == 0 ? 0 : ShortcutMap.Values.Max(s => s.SortOrder) + 1;
        }
        Save(copy);
        return new ImportResult { Shortcut = GetById(copy.Id)!, RenamedFrom = renamedFrom, Warnings = ShortcutPackage.Inspect(copy, Registry), PendingHotkey = pendingHotkey, PendingAlias = pendingAlias, PendingShowInSendTo = pendingSendTo };
    }

    public ImportResult ImportJson(string automationportalJson) => Import(ShortcutPackage.Parse(automationportalJson));

    public string Export(Guid id)
    {
        var s = GetById(id) ?? throw new LibraryException("That shortcut doesn't exist any more.");
        CheckVersion(s);   // the export would lack whatever this version doesn't know
        return ShortcutPackage.Serialize(s);
    }
}
