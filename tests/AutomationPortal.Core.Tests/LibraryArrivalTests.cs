using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>A library folder that is empty or fills up bit by bit, copies a sync app makes, settings that can't be read, and messages that say what is so.</summary>
public sealed class LibraryArrivalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "arr-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _heard = new();
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string File_(string name) => Path.Combine(Paths.LibraryFolder, name);

    public LibraryArrivalTests() => StoreDiagnostics.Error += OnError;
    public void Dispose()
    {
        StoreDiagnostics.Error -= OnError;
        try { foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(_root, true); } catch { }
    }

    private void OnError(string message, Exception? ex) { lock (_heard) _heard.Add(message); }
    private bool Heard(string text) { lock (_heard) return _heard.Any(m => m.Contains(text)); }

    private static Shortcut Make(string name) { var b = new ShortcutBuilder(name); b.Add("flow.nothing"); return b.Build(); }
    private JsonShortcutLibrary Library(AutomationPortalPaths? paths = null) => new(paths ?? Paths, null, watch: false);

    // ---- an empty folder isn't a library --------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Folder_without_a_library_in_it_is_not_taken_for_an_empty_library(bool halfFilled)
    {
        var chosen = Path.Combine(_root, "cloud", "MyLibrary");
        Directory.CreateDirectory(chosen);
        if (halfFilled) File.WriteAllText(Path.Combine(chosen, "folders.json"), "[]");
        using var lib = Library(Paths.WithLibrary(chosen));
        Assert.True(lib.IsLibraryMissing);
        Assert.Throws<LibraryException>(() => lib.SaveAutomation(new Automation { Trigger = new TriggerInstance { TriggerId = "time.daily" } }));
        Assert.Equal(halfFilled ? 1 : 0, Directory.GetFileSystemEntries(chosen).Length);

        // The sync app gets to it.
        Directory.CreateDirectory(Path.Combine(chosen, "shortcuts"));
        lib.Reload();
        Assert.False(lib.IsLibraryMissing);
        lib.Save(Make("A"));
    }

    [Fact]
    public void Folder_with_only_lists_opens_once_the_person_says_it_is_all_there()
    {
        using (var before = Library()) before.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "a" });
        Directory.Delete(Paths.ShortcutsFolder);
        Assert.True(AutomationPortalPaths.HoldsOnlyLists(Paths.LibraryFolder));
        using var lib = Library(Paths.WithLibrary(Paths.LibraryFolder));
        Assert.Equal(LibraryFolderState.NotInFolder, lib.FolderState);
        Assert.Empty(lib.Snippets);
        lib.CreateLibraryFolder();
        Assert.Equal(";a", Assert.Single(lib.Snippets).Abbreviation);
        Assert.False(AutomationPortalPaths.HoldsOnlyLists(Paths.LibraryFolder));

        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);
        Assert.False(AutomationPortalPaths.HoldsOnlyLists(empty));
        File.WriteAllText(Path.Combine(empty, "snippets.json"), "[]");
        Assert.False(AutomationPortalPaths.HoldsOnlyLists(empty));
        File.WriteAllText(Path.Combine(empty, "automations.json"), "[ours]");
        Assert.False(AutomationPortalPaths.HoldsOnlyLists(empty));
    }

    [Fact]
    public void Losing_only_the_shortcuts_folder_while_running_keeps_everything_and_makes_no_new_one()
    {
        using var lib = Library();
        lib.Save(Make("A"));
        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "a" });
        var away = Path.Combine(_root, "away");
        Directory.Move(Paths.ShortcutsFolder, away);
        lib.Reload();
        Assert.Equal("A", Assert.Single(lib.All).Name);
        Assert.Throws<LibraryException>(() => lib.Save(Make("B")));
        Assert.False(Directory.Exists(Paths.ShortcutsFolder));
        Directory.Move(away, Paths.ShortcutsFolder);
        lib.Reload();
        lib.Save(Make("B"));
        Assert.Equal(2, lib.All.Count);
        Assert.Empty(lib.RecentlyDeleted.List());
    }

    // ---- a folder that comes back bit by bit ----------------------------------------------------------

    /// <summary>A library with two shortcuts and two snippets here, whose folder went away; what comes back is older and has one snippet.</summary>
    private (JsonShortcutLibrary Lib, string Away, string OlderSnippets, Guid One, Guid Two) Pulled()
    {
        var lib = Library();
        var one = Make("One"); var two = Make("Two");
        lib.Save(one); lib.Save(two);
        lib.SaveSnippet(new Snippet { Abbreviation = ";old", Text = "old" });
        var older = File.ReadAllText(File_("snippets.json"));
        lib.SaveSnippet(new Snippet { Abbreviation = ";new", Text = "only here" });
        var away = Paths.LibraryFolder + "-away";
        Directory.Move(Paths.LibraryFolder, away);
        lib.Reload();
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        return (lib, away, older, one.Id, two.Id);
    }

    private void Arrive(string away, Guid id) => File.Copy(Path.Combine(away, "shortcuts", id.ToString("D") + ".json"), Paths.ShortcutFile(id));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void List_that_arrives_after_the_folder_came_back_replaces_nothing_without_a_copy(bool readByASave)
    {
        var (lib, away, older, one, two) = Pulled();
        using var _ = lib;
        Arrive(away, one); Arrive(away, two);
        lib.Reload();   // the list isn't there yet
        Assert.Equal(2, lib.Snippets.Count);
        File.WriteAllText(File_("snippets.json"), older);
        if (readByASave) lib.SaveSnippet(new Snippet { Abbreviation = ";third", Text = "third" }); else lib.Reload();
        Assert.Equal(readByASave ? 2 : 1, lib.Snippets.Count);
        var copy = Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.before-return-*"));
        Assert.Contains("only here", File.ReadAllText(copy));
        Assert.True(Heard(Path.GetFileName(copy)));
    }

    [Fact]
    public void Shortcuts_that_have_not_arrived_yet_stay_and_are_not_put_in_recently_deleted()
    {
        var (lib, away, _, one, two) = Pulled();
        using var _l = lib;
        Arrive(away, one);
        lib.Reload();
        Assert.Equal(2, lib.All.Count);
        Assert.Empty(lib.RecentlyDeleted.List());
        lib.Reload();
        Assert.NotNull(lib.GetById(two));
        Arrive(away, two);
        lib.Reload();
        Assert.Equal(2, lib.All.Count);
        Assert.Empty(lib.RecentlyDeleted.List());
        Assert.Empty(lib.Versions.List(two));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shortcut_that_never_arrives_goes_to_recently_deleted_once_the_folder_stopped_filling(bool listsThere)
    {
        var (lib, away, older, one, two) = Pulled();
        using var _ = lib;
        Assert.Equal(5 * 60_000, lib.ArrivalWaitMs);
        lib.ArrivalWaitMs = 500;
        Arrive(away, one);
        if (listsThere) File.WriteAllText(File_("snippets.json"), older);
        lib.Reload();
        Assert.NotNull(lib.GetById(two));
        Thread.Sleep(600);
        lib.Reload();
        // While a list is still missing too, it is given twice as long.
        Assert.Equal(listsThere, lib.GetById(two) is null);
        if (!listsThere) { Thread.Sleep(500); lib.Reload(); }
        Assert.Null(lib.GetById(two));
        var entry = Assert.Single(lib.RecentlyDeleted.List());
        Assert.True(Heard("\"Two\""));
        Assert.Equal(two, lib.Restore(entry).Shortcut.Id);
    }

    [Fact]
    public void Newer_shortcut_here_is_kept_when_an_older_one_arrives_late()
    {
        var (lib, away, _, one, two) = Pulled();
        using var _l = lib;
        Arrive(away, one);
        lib.Reload();
        var file = Path.Combine(away, "shortcuts", two.ToString("D") + ".json");
        File.WriteAllText(Paths.ShortcutFile(two), File.ReadAllText(file).Replace("\"Two\"", "\"Two before\""));
        lib.Reload();
        Assert.Equal("Two before", lib.GetById(two)!.Name);
        Assert.Contains(lib.Versions.List(two), v => v.Name == "Two");
    }

    [Fact]
    public void Shortcut_deleted_here_before_it_arrived_is_in_recently_deleted()
    {
        var (lib, away, _, one, two) = Pulled();
        using var _l = lib;
        Arrive(away, one);
        lib.Reload();
        lib.Delete(two);
        Assert.Equal("Two", Assert.Single(lib.RecentlyDeleted.List()).Name);
    }

    [Fact]
    public void Folder_whose_older_contents_would_replace_what_cant_be_kept_is_not_used_and_the_reason_is_said()
    {
        var (lib, away, _, one, two) = Pulled();
        using var _l = lib;
        Arrive(away, one);
        File.WriteAllText(Paths.ShortcutFile(two), File.ReadAllText(Path.Combine(away, "shortcuts", two.ToString("D") + ".json")).Replace("\"Two\"", "\"Two before\""));
        Assert.False(Directory.Exists(Paths.VersionsFolder));
        Directory.CreateDirectory(Paths.LocalRoot);
        File.WriteAllText(Paths.VersionsFolder, "in the way");
        lib.Reload();
        Assert.Equal(LibraryFolderState.CantKeep, lib.FolderState);
        Assert.Equal("Two", lib.GetById(two)!.Name);
        var why = Assert.Throws<LibraryException>(() => lib.Save(Make("B"))).Message;
        Assert.Equal(why, lib.WhyReadOnly(LibraryChange.Shortcuts));
        Assert.DoesNotContain("can't be found", why);
        Assert.True(Heard(why));
        File.Delete(Paths.VersionsFolder);
        lib.Reload();
        Assert.Equal(LibraryFolderState.Ready, lib.FolderState);
        Assert.Contains(lib.Versions.List(two), v => v.Name == "Two");
    }

    [Fact]
    public void Only_a_newer_last_run_makes_no_copy()
    {
        using var lib = Library();
        var a = new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } };
        lib.SaveAutomation(a);
        var older = File.ReadAllText(Paths.AutomationsFile);
        var ran = lib.Automations[0].Clone(); ran.LastRun = DateTimeOffset.Now;
        lib.SaveAutomation(ran);
        var away = Paths.LibraryFolder + "-away";
        Directory.Move(Paths.LibraryFolder, away);
        lib.Reload();
        Directory.Move(away, Paths.LibraryFolder);
        File.WriteAllText(Paths.AutomationsFile, older);
        lib.Reload();
        Assert.Null(Assert.Single(lib.Automations).LastRun);
        Assert.Empty(Directory.GetFiles(Paths.LibraryFolder, "automations.json.before-return-*"));
    }

    // ---- copies a sync app makes ------------------------------------------------------------------------

    [Theory]
    [InlineData("automations-LAPTOP-7QK2.json", true)]           // OneDrive
    [InlineData("automations-LAPTOP-7QK2-2.json", true)]
    [InlineData("automations (1).json", true)]                   // Google Drive
    [InlineData("snippets [Conflict].json", true)]
    [InlineData("folders (Sam's conflicted copy 2026-12-22).json", true)]   // Dropbox
    [InlineData("automations (In Konflikt stehende Kopie von PC 2026-12-22).json", true)]
    [InlineData("automations - Copy.json", false)]
    [InlineData("automations-backup.json", false)]
    [InlineData("automations (old).json", false)]
    [InlineData("notes (1).json", false)]
    public void Sync_apps_conflict_copy_is_told_and_left_alone(string name, bool told)
    {
        using var lib = Library();
        lib.SaveAutomation(new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } });
        File.WriteAllText(File_(name), "[]");
        lib.Reload(); lib.Reload();
        Assert.Equal(told, Heard("\"" + name + "\""));
        Assert.Equal("[]", File.ReadAllText(File_(name)));
        Assert.Single(lib.Automations);
        lock (_heard) Assert.True(_heard.Count(m => m.Contains(name)) <= 1);
    }

    [Fact]
    public void Conflict_copy_of_a_shortcut_is_told_too()
    {
        using var lib = Library();
        var s = Make("A");
        lib.Save(s);
        var name = s.Id.ToString("D") + "-LAPTOP-7QK2.json";
        File.Copy(Paths.ShortcutFile(s.Id), Path.Combine(Paths.ShortcutsFolder, name));
        lib.Reload();
        Assert.True(Heard("\"" + name + "\""));
        Assert.True(File.Exists(Path.Combine(Paths.ShortcutsFolder, name)));
        Assert.Single(lib.All);
    }

    // ---- settings that can't be read ---------------------------------------------------------------------

    [Theory]
    [InlineData("damaged")]
    [InlineData("newer")]
    [InlineData("locked")]
    public void Settings_that_cant_be_read_never_open_the_old_library(string what)
    {
        // The library was moved once: the old copy in the default folder still has its automations.
        using (var old = Library()) { old.Save(Make("Old")); old.SaveAutomation(new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } }); }
        var text = "{ \"settingsVersion\": 1, \"libraryFolder\": \"" + Path.Combine(_root, "moved").Replace("\\", "\\\\") + "\"";
        File.WriteAllText(Paths.SettingsFile, what switch { "damaged" => text, "newer" => text.Replace(": 1", ": 99") + "}", _ => text + "}" });
        using var block = what == "locked" ? new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var settings = new JsonSettingsStore(Paths);
        Assert.NotEqual(SettingsLoadProblem.None, settings.LoadProblem);
        var paths = Paths.ForSettings(settings.Current, ranBefore: true);
        using var lib = Library(paths);
        Assert.True(lib.IsLibraryMissing);
        Assert.Empty(lib.All); Assert.Empty(lib.Automations);
        lib.Reload();
        Assert.Empty(lib.Automations);
        Assert.Throws<LibraryException>(() => lib.Save(Make("New")));
        Assert.Contains("settings", lib.WhyReadOnly(LibraryChange.Shortcuts), StringComparison.OrdinalIgnoreCase);
        Assert.Throws<LibraryException>(() => LibraryBackup.Create(paths, Path.Combine(_root, "backup"), DateTime.Now));
    }

    [Fact]
    public void Damaged_settings_keep_asking_until_the_library_is_chosen()
    {
        var moved = Path.Combine(_root, "moved");
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.LibraryFolder = moved);
        store.Update(s => s.HideStartHere = true);   // the .bak has the folder now
        File.WriteAllText(Paths.SettingsFile, "{ \"libraryFolder\": ");
        store = new JsonSettingsStore(Paths);
        Assert.Equal(moved, store.Current.LibraryFolder);   // the best guess
        store.Update(s => s.HideStartHere = false);         // anything the app saves by itself
        store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, store.LoadProblem);
        var paths = Paths.ForSettings(store.Current, ranBefore: true);
        Assert.Equal(SettingsLoadProblem.Damaged, paths.SettingsProblem);
        using (var lib = Library(paths)) Assert.Equal(LibraryFolderState.SettingsUnreadable, lib.FolderState);

        store.Update(s => s.LibraryUnknown = SettingsLoadProblem.None);
        Assert.DoesNotContain("libraryUnknown", File.ReadAllText(Paths.SettingsFile), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SettingsLoadProblem.None, Paths.ForSettings(new JsonSettingsStore(Paths).Current, true).SettingsProblem);
    }

    /// <summary>settings.json (with a .bak that has a moved library), and an old library with an automation in the default folder.</summary>
    private string MovedLibrary()
    {
        using (var old = Library()) old.SaveAutomation(new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } });
        var moved = Path.Combine(_root, "moved");
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.LibraryFolder = moved);
        store.Update(s => s.NtfyTopic = "mine");
        return moved;
    }

    private void AssertAsked(string proposed)
    {
        var store = new JsonSettingsStore(Paths);
        var paths = Paths.ForSettings(store.Current, ranBefore: File.Exists(Paths.SettingsFile));
        Assert.Equal(SettingsLoadProblem.Damaged, paths.SettingsProblem);   // the one the person can end by choosing
        Assert.Equal(proposed, paths.LibraryFolder);
        using var lib = Library(paths);
        Assert.Empty(lib.Automations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_that_were_locked_and_turn_out_damaged_ask_for_the_library_at_the_next_start(bool lookedAgain)
    {
        var moved = MovedLibrary();
        File.WriteAllText(Paths.SettingsFile, "{ \"libraryFolder\": ");
        JsonSettingsStore store;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.CantRead, store.Current.LibraryUnknown);
        if (lookedAgain) store.TryAgain();
        store.Update(s => s.HideStartHere = true);   // something the app saves by itself
        Assert.Equal(SettingsLoadProblem.Damaged, store.Current.LibraryUnknown);
        AssertAsked(moved);
    }

    [Theory]
    [InlineData("CantRead")]
    [InlineData("NewerVersion")]
    public void Mark_that_only_describes_a_moment_is_never_believed_from_the_file(string mark)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var folder = Path.Combine(_root, "moved");
        File.WriteAllText(Paths.SettingsFile, "{ \"settingsVersion\": 1, \"libraryUnknown\": \"" + mark + "\", \"libraryFolder\": \"" + folder.Replace("\\", "\\\\") + "\" }");
        AssertAsked(folder);
    }

    [Theory]
    [InlineData("good")]
    [InlineData("damaged")]
    public void Settings_file_that_is_gone_does_not_open_an_old_default_library_while_there_is_a_bak(string bak)
    {
        var moved = MovedLibrary();
        File.Delete(Paths.SettingsFile);
        if (bak == "damaged") File.WriteAllText(Paths.SettingsFile + ".bak", "{ oops");
        AssertAsked(bak == "good" ? moved : Paths.LibraryFolder);
        // What was in the .bak outlives the next saves.
        var store = new JsonSettingsStore(Paths);
        for (var i = 0; i < 3; i++) store.Update(s => s.HideStartHere = !s.HideStartHere);
        if (bak == "good") Assert.Equal(moved, new JsonSettingsStore(Paths).Current.LibraryFolder);
        else Assert.Contains(Directory.GetFiles(Paths.RoamingRoot), f => File.ReadAllText(f) == "{ oops");
        AssertAsked(bak == "good" ? moved : Paths.LibraryFolder);
    }

    [Fact]
    public void First_run_without_settings_and_bak_makes_the_library()
    {
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, store.Current.LibraryUnknown);
        using var lib = Library(Paths.ForSettings(store.Current, ranBefore: false));
        Assert.False(lib.IsLibraryMissing);
    }

    [Fact]
    public void Locked_settings_are_used_once_they_can_be_read()
    {
        using (var before = Library()) before.Save(Make("Mine"));
        new JsonSettingsStore(Paths).Update(s => s.AutomationsPaused = true);
        JsonSettingsStore settings;
        JsonShortcutLibrary lib;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings = new JsonSettingsStore(Paths);
            lib = Library(Paths.ForSettings(settings.Current, ranBefore: true));
            Assert.Empty(lib.All);
            Assert.False(settings.TryAgain());
        }
        using var _ = lib;
        Assert.True(settings.TryAgain());
        Assert.True(settings.Current.AutomationsPaused);
        lib.SettingsWereRead();
        Assert.Equal(LibraryFolderState.Ready, lib.FolderState);
        Assert.Equal("Mine", Assert.Single(lib.All).Name);
        lib.Save(Make("More"));
    }

    [Fact]
    public void Reason_is_also_given_to_whoever_only_knows_the_library_by_its_interface()
    {
        var chosen = Path.Combine(_root, "gone");
        using var lib = Library(Paths.WithLibrary(chosen));
        IShortcutLibrary asked = lib;   // as every screen, the runner and the reminders do
        foreach (var what in new[] { LibraryChange.Shortcuts, LibraryChange.Folders, LibraryChange.Automations, LibraryChange.Snippets })
        {
            Assert.NotNull(asked.WhyReadOnly(what));
            Assert.Equal(lib.WhyReadOnly(what), asked.WhyReadOnly(what));
        }
    }

    // ---- messages that say what is so ----------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Change_is_only_called_saved_once_it_is(bool saved)
    {
        using var here = Library();
        var began = new Snippet { Abbreviation = ";sig", Text = "first" };
        here.SaveSnippet(began);
        var theirs = began.Clone(); theirs.Text = "theirs";
        using (var there = Library()) there.SaveSnippet(theirs);
        var mine = began.Clone(); mine.Text = "mine";
        if (!saved) File.SetAttributes(File_("snippets.json"), FileAttributes.ReadOnly);
        if (saved) Assert.NotNull(here.SaveSnippet(mine, began, keepOther: true));
        else Assert.Throws<LibraryException>(() => here.SaveSnippet(mine, began, keepOther: true));
        Assert.Equal(saved, Heard("Your change is saved"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shortcut_change_is_only_called_saved_once_it_is(bool saved)
    {
        using var here = Library();
        var began = Make("One");
        here.Save(began);
        began = here.GetById(began.Id)!.Clone();
        var theirs = began.Clone(); theirs.Description = "theirs";
        using (var there = Library()) there.Save(theirs);
        var mine = began.Clone(); mine.Description = "mine";
        if (!saved) File.SetAttributes(Paths.ShortcutFile(began.Id), FileAttributes.ReadOnly);
        if (saved) Assert.NotNull(here.Save(mine, began));
        else Assert.Throws<LibraryException>(() => here.Save(mine, began));
        Assert.Equal(saved, Heard("Your change is saved"));
    }

    [Fact]
    public void Folder_that_is_back_but_still_being_checked_is_not_called_missing()
    {
        using var lib = new JsonShortcutLibrary(Paths, null, watch: true);
        lib.Save(Make("A"));
        var away = Paths.LibraryFolder + "-away";
        for (var i = 0; ; i++) { try { Directory.Move(Paths.LibraryFolder, away); break; } catch (IOException) when (i < 50) { Thread.Sleep(100); } }
        Assert.Contains("can't be found", Assert.Throws<LibraryException>(() => lib.Save(Make("B"))).Message);
        Directory.Move(away, Paths.LibraryFolder);
        var why = Assert.Throws<LibraryException>(() => lib.Save(Make("B"))).Message;
        Assert.DoesNotContain("can't be found", why);
        Assert.Equal(why, lib.WhyReadOnly(LibraryChange.Shortcuts));
    }
}
