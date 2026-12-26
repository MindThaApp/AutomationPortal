using System.Text.Json.Nodes;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>
/// The library's files (one per shortcut, folders.json, automations.json, snippets.json) in every state they can be found in: locked,
/// damaged, saved by a newer version, or holding fields this version doesn't know. A file this version can't fully read is never
/// written over.
/// </summary>
public sealed class LibraryFileStateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "lib-" + Guid.NewGuid().ToString("N")[..8]);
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

    private static string[] Copies(string file) => Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".corrupt-*");

    private static string NewerShortcut(Guid id, string name, Guid? folder = null) =>
        "{ \"id\": \"" + id + "\", \"name\": \"" + name + "\", \"schemaVersion\": 2, " + (folder is { } f ? "\"folderId\": \"" + f + "\", " : "") +
        "\"futureThing\": { \"kept\": true }, \"actions\": [ { \"uid\": \"u1\", \"actionId\": \"flow.nothing\", \"futureStep\": 7 } ] }";

    // ---- shortcuts --------------------------------------------------------------------------

    [Fact]
    public void Shortcut_from_a_newer_version_is_listed_but_no_change_reaches_its_file()
    {
        var id = Guid.NewGuid();
        using var lib = Library();
        var folder = new ShortcutFolder { Name = "Work" };
        lib.SaveFolder(folder);
        var mine = Make("Mine"); mine.FolderId = folder.Id;
        lib.Save(mine);
        var file = Paths.ShortcutFile(id);
        var original = Put(file, NewerShortcut(id, "Newer", folder.Id));
        lib.Reload();

        var s = lib.GetById(id);
        Assert.NotNull(s);
        Assert.Equal("Newer", s!.Name);
        Assert.Contains(lib.LoadErrors, e => e.Contains("newer version", StringComparison.OrdinalIgnoreCase));

        var renamed = s.Clone(); renamed.Name = "Renamed";
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => lib.Save(renamed)).Message);
        Assert.Throws<LibraryException>(() => lib.Delete(id));
        Assert.Throws<LibraryException>(() => lib.DeleteFolder(folder.Id));
        Assert.Throws<LibraryException>(() => lib.Export(id));
        Assert.Throws<LibraryException>(() => lib.Import(s));

        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal("Newer", lib.GetById(id)!.Name);
        // The folder that couldn't be deleted is whole: still there, with everything still in it.
        Assert.Single(lib.Folders);
        Assert.Equal(folder.Id, lib.GetById(mine.Id)!.FolderId);
        Assert.Equal(folder.Id, lib.GetById(id)!.FolderId);
    }

    [Fact]
    public void Reordering_with_a_newer_shortcut_in_the_list_still_saves_the_others()
    {
        var id = Guid.NewGuid();
        using var lib = Library();
        var a = Make("A"); var b = Make("B");
        lib.Save(a); lib.Save(b);
        var original = Put(Paths.ShortcutFile(id), NewerShortcut(id, "Newer"));
        lib.Reload();
        var order = new[] { lib.GetById(id)!.Clone(), lib.GetById(a.Id)!.Clone(), lib.GetById(b.Id)!.Clone() };
        for (var i = 0; i < order.Length; i++) order[i].SortOrder = 10 + i;

        Assert.Throws<LibraryException>(() => lib.SaveMany(order));

        Assert.Equal(11, lib.GetById(a.Id)!.SortOrder);
        Assert.Equal(12, lib.GetById(b.Id)!.SortOrder);
        Assert.Equal(original, File.ReadAllBytes(Paths.ShortcutFile(id)));
    }

    [Fact]
    public void Newer_shortcut_with_a_step_this_version_cant_parse_is_still_listed_by_name()
    {
        var id = Guid.NewGuid();
        var file = Paths.ShortcutFile(id);
        var original = Put(file, "{ \"id\": \"" + id + "\", \"name\": \"Newer\", \"schemaVersion\": 3, \"actions\": [ { \"actionId\": \"x\", \"parameters\": { \"p\": { \"t\": \"hologram\" } } } ] }");
        using var lib = Library();
        Assert.Equal("Newer", lib.GetById(id)?.Name);
        var copy = lib.GetById(id)!.Clone(); copy.Pinned = true;
        Assert.Throws<LibraryException>(() => lib.Save(copy));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Empty(Copies(file));
    }

    [Fact]
    public async Task Newer_shortcut_is_not_run()
    {
        using var host = new TestHost();
        var s = Make("Newer"); s.SchemaVersion = 2;
        var result = await host.Runner.RunAsync(s, ContentValue.Empty);
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("newer version", result.ErrorMessage);
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => ShortcutPackage.Parse(ShortcutPackage.Serialize(s))).Message);
    }

    [Fact]
    public void Shortcut_that_becomes_newer_after_it_was_loaded_is_not_written_over()
    {
        using var lib = Library();
        var s = Make("Synced");
        lib.Save(s);
        // Another PC's newer version arrives through a sync folder; this copy of the library hasn't reloaded yet.
        var original = Put(Paths.ShortcutFile(s.Id), NewerShortcut(s.Id, "Synced"));
        s.Name = "Local edit";
        Assert.Throws<LibraryException>(() => lib.Save(s));
        Assert.Throws<LibraryException>(() => lib.Delete(s.Id));
        Assert.Equal(original, File.ReadAllBytes(Paths.ShortcutFile(s.Id)));
        Assert.Equal("Synced", lib.GetById(s.Id)!.Name);
    }

    [Fact]
    public void Newer_shortcut_under_another_file_name_is_not_shadowed_by_a_save()
    {
        var id = Guid.NewGuid();
        var other = Path.Combine(Paths.ShortcutsFolder, id + "-PC2.json");
        var original = Put(other, NewerShortcut(id, "Newer"));
        using var lib = Library();
        var copy = lib.GetById(id)!.Clone(); copy.Name = "Mine"; copy.SchemaVersion = 1;
        Assert.Throws<LibraryException>(() => lib.Save(copy));
        Assert.False(File.Exists(Paths.ShortcutFile(id)));
        Assert.Equal(original, File.ReadAllBytes(other));
    }

    [Fact]
    public void Shortcut_unknown_fields_are_kept_at_every_level()
    {
        var id = Guid.NewGuid();
        Put(Paths.ShortcutFile(id), """
            { "id": "ID", "name": "A", "schemaVersion": 1, "futureTop": { "kept": [1, 2] },
              "importQuestions": [ { "actionUid": "u1", "parameterKey": "p", "question": "Q", "futureQuestion": 1 } ],
              "actions": [ { "uid": "u1", "actionId": "flow.nothing", "futureStep": null,
                "onError": { "mode": "stop", "futurePolicy": "x" }, "flow": { "groupId": "g", "role": "start", "futureFlow": 2 },
                "parameters": { "p": { "t": "num", "v": 5, "futureUnit": "cm" },
                                "q": { "t": "var", "ref": { "kind": "named", "name": "n", "futureRef": 3 } } } } ] }
            """.Replace("ID", id.ToString()));
        using var lib = Library();
        var s = lib.GetById(id)!.Clone();
        s.Name = "Renamed";
        lib.Save(s);

        var o = JsonNode.Parse(File.ReadAllText(Paths.ShortcutFile(id)))!;
        Assert.Equal("Renamed", (string?)o["name"]);
        Assert.Equal(2, (int?)o["futureTop"]?["kept"]?[1]);
        Assert.Equal(1, (int?)o["importQuestions"]![0]!["futureQuestion"]);
        var step = o["actions"]![0]!.AsObject();
        Assert.True(step.ContainsKey("futureStep"));
        Assert.Equal("x", (string?)step["onError"]!["futurePolicy"]);
        Assert.Equal(2, (int?)step["flow"]!["futureFlow"]);
        Assert.Equal("cm", (string?)step["parameters"]!["p"]!["futureUnit"]);
        Assert.Equal(3, (int?)step["parameters"]!["q"]!["ref"]!["futureRef"]);
    }

    [Fact]
    public void Shortcut_locked_when_the_app_starts_is_never_written()
    {
        var s = Make("Locked");
        using (var first = Library()) first.Save(s);
        var original = File.ReadAllBytes(Paths.ShortcutFile(s.Id));
        using (Lock(Paths.ShortcutFile(s.Id)))
        {
            using var lib = Library();
            Assert.NotEmpty(lib.LoadErrors);
            Assert.Throws<LibraryException>(() => lib.Save(s));
        }
        Assert.Equal(original, File.ReadAllBytes(Paths.ShortcutFile(s.Id)));
    }

    [Fact]
    public void Damaged_shortcut_is_copied_aside_before_a_save_replaces_it()
    {
        using var lib = Library();
        var s = Make("Edited");
        lib.Save(s);
        var damaged = Put(Paths.ShortcutFile(s.Id), "{ \"id\": \"" + s.Id + "\", \"name\": \"half a fi");
        lib.Reload();
        s.Name = "Edited again";
        lib.Save(s);
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(Paths.ShortcutFile(s.Id)))));
        lib.Reload();
        Assert.Equal("Edited again", Assert.Single(lib.All).Name);
    }

    [Fact]
    public void Value_in_an_unexpected_form_counts_as_damaged_and_never_stops_the_app()
    {
        var good = Make("Good");
        using (var first = Library()) first.Save(good);
        var id = Guid.NewGuid();
        var original = Put(Paths.ShortcutFile(id), "{ \"id\": \"" + id + "\", \"name\": \"Bad\", \"actions\": [ { \"actionId\": \"x\", \"parameters\": { \"p\": { \"t\": \"num\" } } } ] }");
        using var lib = Library();
        Assert.Single(lib.All);
        Assert.NotEmpty(lib.LoadErrors);
        Assert.Equal(original, File.ReadAllBytes(Paths.ShortcutFile(id)));
    }

    [Fact]
    public void Versions_of_a_shortcut_whose_file_cant_be_read_are_not_purged()
    {
        var s = Make("Back again");
        using (var first = Library())
        {
            first.Save(s);
            s.Actions.Add(ActionInstance.Create("flow.nothing"));
            first.Save(s);
            first.Versions.MarkRemoved(s.Id, DateTimeOffset.Now);   // as if it had been removed for good, then put back by a sync
        }
        using (Lock(Paths.ShortcutFile(s.Id)))
        {
            using var lib = Library();
            Assert.Null(lib.GetById(s.Id));
            var now = DateTimeOffset.Now;
            lib.Versions.Purge(now);
            Assert.Equal(0, lib.Versions.Purge(now.AddHours(30)));
            Assert.NotEmpty(lib.Versions.List(s.Id));
        }
    }

    // ---- folders.json, automations.json, snippets.json ---------------------------------------

    private string ListFile(string name) => Path.Combine(Paths.LibraryFolder, name);

    private static void Change(JsonShortcutLibrary lib, string name)
    {
        switch (name)
        {
            case "folders.json": lib.SaveFolder(new ShortcutFolder { Name = "New" }); break;
            case "automations.json": lib.SaveAutomation(new Automation { Trigger = new TriggerInstance { TriggerId = "time.daily" } }); break;
            default: lib.SaveSnippet(new Snippet { Abbreviation = ";new", Text = "new" }); break;
        }
    }

    private static int Count(JsonShortcutLibrary lib, string name) =>
        name switch { "folders.json" => lib.Folders.Count, "automations.json" => lib.Automations.Count, _ => lib.Snippets.Count };

    public static TheoryData<string> Lists => new() { "folders.json", "automations.json", "snippets.json" };

    [Theory]
    [InlineData("folders.json", true)]
    [InlineData("automations.json", true)]
    [InlineData("snippets.json", true)]
    [InlineData("folders.json", false)]
    [InlineData("automations.json", false)]
    [InlineData("snippets.json", false)]
    public void List_from_a_newer_version_is_never_written(string name, bool versionOnItems)
    {
        var item = "{ \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2, \"future\": 1 }";
        var original = Put(ListFile(name), versionOnItems ? "[ " + item + " ]" : "{ \"schemaVersion\": 2, \"items\": [ " + item + " ] }");
        using var lib = Library();
        var shown = versionOnItems ? 1 : 0;
        Assert.Equal(shown, Count(lib, name));
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => Change(lib, name)).Message);
        lib.Reload();
        Assert.Throws<LibraryException>(() => Change(lib, name));
        Assert.Equal(shown, Count(lib, name));
        Assert.Equal(original, File.ReadAllBytes(ListFile(name)));
        Assert.Empty(Copies(ListFile(name)));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_that_becomes_newer_after_it_was_loaded_is_not_written_over(string name)
    {
        using var lib = Library();
        Change(lib, name);
        var original = Put(ListFile(name), "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2 } ]");
        Assert.Throws<LibraryException>(() => Change(lib, name));
        Assert.Equal(1, Count(lib, name));
        Assert.Equal(original, File.ReadAllBytes(ListFile(name)));
    }

    [Theory, MemberData(nameof(Lists))]
    public void Items_read_from_a_newer_list_are_not_written_even_after_that_file_is_damaged(string name)
    {
        Put(ListFile(name), "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2, \"future\": 1 } ]");
        using var lib = Library();
        var damaged = Put(ListFile(name), "[ { \"id\"");
        lib.Reload();
        Assert.Throws<LibraryException>(() => Change(lib, name));
        Assert.Equal(damaged, File.ReadAllBytes(ListFile(name)));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_damaged_while_the_app_runs_keeps_what_is_loaded_and_a_copy(string name)
    {
        using var lib = Library();
        Change(lib, name);
        var damaged = Put(ListFile(name), "[ { \"id\"");
        lib.Reload();
        Assert.Equal(1, Count(lib, name));
        Change(lib, name);
        Assert.Equal(2, Count(lib, name));
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(ListFile(name)))));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_with_a_value_nobody_can_read_while_the_app_runs_is_copied_before_it_is_replaced(string name)
    {
        using var lib = Library();
        Change(lib, name);
        Change(lib, name);
        var good = File.ReadAllBytes(ListFile(name) + ".bak");
        var damaged = Put(ListFile(name), "[ { \"id\": { } } ]");   // whole JSON
        lib.Reload();
        lib.Reload();
        Assert.Equal(2, Count(lib, name));
        Change(lib, name);
        Change(lib, name);
        Assert.Equal(4, Count(lib, name));
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(ListFile(name)))));
        Assert.Contains(Directory.GetFiles(Path.GetDirectoryName(ListFile(name))!), f => File.ReadAllBytes(f).AsSpan().SequenceEqual(good));
    }

    [Fact]
    public void Automation_from_a_newer_version_does_not_run_here_and_says_why()
    {
        var original = Put(Paths.AutomationsFile, "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2, \"enabled\": true, \"trigger\": { \"triggerId\": \"time.daily\" }, \"onlyOnWeekends\": true } ]");
        using var lib = Library();
        var a = Assert.Single(lib.Automations);
        Assert.False(a.Enabled);
        Assert.Contains("newer version", a.PausedReason);
        Assert.Equal(original, File.ReadAllBytes(Paths.AutomationsFile));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_unknown_fields_are_kept(string name)
    {
        var id = Guid.NewGuid();
        Put(ListFile(name), "[ { \"id\": \"" + id + "\", \"future\": { \"kept\": true }, \"trigger\": { \"triggerId\": \"t\", \"futureTrigger\": 4 }, \"conditions\": [ { \"conditionId\": \"c\", \"futureCondition\": 5 } ] } ]");
        using var lib = Library();
        Change(lib, name);
        var items = JsonNode.Parse(File.ReadAllText(ListFile(name)))!.AsArray();
        Assert.Equal(2, items.Count);
        var first = items.Single(i => (string?)i!["id"] == id.ToString())!;
        Assert.True((bool?)first["future"]?["kept"]);
        if (name != "automations.json") return;
        Assert.Equal(4, (int?)first["trigger"]!["futureTrigger"]);
        Assert.Equal(5, (int?)first["conditions"]![0]!["futureCondition"]);
    }

    [Theory, MemberData(nameof(Lists))]
    public void Damaged_list_is_copied_aside_before_a_save_and_the_last_good_backup_stays(string name)
    {
        var good = Put(ListFile(name) + ".bak", "[ ]");
        var damaged = Put(ListFile(name), "[ { \"id\": ");
        using var lib = Library();
        Change(lib, name);
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(ListFile(name)))));
        Assert.Equal(good, File.ReadAllBytes(ListFile(name) + ".bak"));

        // Damaged a second time within the same second: the first copy is still there.
        var again = Put(ListFile(name), "[ { \"id\": 1, ");
        using var second = Library();
        Assert.Equal(2, Copies(ListFile(name)).Length);
        Assert.Contains(Copies(ListFile(name)), f => File.ReadAllBytes(f).SequenceEqual(damaged));
        Assert.Contains(Copies(ListFile(name)), f => File.ReadAllBytes(f).SequenceEqual(again));
    }

    [Theory, MemberData(nameof(Lists))]
    public void List_locked_when_the_app_starts_is_never_written(string name)
    {
        using (var first = Library()) Change(first, name);
        var original = File.ReadAllBytes(ListFile(name));
        using (Lock(ListFile(name)))
        {
            using var lib = Library();
            Assert.Throws<LibraryException>(() => Change(lib, name));
        }
        Assert.Equal(original, File.ReadAllBytes(ListFile(name)));
    }
}
