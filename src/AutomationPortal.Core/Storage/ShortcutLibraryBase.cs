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

    /// <summary>
    /// True when a web request in the shortcut has header values typed into it. They can hold a key or a password, and whoever gets
    /// an exported file can read them.
    /// </summary>
    public static bool HasTypedHeaders(Shortcut shortcut) => shortcut.Actions.Any(a => TypedHeaders(a) is not null);

    /// <summary>A copy without the typed header values. Header names, and values that are only a variable, stay.</summary>
    public static Shortcut WithoutTypedHeaders(Shortcut shortcut)
    {
        var copy = shortcut.Clone();
        foreach (var a in copy.Actions)
            if (TypedHeaders(a) is { } cleaned) a.Parameters["headers"] = cleaned;
        return copy;
    }

    /// <summary>The headers of a web request without what was typed into their values, or null when nothing was.</summary>
    private static ParamValue? TypedHeaders(ActionInstance a)
    {
        if (a.ActionId != "web.fetch" || !a.Parameters.TryGetValue("headers", out var headers)) return null;
        if (headers is not DictValue dict) return headers is VarValue or AskValue ? null : ParamValue.Dict();
        static bool Safe(ParamValue v) => v is VarValue or AskValue || v is TextValue t && t.Parts.All(p => string.IsNullOrEmpty(p.Literal));
        return dict.Items.All(i => Safe(i.Value)) ? null : new DictValue(dict.Items.Select(i => Safe(i.Value) ? i : new DictEntry(i.Key, ParamValue.Text(""))).ToList());
    }

    public static string Serialize(Shortcut shortcut)
    {
        var obj = new Dictionary<string, object> { ["format"] = Format, ["version"] = Version, ["shortcut"] = shortcut };
        return AutomationPortalJson.Serialize(obj, indented: true);
    }

    internal const int MaxPackageChars = 32 * 1024 * 1024;
    private const int MaxPackageDepth = 64;

    public static Shortcut Parse(string json)
    {
        if (string.IsNullOrEmpty(json))
            throw new LibraryException("This shortcut file is empty.");
        if (json.Length > MaxPackageChars)
            throw new LibraryException("This shortcut file is too large to open.");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxPackageDepth });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.GetString() is not (Format or LegacyFormat))
                throw new LibraryException("This file isn't an Automation Portal shortcut.");
            if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.GetDouble() > Version)
                throw new LibraryException("This shortcut was made with a newer version of Automation Portal. Update Automation Portal to open it.");
            var stored = root.GetProperty("shortcut");
            if (stored.ValueKind == JsonValueKind.Object && stored.EnumerateObject().Any(p => StoreGuard.IsVersion(p) && p.Value.GetDouble() > Shortcut.CurrentSchemaVersion))
                throw new LibraryException("This shortcut was made with a newer version of Automation Portal. Update Automation Portal to open it.");
            return stored.Deserialize<Shortcut>(AutomationPortalJson.Options)
                   ?? throw new LibraryException("This shortcut file is empty.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException) { throw new LibraryException("This file is damaged and can't be opened as an Automation Portal shortcut.", ex); }
        catch (KeyNotFoundException ex) { throw new LibraryException("This file isn't an Automation Portal shortcut.", ex); }
    }

    /// <summary>Reads a <c>.autoportal</c> file. Throws <see cref="LibraryException"/> with a readable message when it isn't one.</summary>
    public static Shortcut Load(Stream stream)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        var buf = new char[8192];
        var sb = new System.Text.StringBuilder();
        int read;
        while ((read = reader.Read(buf, 0, buf.Length)) > 0)
        {
            if (sb.Length + read > MaxPackageChars)
                throw new LibraryException("This shortcut file is too large to open.");
            sb.Append(buf, 0, read);
        }
        return Parse(sb.ToString());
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

    /// <summary>Writes to a temporary file next to <paramref name="path"/>, flushes it to disk, and then replaces it, so a failed save never leaves half a file.</summary>
    public static void Save(Shortcut shortcut, string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            AtomicFile.WriteAllText(full, Serialize(shortcut));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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

    /// <summary>What was read again from disk while a change was being prepared; raised once the lock is free.</summary>
    private protected LibraryChange ReadAgain;

    /// <summary>
    /// Runs under the lock before a list is changed. Throws when it can't be saved, or when item <paramref name="id"/> itself was changed by
    /// something else since it was loaded. Other items changed meanwhile are taken over, so the change is made to what is in the file now.
    /// </summary>
    private protected virtual void PrepareListChange(LibraryChange list, Guid id) { }

    /// <summary>Keeps the file that holds somebody else's version of an item under a name of its own, before an edit replaces it. Throws when it can't. Returns the name, and what to tell the person once the edit is saved.</summary>
    private protected virtual (string Name, string? Message) KeepReplaced(LibraryChange list) => ("", null);

    /// <summary>Puts somebody else's version of a shortcut in its version history, before an edit replaces it. Throws when it can't.</summary>
    private protected virtual (string Name, string? Message) KeepReplaced(Shortcut other) => ("", null);

    private static void Tell(string? message) { if (message is not null) StoreDiagnostics.Report(message); }

    private protected static LibraryException DeletedElsewhere(string label) => new(Strings.Format("StoreGuard_DeletedElsewhere", label)) { ChangedMeanwhile = true, ItemDeleted = true };
    private protected static LibraryException ChangedElsewhere(string label) => new(Strings.Format("StoreGuard_ChangedElsewhere", label)) { ChangedMeanwhile = true };

    /// <summary>
    /// The first half of saving an edit that was open for a while: brings the list up to date and compares the item with what the edit began
    /// from. Null when nobody else changed it.
    /// </summary>
    private ReplacedItem<T>? Compare<T>(LibraryChange list, Guid id, string label, T basedOn, bool keepOther, Func<T?> inLibrary, out string? message) where T : class
    {
        message = null;
        try { PrepareListChange(list, id); }
        catch (LibraryException ex) when (ex.ChangedMeanwhile) { /* the library has the other version now: compared below */ }
        var other = inLibrary() ?? throw DeletedElsewhere(label);
        if (AutomationPortalJson.Serialize(other) == AutomationPortalJson.Serialize(basedOn)) return null;
        if (!keepOther) throw ChangedElsewhere(label);
        (var name, message) = KeepReplaced(list);
        return new(name, other);
    }

    /// <summary>Runs an action under the lock, then raises <see cref="Changed"/> for anything that was read again meanwhile, also when the action failed.</summary>
    private protected void Locked(Action action)
    {
        var readAgain = LibraryChange.None;
        try
        {
            lock (Gate)
            {
                try { action(); }
                finally { readAgain = ReadAgain; ReadAgain = LibraryChange.None; }
            }
        }
        finally { if (readAgain != LibraryChange.None) RaiseChanged(readAgain, external: true); }
    }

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
        Locked(() => SaveLocked(shortcut));
        RaiseChanged(LibraryChange.Shortcuts);
    }

    public ReplacedItem<Shortcut>? Save(Shortcut shortcut, Shortcut basedOn)
    {
        ReplacedItem<Shortcut>? replaced = null;
        string? message = null;
        Locked(() =>
        {
            CheckVersion(shortcut);
            try { CheckCanPersist(shortcut); }
            catch (LibraryException ex) when (ex.ChangedMeanwhile) { /* the library has the other version now: compared below */ }
            if (ShortcutMap.TryGetValue(shortcut.Id, out var other) && !SameContent(other, basedOn))
            {
                (var name, message) = KeepReplaced(other);
                replaced = new(name, other);
            }
            SaveLocked(shortcut);
        });
        Tell(message);
        RaiseChanged(LibraryChange.Shortcuts);
        return replaced;
    }

    /// <summary>The place in the library and the save time don't count: they change without anyone editing the shortcut.</summary>
    private protected static bool SameContent(Shortcut a, Shortcut b) => ContentHash(a) == ContentHash(b);
    private static string ContentHash(Shortcut s) => ShortcutVersions.ContentHash(System.Text.Encoding.UTF8.GetBytes(AutomationPortalJson.Serialize(s)));

    public void SaveMany(IEnumerable<Shortcut> shortcuts)
    {
        var any = false;
        LibraryException? refused = null;
        Locked(() =>
        {
            foreach (var s in shortcuts)
            {
                // One shortcut that can't be written (locked, or from a newer version) doesn't cost the others their change.
                try { SaveLocked(s); any = true; }
                catch (LibraryException ex) { refused ??= ex; }
            }
        });
        if (any) RaiseChanged(LibraryChange.Shortcuts);
        if (refused is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refused);
    }

    /// <summary>Validates and persists; the caller holds <see cref="Gate"/>.</summary>
    private protected void SaveLocked(Shortcut shortcut)
    {
        CheckVersion(shortcut);
        CheckCanPersist(shortcut);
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
        var deleted = false;
        Locked(() =>
        {
            if (!ShortcutMap.Remove(id, out var old)) return;
            Deleting = old;
            try { PersistShortcutDeleted(id); deleted = true; }
            catch { ShortcutMap[id] = old; throw; }
            finally { Deleting = null; }
        });
        if (deleted) RaiseChanged(LibraryChange.Shortcuts);
    }

    /// <summary>The shortcut being deleted, as it was in memory (its file may be damaged by now).</summary>
    private protected Shortcut? Deleting;

    public void SaveFolder(ShortcutFolder folder)
    {
        var copy = AutomationPortalJson.Clone(folder);
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Folders, copy.Id);
            Put(copy);
        });
        RaiseChanged(LibraryChange.Folders);
    }

    public ReplacedItem<ShortcutFolder>? SaveFolder(ShortcutFolder folder, ShortcutFolder basedOn, bool keepOther)
    {
        var copy = AutomationPortalJson.Clone(folder);
        ReplacedItem<ShortcutFolder>? replaced = null;
        string? message = null;
        Locked(() =>
        {
            replaced = Compare(LibraryChange.Folders, copy.Id, copy.Name, basedOn, keepOther, () => FolderList.Find(f => f.Id == copy.Id), out message);
            Put(copy);
        });
        Tell(message);
        RaiseChanged(LibraryChange.Folders);
        return replaced;
    }

    private void Put(ShortcutFolder copy)
    {
        var before = FolderList;
        FolderList = With(before, copy, f => f.Id == copy.Id);
        try { PersistFolders(); } catch { FolderList = before; throw; }
    }

    public void DeleteFolder(Guid id)
    {
        var deleted = false;
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Folders, id);
            if (!FolderList.Any(f => f.Id == id)) return;
            foreach (var s in ShortcutMap.Values.Where(s => s.FolderId == id).ToList()) CheckCanPersist(s);
            var before = FolderList;
            FolderList = before.Where(f => f.Id != id).ToList();
            try { PersistFolders(); } catch { FolderList = before; throw; }
            deleted = true;
            var moved = ShortcutMap.Values.Where(s => s.FolderId == id).ToList();
            foreach (var s in moved) s.FolderId = null;
            foreach (var s in moved) PersistShortcut(s);
        });
        if (deleted) RaiseChanged(LibraryChange.Folders | LibraryChange.Shortcuts);
    }

    public void SaveAutomation(Automation automation)
    {
        var copy = automation.Clone();
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Automations, copy.Id);
            Put(copy);
        });
        RaiseChanged(LibraryChange.Automations);
    }

    public ReplacedItem<Automation>? SaveAutomation(Automation automation, Automation basedOn, bool keepOther)
    {
        var copy = automation.Clone();
        ReplacedItem<Automation>? replaced = null;
        string? message = null;
        Locked(() =>
        {
            replaced = Compare(LibraryChange.Automations, copy.Id, "automations.json", basedOn, keepOther, () => AutomationList.Find(a => a.Id == copy.Id), out message);
            // Whether it is on isn't part of the edit: one that was switched off meanwhile stays off.
            if (replaced is { } r) { copy.Enabled = r.Other.Enabled; copy.PausedReason = r.Other.PausedReason; }
            Put(copy);
        });
        Tell(message);
        RaiseChanged(LibraryChange.Automations);
        return replaced;
    }

    private void Put(Automation copy)
    {
        var before = AutomationList;
        AutomationList = With(before, copy, a => a.Id == copy.Id);
        try { PersistAutomations(); } catch { AutomationList = before; throw; }
    }

    public void DeleteAutomation(Guid id)
    {
        var deleted = false;
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Automations, id);
            var before = AutomationList;
            if (!before.Any(a => a.Id == id)) return;
            AutomationList = before.Where(a => a.Id != id).ToList();
            try { PersistAutomations(); } catch { AutomationList = before; throw; }
            deleted = true;
        });
        if (deleted) RaiseChanged(LibraryChange.Automations);
    }

    public void SaveSnippet(Snippet snippet)
    {
        var copy = snippet.Clone();
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Snippets, copy.Id);
            Put(copy);
        });
        RaiseChanged(LibraryChange.Snippets);
    }

    public ReplacedItem<Snippet>? SaveSnippet(Snippet snippet, Snippet basedOn, bool keepOther)
    {
        var copy = snippet.Clone();
        ReplacedItem<Snippet>? replaced = null;
        string? message = null;
        Locked(() =>
        {
            replaced = Compare(LibraryChange.Snippets, copy.Id, copy.Abbreviation, basedOn, keepOther, () => SnippetList.Find(s => s.Id == copy.Id), out message);
            if (replaced is { } r) copy.Enabled = r.Other.Enabled;   // as with automations
            Put(copy);
        });
        Tell(message);
        RaiseChanged(LibraryChange.Snippets);
        return replaced;
    }

    private void Put(Snippet copy)
    {
        var before = SnippetList;
        SnippetList = With(before, copy, s => s.Id == copy.Id);
        try { PersistSnippets(); } catch { SnippetList = before; throw; }
    }

    public void DeleteSnippet(Guid id)
    {
        var deleted = false;
        Locked(() =>
        {
            PrepareListChange(LibraryChange.Snippets, id);
            var before = SnippetList;
            if (!before.Any(s => s.Id == id)) return;
            SnippetList = before.Where(s => s.Id != id).ToList();
            try { PersistSnippets(); } catch { SnippetList = before; throw; }
            deleted = true;
        });
        if (deleted) RaiseChanged(LibraryChange.Snippets);
    }

    /// <summary>A new list with the item in its place, or at the end when it is new.</summary>
    private static List<T> With<T>(List<T> list, T item, Predicate<T> same)
    {
        var next = list.ToList();
        var i = next.FindIndex(same);
        if (i >= 0) next[i] = item; else next.Add(item);
        return next;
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
