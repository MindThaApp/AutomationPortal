using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Sequences in which a whole list, a good backup or somebody else's change could be written over, one harmless-looking step at a time.</summary>
public sealed class StoreOverwriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "over-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static Shortcut Make(string name) { var b = new ShortcutBuilder(name); b.Add("flow.nothing"); return b.Build(); }
    private JsonShortcutLibrary Library() => new(Paths, null, watch: false);
    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);

    private static byte[] Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return File.ReadAllBytes(file);
    }

    private string ListFile(string name) => Path.Combine(Paths.LibraryFolder, name);
    public static TheoryData<string> Lists => new() { "folders.json", "automations.json", "snippets.json" };

    /// <summary>Adds an item (or changes the one with the id) and returns its id.</summary>
    private static Guid Change(JsonShortcutLibrary lib, string name, Guid? id = null, string text = "new")
    {
        var item = id ?? Guid.NewGuid();
        switch (name)
        {
            case "folders.json": lib.SaveFolder(new ShortcutFolder { Id = item, Name = text }); break;
            case "automations.json": lib.SaveAutomation(new Automation { Id = item, Trigger = new TriggerInstance { TriggerId = text }, CreatedAt = default }); break;
            default: lib.SaveSnippet(new Snippet { Id = item, Abbreviation = ";" + item.ToString("N")[..6], Text = text }); break;
        }
        return item;
    }

    private static List<Guid> Ids(JsonShortcutLibrary lib, string name) => name switch
    {
        "folders.json" => lib.Folders.Select(f => f.Id).ToList(),
        "automations.json" => lib.Automations.Select(a => a.Id).ToList(),
        _ => lib.Snippets.Select(s => s.Id).ToList(),
    };

    private static void AssertKept(string file, byte[] good) =>
        Assert.Contains(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".*"), f => !f.EndsWith(".bak") && File.ReadAllBytes(f).SequenceEqual(good));

    // ---- the last good backup outlives any number of saves after the damage ----------------------

    [Theory, MemberData(nameof(Lists))]
    public void Last_good_backup_of_a_damaged_list_survives_three_saves(string name)
    {
        var good = Put(ListFile(name) + ".bak", "[ { \"id\": \"" + Guid.NewGuid() + "\" }, { \"id\": \"" + Guid.NewGuid() + "\" } ]");
        Put(ListFile(name), new string('\0', 40));
        using var lib = Library();
        for (var i = 0; i < 4; i++) Change(lib, name);
        AssertKept(ListFile(name), good);
        Assert.Equal(4, Ids(lib, name).Count);
    }

    [Fact]
    public void Last_good_backup_of_damaged_saved_values_reminders_and_settings_survives_three_saves()
    {
        var values = Put(Paths.SavedValuesFile + ".bak", "{ \"n\": [ { \"kind\": \"Number\", \"v\": 57 } ] }");
        var reminders = Put(Paths.RemindersFile + ".bak", "[ { \"id\": \"" + Guid.NewGuid() + "\", \"title\": \"good\" } ]");
        var settings = Put(Paths.SettingsFile + ".bak", "{ \"settingsVersion\": " + AppSettings.CurrentVersion + ", \"libraryFolder\": \"X\" }");
        foreach (var f in new[] { Paths.SavedValuesFile, Paths.RemindersFile, Paths.SettingsFile }) Put(f, "{ \"half");

        var kv = new JsonKeyValueStore(Paths);
        using var store = new ReminderStore(Paths);
        var set = new JsonSettingsStore(Paths);
        for (var i = 0; i < 4; i++)
        {
            kv.Set("k" + i, ContentValue.Number(i));
            store.Schedule(new Reminder { Title = "r" + i, When = DateTimeOffset.Now.AddHours(1 + i) });
            set.Update(s => s.QuickRunHotkey = "Ctrl+" + i);
        }
        AssertKept(Paths.SavedValuesFile, values);
        AssertKept(Paths.RemindersFile, reminders);
        AssertKept(Paths.SettingsFile, settings);
    }

    // ---- the library folder goes away and comes back ---------------------------------------------

    [Theory, MemberData(nameof(Lists))]
    public void Library_folder_that_goes_away_keeps_everything_and_refuses_saves(string name)
    {
        using var lib = Library();
        var s = Make("Kept");
        lib.Save(s);
        var ids = new[] { Change(lib, name), Change(lib, name), Change(lib, name) };
        var away = Paths.LibraryFolder + "-away";
        Directory.Move(Paths.LibraryFolder, away);

        Assert.Throws<LibraryException>(() => Change(lib, name));   // before anything noticed
        lib.Reload();
        Assert.Equal(ids.Order(), Ids(lib, name).Order());
        Assert.NotNull(lib.GetById(s.Id));
        Assert.Throws<LibraryException>(() => Change(lib, name));
        Assert.Throws<LibraryException>(() => lib.Save(Make("New")));
        Assert.Throws<LibraryException>(() => lib.Delete(s.Id));
        Assert.False(Directory.Exists(Paths.LibraryFolder));   // no nearly empty library in its place

        Directory.Move(away, Paths.LibraryFolder);
        var added = Change(lib, name);
        using var fresh = Library();
        Assert.Equal(ids.Append(added).Order(), Ids(fresh, name).Order());
        Assert.NotNull(fresh.GetById(s.Id));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_file_missing_for_a_moment_does_not_empty_the_list(string name)
    {
        using var lib = Library();
        var ids = new[] { Change(lib, name), Change(lib, name) };
        File.Delete(ListFile(name));   // a sync client replacing it by delete, then create
        lib.Reload();
        Assert.Equal(ids.Order(), Ids(lib, name).Order());
        var added = Change(lib, name);
        using var fresh = Library();
        Assert.Equal(ids.Append(added).Order(), Ids(fresh, name).Order());
    }

    [Fact]
    public void List_files_that_were_never_there_are_empty()
    {
        using var lib = Library();
        lib.Reload();
        Assert.Empty(lib.Folders); Assert.Empty(lib.Automations); Assert.Empty(lib.Snippets);
        Change(lib, "folders.json");
        Assert.Single(lib.Folders);
    }

    // ---- two PCs, or the app and the command line -------------------------------------------------

    [Theory, MemberData(nameof(Lists))]
    public void Items_added_elsewhere_are_kept_by_the_next_save_here(string name)
    {
        using var here = Library();
        var mine = Change(here, name);
        using var there = Library();
        var theirs = Change(there, name);
        var changes = new List<LibraryChange>();
        here.Changed += (_, e) => { if (e.External) changes.Add(e.What); };
        var added = Change(here, name);   // not reloaded in between
        Assert.Equal(new[] { mine, theirs, added }.Order(), Ids(here, name).Order());
        Assert.NotEmpty(changes);
        using var fresh = Library();
        Assert.Equal(new[] { mine, theirs, added }.Order(), Ids(fresh, name).Order());
    }

    [Theory, MemberData(nameof(Lists))]
    public void Same_item_changed_elsewhere_is_shown_not_written_over(string name)
    {
        using var here = Library();
        var id = Change(here, name, text: "first");
        using var there = Library();
        Change(there, name, id, "theirs");
        var file = File.ReadAllBytes(ListFile(name));

        Assert.Throws<LibraryException>(() => Change(here, name, id, "mine"));
        Assert.Equal(file, File.ReadAllBytes(ListFile(name)));
        Assert.Contains("theirs", AutomationPortalJson.Serialize(new { here.Folders, here.Automations, here.Snippets }));

        Change(here, name, id, "mine");   // having seen it, the person may still decide
        Assert.Contains("mine", File.ReadAllText(ListFile(name)));
    }

    [Fact]
    public void Shortcut_changed_elsewhere_is_shown_first_and_kept_in_the_history_when_replaced()
    {
        using var here = Library();
        var s = Make("One");
        here.Save(s);
        s.Actions.Add(ActionInstance.Create("flow.nothing"));
        here.Save(s);   // starts the merge window of the history
        using (var there = Library())
        {
            var theirs = there.GetById(s.Id)!.Clone();
            theirs.Name = "Theirs";
            there.Save(theirs);
        }
        var file = File.ReadAllBytes(Paths.ShortcutFile(s.Id));

        s.Name = "Mine";
        Assert.Throws<LibraryException>(() => here.Save(s));
        Assert.Equal(file, File.ReadAllBytes(Paths.ShortcutFile(s.Id)));
        Assert.Equal("Theirs", here.GetById(s.Id)!.Name);

        here.Save(s);
        Assert.Equal("Mine", here.GetById(s.Id)!.Name);
        Assert.Contains(here.Versions.List(s.Id), v => v.Name == "Theirs");
    }

    [Fact]
    public void Settings_saved_by_a_second_copy_are_kept_by_the_next_change_here()
    {
        var here = new JsonSettingsStore(Paths);
        here.Update(s => s.QuickRunHotkey = "Ctrl+1");
        new JsonSettingsStore(Paths).Update(s => s.LibraryFolder = @"D:\Theirs");
        here.Update(s => s.Theme = ThemeSetting.Dark);
        var fresh = new JsonSettingsStore(Paths).Current;
        Assert.Equal(@"D:\Theirs", fresh.LibraryFolder);
        Assert.Equal(ThemeSetting.Dark, fresh.Theme);
        Assert.Equal("Ctrl+1", fresh.QuickRunHotkey);
    }

    [Fact]
    public void Reminders_added_by_a_second_copy_are_kept_by_the_next_change_here()
    {
        using var here = new ReminderStore(Paths);
        here.Schedule(new Reminder { Title = "a", When = DateTimeOffset.Now.AddHours(1) });
        using (var there = new ReminderStore(Paths)) there.Schedule(new Reminder { Title = "b", When = DateTimeOffset.Now.AddHours(2) });
        here.Schedule(new Reminder { Title = "c", When = DateTimeOffset.Now.AddHours(3) });
        using var fresh = new ReminderStore(Paths);
        Assert.Equal(new[] { "a", "b", "c" }, fresh.List().Select(r => r.Title));
    }

    [Fact]
    public void Reminder_shown_while_the_file_was_locked_is_not_shown_again()
    {
        using var store = new ReminderStore(Paths);
        var fired = 0;
        store.Due += (_, _) => Interlocked.Increment(ref fired);
        store.Start();
        store.Schedule(new Reminder { Title = "one", When = DateTimeOffset.Now.AddMilliseconds(200) });
        using (Lock(Paths.RemindersFile)) Thread.Sleep(1500);
        store.Schedule(new Reminder { Title = "later", When = DateTimeOffset.Now.AddHours(1) });
        Thread.Sleep(300);
        Assert.Equal(1, fired);
        Assert.Equal("later", Assert.Single(store.List()).Title);
        using var fresh = new ReminderStore(Paths);
        Assert.Equal("later", Assert.Single(fresh.List()).Title);
    }

    // ---- "couldn't read" is not "nothing there" ----------------------------------------------------

    [Fact]
    public async Task Counter_does_not_start_again_when_the_saved_values_are_locked()
    {
        new JsonKeyValueStore(Paths).Set("count", ContentValue.Number(57));
        using var host = new TestHost();
        JsonKeyValueStore kv;
        using (Lock(Paths.SavedValuesFile))
        {
            kv = new JsonKeyValueStore(Paths);
            host.Services.KeyValues = kv;
            Assert.Throws<LibraryException>(() => kv.Get("count"));
            Assert.Throws<LibraryException>(() => kv.Keys);
            await Assert.ThrowsAsync<ActionException>(() => ActionTestHarness.RunAsync(host, new AutomationPortal.Core.Actions.LoadValueAction(), ("key", ParamValue.Text("count")), ("fallback", ParamValue.Text("0"))));
        }
        Assert.Equal("57", kv.Get("count")!.AsText());
        Assert.Null(kv.Get("never saved"));
    }

    [Fact]
    public void Saved_value_is_read_as_another_copy_left_it()
    {
        var app = new JsonKeyValueStore(Paths);
        app.Set("count", ContentValue.Number(5));
        new JsonKeyValueStore(Paths).Set("count", ContentValue.Number(8));
        Assert.Equal("8", app.Get("count")!.AsText());
    }

    [Fact]
    public void Launch_key_is_not_replaced_while_the_saved_keys_are_locked()
    {
        var id = Guid.NewGuid();
        var token = new LaunchTokens(new DpapiSecretStore(Paths)).For(id, "desktop");
        var original = File.ReadAllBytes(Paths.SecretsFile);
        var again = new LaunchTokens(new DpapiSecretStore(Paths));
        using (Lock(Paths.SecretsFile)) Assert.Throws<LibraryException>(() => again.For(id, "desktop"));
        Assert.Equal(token, again.For(id, "desktop"));
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
    }

    [Fact]
    public void Launch_key_is_not_made_when_the_lock_ends_between_reading_and_saving()
    {
        var token = new LaunchTokens(new DpapiSecretStore(Paths)).For(Guid.Empty, "desktop");
        var flaky = new FailsOnce(new DpapiSecretStore(Paths));
        var tokens = new LaunchTokens(flaky);
        Assert.Throws<LibraryException>(() => tokens.For(Guid.Empty, "desktop"));
        Assert.Equal(0, flaky.Sets);
        Assert.Equal(token, tokens.For(Guid.Empty, "desktop"));
    }

    private sealed class FailsOnce(ISecretStore inner) : ISecretStore
    {
        private bool _failed;
        public int Sets;
        public string? Get(string name) { if (_failed) return inner.Get(name); _failed = true; throw new LibraryException("locked"); }
        public void Set(string name, string value) { Sets++; inner.Set(name, value); }
        public void Remove(string name) => inner.Remove(name);
    }

    // ---- what a newer version's file means here ---------------------------------------------------

    [Fact]
    public async Task Newer_shortcut_that_was_not_run_leaves_a_line_in_the_history()
    {
        using var host = new TestHost();
        var s = Make("Newer"); s.SchemaVersion = 2;
        await host.Runner.RunAsync(s, ContentValue.Empty, new RunOptions { Source = RunSource.Reminder });
        var line = Assert.Single(host.History.Query());
        Assert.Equal(RunStatus.Failed, line.Status);
        Assert.Equal("Newer", line.ShortcutName);
        Assert.Contains("newer version", line.ErrorMessage);
        Assert.NotEqual("", line.RunId);
        await host.Runner.RunAsync(s, ContentValue.Empty, new RunOptions { Source = RunSource.Nested, Depth = 1 });
        Assert.Single(host.History.Query());   // the run around it has the line
    }

    [Fact]
    public void Paused_automations_and_waiting_reminders_are_said_once()
    {
        Put(Paths.AutomationsFile, "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2 } ]");
        Put(Paths.RemindersFile, "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2, \"when\": \"2020-01-01T00:00:00Z\" }, { \"id\": \"" + Guid.NewGuid() + "\", \"when\": \"2020-01-01T00:00:00Z\" } ]");
        var heard = new List<string>();
        void OnError(string m, Exception? ex) { lock (heard) heard.Add(m); }
        StoreDiagnostics.Error += OnError;
        try
        {
            using var lib = Library();
            lib.Reload(); lib.Reload();
            using var store = new ReminderStore(Paths);
            Assert.Empty(store.List());
        }
        finally { StoreDiagnostics.Error -= OnError; }
        lock (heard)
        {
            Assert.Single(heard, m => m.Contains("automations are paused"));
            Assert.Single(heard, m => m.Contains("Overdue reminders") && m.Contains(": 2."));
        }
    }

    [Fact]
    public void Settings_unknown_fields_are_kept()
    {
        Put(Paths.SettingsFile, "{ \"settingsVersion\": " + AppSettings.CurrentVersion + ", \"futureOption\": { \"kept\": true } }");
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.QuickRunHotkey = "Ctrl+1");
        Assert.True((bool?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Paths.SettingsFile))!["futureOption"]?["kept"]);
    }

    // ---- deleting a shortcut whose file was damaged -------------------------------------------------

    [Fact]
    public void Deleting_a_shortcut_whose_file_was_damaged_keeps_the_good_one_and_the_damaged_bytes()
    {
        using var lib = Library();
        var s = Make("Good");
        lib.Save(s);
        var damaged = Put(Paths.ShortcutFile(s.Id), "{ \"id\": \"" + s.Id + "\", \"na");
        lib.Reload();
        lib.Delete(s.Id);
        Assert.False(File.Exists(Paths.ShortcutFile(s.Id)));
        AssertKept(Paths.ShortcutFile(s.Id), damaged);
        var back = lib.Restore(Assert.Single(lib.RecentlyDeleted.List()));
        Assert.Equal("Good", back.Shortcut.Name);
        Assert.Equal(s.Id, back.Shortcut.Id);
        Assert.Single(back.Shortcut.Actions);
    }
}
