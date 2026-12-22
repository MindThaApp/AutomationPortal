using System.Security.Cryptography;
using System.Text;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Edits that were open while something else changed the same item, starting a library on purpose, and getting saved keys back.</summary>
public sealed class StoreEditBaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "base-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private JsonShortcutLibrary Library() => new(Paths, null, watch: false);
    private string SnippetsFile => Path.Combine(Paths.LibraryFolder, "snippets.json");

    private static Snippet Edited(Snippet s, string text) { var c = s.Clone(); c.Text = text; return c; }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Edit_based_on_an_older_version_is_refused_or_keeps_the_other_one_first(bool reloadedMeanwhile)
    {
        using var here = Library();
        var began = new Snippet { Abbreviation = ";sig", Text = "first" };
        here.SaveSnippet(began);
        using (var there = Library()) there.SaveSnippet(Edited(began, "theirs"));
        if (reloadedMeanwhile) here.Reload();

        var refused = Assert.Throws<LibraryException>(() => here.SaveSnippet(Edited(began, "mine"), began, keepOther: false));
        Assert.True(refused.ChangedMeanwhile);
        Assert.False(refused.ItemDeleted);
        Assert.Contains("theirs", File.ReadAllText(SnippetsFile));
        Assert.Equal("theirs", Assert.Single(here.Snippets).Text);

        var heard = new List<string>();
        void OnError(string m, Exception? ex) { lock (heard) heard.Add(m); }
        StoreDiagnostics.Error += OnError;
        ReplacedItem<Snippet>? replaced;
        try { replaced = here.SaveSnippet(Edited(began, "mine"), began, keepOther: true); }
        finally { StoreDiagnostics.Error -= OnError; }
        Assert.Equal("theirs", replaced!.Other.Text);
        Assert.Contains("theirs", File.ReadAllText(Path.Combine(Paths.LibraryFolder, replaced.CopyName)));
        Assert.Contains("mine", File.ReadAllText(SnippetsFile));
        lock (heard) Assert.Contains(heard, m => m.Contains(replaced.CopyName));

        // From here on it is an ordinary edit again: three more saves, no more copies, and the kept one stays.
        var last = here.Snippets[0];
        for (var i = 0; i < 3; i++) { var next = Edited(last, "mine " + i); Assert.Null(here.SaveSnippet(next, last, keepOther: true)); last = next; }
        Assert.Contains("theirs", File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.replaced-*"))));
    }

    [Fact]
    public void Edit_of_an_item_that_was_deleted_elsewhere_never_brings_it_back()
    {
        using var here = Library();
        var s = new Snippet { Abbreviation = ";a", Text = "a" };
        var a = new Automation { Trigger = new TriggerInstance { TriggerId = "time.daily" } };
        var f = new ShortcutFolder { Name = "F" };
        here.SaveSnippet(s); here.SaveAutomation(a); here.SaveFolder(f);
        using (var there = Library()) { there.DeleteSnippet(s.Id); there.DeleteAutomation(a.Id); there.DeleteFolder(f.Id); }
        foreach (var keep in new[] { false, true })
        {
            Assert.True(Assert.Throws<LibraryException>(() => here.SaveSnippet(Edited(s, "b"), s, keep)).ItemDeleted);
            Assert.True(Assert.Throws<LibraryException>(() => here.SaveAutomation(a, a, keep)).ItemDeleted);
            Assert.True(Assert.Throws<LibraryException>(() => here.SaveFolder(f, f, keep)).ItemDeleted);
        }
        using var fresh = Library();
        Assert.Empty(fresh.Snippets); Assert.Empty(fresh.Automations); Assert.Empty(fresh.Folders);
    }

    [Fact]
    public void Item_deleted_elsewhere_is_called_deleted_also_without_a_base()
    {
        using var here = Library();
        var s = new Snippet { Abbreviation = ";a", Text = "a" };
        here.SaveSnippet(s);
        using (var there = Library()) there.DeleteSnippet(s.Id);
        var ex = Assert.Throws<LibraryException>(() => here.SaveSnippet(Edited(s, "b")));
        Assert.True(ex.ItemDeleted);
        Assert.Contains("deleted", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shortcut_edit_puts_the_other_version_in_the_history_first(bool reloadedMeanwhile)
    {
        using var here = Library();
        var s = new Shortcut { Name = "One" };
        here.Save(s);
        s.Actions.Add(ActionInstance.Create("flow.nothing"));
        here.Save(s);   // starts the merge window of the history
        var began = here.GetById(s.Id)!.Clone();
        using (var there = Library())
        {
            var theirs = there.GetById(s.Id)!.Clone();
            theirs.Description = "theirs";
            there.Save(theirs);
        }
        if (reloadedMeanwhile) here.Reload();
        var mine = began.Clone(); mine.Description = "mine";
        var replaced = here.Save(mine, began);
        Assert.Equal("theirs", replaced!.Other.Description);
        Assert.Equal("mine", here.GetById(s.Id)!.Description);
        Assert.Contains(here.Versions.List(s.Id), v => here.Versions.Read(v).Description == "theirs");

        var next = here.GetById(s.Id)!.Clone(); var from = next.Clone(); next.Description = "mine 2";
        var moved = here.GetById(s.Id)!.Clone(); moved.Pinned = true; here.Save(moved);   // moving or pinning it isn't an edit
        Assert.Null(here.Save(next, from));
    }

    [Fact]
    public void File_that_changes_between_the_look_and_the_save_is_not_written_over()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "x.json");
        File.WriteAllText(file, "[ 1 ]");
        var hash = StoreGuard.HashOf(File.ReadAllBytes(file));
        Assert.True(StoreGuard.CheckBeforeWrite(file, 1, expected: hash));
        File.WriteAllText(file, "[ 2 ]");
        Assert.True(Assert.Throws<LibraryException>(() => StoreGuard.CheckBeforeWrite(file, 1, expected: hash)).ChangedMeanwhile);
        File.Delete(file);
        Assert.True(StoreGuard.CheckBeforeWrite(file, 1, expected: hash));
    }

    [Fact]
    public void Newer_automations_that_arrive_with_a_save_are_paused_at_once()
    {
        using var lib = Library();
        var a = new Automation { Trigger = new TriggerInstance { TriggerId = "time.daily" } };
        lib.SaveAutomation(a);
        File.WriteAllText(Paths.AutomationsFile, "[ { \"id\": \"" + a.Id + "\", \"schemaVersion\": 2, \"enabled\": true } ]");
        Assert.Throws<LibraryException>(() => lib.SaveAutomation(a));
        Assert.False(Assert.Single(lib.Automations).Enabled);
    }

    // ---- starting a library ------------------------------------------------------------------------

    [Fact]
    public void Missing_library_says_so_until_the_person_starts_a_new_one()
    {
        var paths = Paths.WithLibrary(Path.Combine(_root, "gone"));
        using var lib = new JsonShortcutLibrary(paths, null, watch: false);
        Assert.True(lib.IsLibraryMissing);
        Assert.Contains("wasn't found", lib.WhyReadOnly(LibraryChange.Shortcuts));
        Assert.Contains("wasn't found", lib.WhyReadOnly(LibraryChange.Automations));
        Assert.Throws<LibraryException>(() => LibraryBackup.Create(paths, Path.Combine(_root, "backup"), DateTime.Now));
        lib.CreateLibraryFolder();
        Assert.False(lib.IsLibraryMissing);
        Assert.Null(lib.WhyReadOnly(LibraryChange.Shortcuts));
        lib.Save(new Shortcut { Name = "A" });
        Assert.Single(lib.All);
    }

    [Fact]
    public void Default_library_is_made_on_a_first_run_only_and_a_new_one_never_takes_an_old_folder()
    {
        Assert.False(Paths.ForSettings(new AppSettings(), ranBefore: false).LibraryMustExist);
        Assert.True(Paths.ForSettings(new AppSettings(), ranBefore: true).LibraryMustExist);
        Assert.Equal(Paths.LibraryFolder, Paths.ForSettings(new AppSettings(), ranBefore: true).LibraryFolder);
        var chosen = Paths.ForSettings(new AppSettings { LibraryFolder = _root }, ranBefore: false);
        Assert.True(chosen.LibraryMustExist);
        Assert.Equal(_root, chosen.LibraryFolder);

        Assert.Equal(Paths.LibraryFolder, Paths.NewLibraryFolder());
        using (var old = Library()) old.Save(new Shortcut { Name = "Old" });
        Assert.EndsWith("Library (2)", Paths.NewLibraryFolder());
    }

    // ---- saved keys --------------------------------------------------------------------------------

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Flowmate.Secrets.v1");
    private byte[] PutKeys(string suffix, string json, byte[]? entropy = null)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), entropy ?? Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Paths.SecretsFile + suffix, bytes);
        return bytes;
    }

    [Fact]
    public void Last_good_keys_are_offered_and_put_back_and_nothing_is_lost()
    {
        var store = new DpapiSecretStore(Paths);
        Assert.False(store.HasLastGoodKeys);
        var bak = PutKeys(".bak", "{\"a\":\"placeholder\"}");
        var broken = new byte[80];
        File.WriteAllBytes(Paths.SecretsFile, broken);
        Assert.True(store.HasLastGoodKeys);
        var aside = store.UseLastGoodKeys();
        Assert.Equal("placeholder", store.Get("a"));
        Assert.Null(store.LoadError);
        Assert.Equal(broken, File.ReadAllBytes(Path.Combine(Paths.RoamingRoot, aside)));
        Assert.Equal(bak, File.ReadAllBytes(Paths.SecretsFile + ".bak"));
        Assert.Empty(Directory.GetFiles(Paths.RoamingRoot, "*.tmp"));
        Assert.False(store.HasLastGoodKeys);
        Assert.Throws<LibraryException>(() => store.UseLastGoodKeys());   // the keys are fine now
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":2,\"a\":\"placeholder\"}")]
    [InlineData("{\"a\":")]
    [InlineData(null)]
    public void Last_good_keys_are_not_offered_when_the_backup_is_no_use(string? json)
    {
        PutKeys(".bak", json ?? "{\"a\":\"placeholder\"}", json is null ? Encoding.UTF8.GetBytes("someone else") : null);
        File.WriteAllBytes(Paths.SecretsFile, new byte[80]);
        var before = Directory.GetFiles(Paths.RoamingRoot).Order().ToList();
        var store = new DpapiSecretStore(Paths);
        Assert.False(store.HasLastGoodKeys);
        Assert.Throws<LibraryException>(() => store.UseLastGoodKeys());
        Assert.Equal(before, Directory.GetFiles(Paths.RoamingRoot).Order());
        Assert.True(store.CanStartAgain);
    }

    [Theory]
    [InlineData(0x8009000B, true)]    // wrong account's key
    [InlineData(0x80090005, true)]    // bad data
    [InlineData(0x8007000D, true)]    // invalid data
    [InlineData(0x80070002, false)]   // no profile loaded
    [InlineData(0x8007203A, false)]   // the domain can't be reached
    [InlineData(0x800706BA, false)]   // the service isn't answering
    [InlineData(0x80090345, false)]   // needs the network to unlock
    public void Only_a_wrong_key_or_bad_data_counts_as_final(uint code, bool final)
    {
        var original = PutKeys("", "{\"a\":\"placeholder\"}");
        var fail = true;
        var store = new DpapiSecretStore(Paths);
        var real = store.Unprotect;
        store.Unprotect = b => fail ? throw new CryptographicException(unchecked((int)code)) : real(b);
        Assert.Equal(final, store.CanStartAgain);
        Assert.Throws<LibraryException>(() => store.Get("a"));
        if (!final)
        {
            Assert.Contains("right now", store.LoadError);
            Assert.Throws<LibraryException>(() => store.StartAgain());
        }
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
        fail = false;
        Assert.Equal("placeholder", store.Get("a"));   // it came back by itself
    }

    [Fact]
    public void Keys_file_that_stays_locked_for_long_costs_one_full_wait_and_then_short_ones_again()
    {
        PutKeys("", "{\"a\":\"placeholder\"}");
        var store = new DpapiSecretStore(Paths);
        using var held = new FileStream(Paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        _ = store.LoadProblem;
        Thread.Sleep(5200);
        _ = store.LoadProblem;   // a full round again
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) Assert.Equal(SettingsLoadProblem.CantRead, store.LoadProblem);
        Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");
    }
}
