using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>A library folder that isn't there at start, or comes back with other contents, and the copies "Remove my data" must not forget.</summary>
public sealed class LibraryReturnTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "ret-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static Shortcut Make(string name) { var b = new ShortcutBuilder(name); b.Add("flow.nothing"); return b.Build(); }

    private static void CopyFolder(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Folder_that_returns_with_older_content_replaces_nothing_without_a_copy(bool reload)
    {
        using var lib = new JsonShortcutLibrary(Paths, null, watch: false) { ArrivalWaitMs = 0 };   // nothing more is coming
        var kept = Make("Kept"); var changed = Make("Old name");
        lib.Save(kept); lib.Save(changed);
        var oldSnippet = new Snippet { Abbreviation = ";old", Text = "old" };
        lib.SaveSnippet(oldSnippet);
        var older = Paths.LibraryFolder + "-older";
        CopyFolder(Paths.LibraryFolder, older);

        changed.Name = "New name"; changed.Actions.Add(ActionInstance.Create("flow.nothing"));
        lib.Save(changed);
        var added = Make("Made since");
        lib.Save(added);
        lib.SaveSnippet(new Snippet { Abbreviation = ";new", Text = "only here" });

        var heard = new List<string>();
        void OnError(string m, Exception? ex) { lock (heard) heard.Add(m); }
        Directory.Move(Paths.LibraryFolder, Paths.LibraryFolder + "-pulled");
        lib.Reload();
        Directory.Move(older, Paths.LibraryFolder);
        StoreDiagnostics.Error += OnError;
        try { if (reload) lib.Reload(); else lib.SaveFolder(new ShortcutFolder { Name = "first change after" }); }
        finally { StoreDiagnostics.Error -= OnError; }

        Assert.Equal("Old name", lib.GetById(changed.Id)!.Name);
        Assert.Null(lib.GetById(added.Id));
        Assert.Single(lib.Snippets);
        Assert.Contains(lib.Versions.List(changed.Id), v => v.Name == "New name");
        var entry = Assert.Single(lib.RecentlyDeleted.List());
        Assert.Equal("Made since", entry.Name);
        Assert.Equal(added.Id, lib.Restore(entry).Shortcut.Id);
        var copy = Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.before-return-*"));
        Assert.Contains("only here", File.ReadAllText(copy));
        lock (heard) Assert.Contains(heard, m => m.Contains("contents are different") && m.Contains(Path.GetFileName(copy)));
        Assert.Empty(lib.Versions.List(kept.Id));
    }

    [Fact]
    public void Folder_that_returns_unchanged_makes_no_copies()
    {
        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        lib.Save(Make("A"));
        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "a" });
        var before = Directory.GetFiles(Paths.LibraryFolder).Length;
        Directory.Move(Paths.LibraryFolder, Paths.LibraryFolder + "-away");
        lib.Reload();
        Directory.Move(Paths.LibraryFolder + "-away", Paths.LibraryFolder);
        lib.Reload();
        Assert.Equal(before, Directory.GetFiles(Paths.LibraryFolder).Length);
        Assert.Empty(lib.RecentlyDeleted.List());
        Assert.Single(lib.All);
    }

    // ---- missing at start -------------------------------------------------------------------------

    [Fact]
    public void Chosen_library_folder_that_is_missing_at_start_is_not_made_and_nothing_is_saved()
    {
        var chosen = Path.Combine(_root, "drive", "MyLibrary");
        var paths = Paths.WithLibrary(chosen);
        using var lib = new JsonShortcutLibrary(paths, null, watch: false);
        Assert.False(Directory.Exists(chosen));
        Assert.Empty(lib.All);
        Assert.Throws<LibraryException>(() => lib.Save(Make("A")));
        Assert.Throws<LibraryException>(() => lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "a" }));
        Assert.False(Directory.Exists(chosen));

        // It turns up again, with everything in it.
        using (var other = new JsonShortcutLibrary(Paths, null, watch: false)) other.Save(Make("Mine"));
        Directory.CreateDirectory(Path.GetDirectoryName(chosen)!);
        Directory.Move(Paths.LibraryFolder, chosen);
        lib.Reload();
        Assert.Equal("Mine", Assert.Single(lib.All).Name);
        lib.Save(Make("B"));
        Assert.Equal(2, lib.All.Count);
    }

    // ---- remove my data ----------------------------------------------------------------------------

    [Fact]
    public void Remove_my_data_takes_the_apps_own_copies_names_the_keys_files_and_leaves_lookalikes()
    {
        var p = Paths;
        var stamp = "-20261222-030405";
        string At(string name) => Path.Combine(p.RoamingRoot, name);
        string Lib(string name) => Path.Combine(p.LibraryFolder, name);
        var gone = new[]
        {
            At("settings.json"), At("settings.json.corrupt" + stamp), At("settings.json.newer-v12" + stamp + " (2)"), At("saved-values.json.before-damage" + stamp), At("reminders.json.corrupt" + stamp),
            At("app-ui.json.corrupt" + stamp), At("ai-providers.json"), At("ai-providers.json.bak"), At("ai-providers.json.corrupt" + stamp), Lib("automations.json.replaced" + stamp),
            Lib("snippets.json.before-return" + stamp), Lib("folders.json.corrupt" + stamp),
        };
        var stay = new[]
        {
            At("secrets.dat"), At("secrets.dat.bak"), At("secrets.dat.unreadable" + stamp), At("secrets.dat.bak.unreadable" + stamp + " (3)"),
            At("settings.json.corrupt-mine"), At("settings.json.corrupt" + stamp + ".txt"), At("settings.json.newer-v" + stamp), At("my settings.json.corrupt" + stamp), At("settings.json.corrupt" + stamp + " (copy)"),
            At("other.json.corrupt" + stamp), At("secrets.dat.old"),
        };
        foreach (var f in gone.Concat(stay)) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "content of " + Path.GetFileName(f)); }

        var r = DataRemoval.BackupAndRemove(p, Path.Combine(_root, "docs"), new DateTime(2026, 12, 22), Path.Combine(_root, "none"), Path.Combine(_root, "none"));

        Assert.True(r.Completed, string.Join("; ", r.Problems));
        Assert.All(gone, f => Assert.False(File.Exists(f), f));
        Assert.All(stay, f => Assert.True(File.Exists(f), f));
        Assert.Equal(gone.Length, r.FilesRemoved);
        foreach (var f in gone)
            Assert.Contains(Directory.GetFiles(r.BackupFolder!, "*", SearchOption.AllDirectories), b => Path.GetFileName(b) == Path.GetFileName(f) && File.ReadAllText(b) == "content of " + Path.GetFileName(f));
        foreach (var keys in new[] { "secrets.dat", "secrets.dat.bak", "secrets.dat.unreadable" + stamp, "secrets.dat.bak.unreadable" + stamp + " (3)" })
            Assert.Contains(r.Kept, k => k.Contains("(" + keys + ")"));
        Assert.DoesNotContain(r.Kept, k => k.Contains("secrets.dat.old"));
    }
}
