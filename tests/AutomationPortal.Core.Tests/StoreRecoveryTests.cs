using System.Security.Cryptography;
using System.Text;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>The ways back from a file that couldn't be used: waiting for it, or starting again with new keys.</summary>
public sealed class StoreRecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "back-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);

    private byte[] PutForeignSecrets(string suffix = "")
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"a\":\"placeholder\"}"), Encoding.UTF8.GetBytes("someone else"), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Paths.SecretsFile + suffix, bytes);
        return bytes;
    }

    private bool HasFileWith(byte[] bytes) => Directory.GetFiles(Paths.RoamingRoot, "secrets.dat.*").Any(f => File.ReadAllBytes(f).SequenceEqual(bytes));

    [Fact]
    public void Start_again_puts_the_locked_file_and_its_backup_aside_and_new_keys_can_be_saved()
    {
        var file = PutForeignSecrets();
        var bak = PutForeignSecrets(".bak");
        var store = new DpapiSecretStore(Paths);
        Assert.True(store.CanStartAgain);
        Assert.Equal(file, File.ReadAllBytes(Paths.SecretsFile));   // asking changes nothing

        var name = store.StartAgain();

        Assert.True(File.Exists(Path.Combine(Paths.RoamingRoot, name)));
        for (var i = 0; i < 3; i++) store.Set("b" + i, "placeholder");
        Assert.Equal("placeholder", store.Get("b0"));
        Assert.Null(store.Get("a"));
        Assert.Null(store.LoadError);
        Assert.False(store.CanStartAgain);
        Assert.True(HasFileWith(file));
        Assert.True(HasFileWith(bak));
    }

    [Fact]
    public void Start_again_twice_in_a_second_keeps_both_files()
    {
        var store = new DpapiSecretStore(Paths);
        var first = PutForeignSecrets();
        store.StartAgain();
        var second = PutForeignSecrets();
        store.StartAgain();
        Assert.True(HasFileWith(first));
        Assert.True(HasFileWith(second));
    }

    [Fact]
    public void Start_again_is_refused_when_waiting_or_updating_would_do()
    {
        var store = new DpapiSecretStore(Paths);
        Assert.False(store.CanStartAgain);
        Assert.Throws<LibraryException>(() => store.StartAgain());

        store.Set("a", "placeholder");
        var original = File.ReadAllBytes(Paths.SecretsFile);
        using (Lock(Paths.SecretsFile))
        {
            Assert.False(store.CanStartAgain);
            Assert.Throws<LibraryException>(() => store.StartAgain());
        }
        Assert.Throws<LibraryException>(() => store.StartAgain());
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));

        File.WriteAllBytes(Paths.SecretsFile, ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"schemaVersion\":2}"), Encoding.UTF8.GetBytes("Flowmate.Secrets.v1"), DataProtectionScope.CurrentUser));
        Assert.False(store.CanStartAgain);
        Assert.Throws<LibraryException>(() => store.StartAgain());
    }

    [Fact]
    public void Empty_secrets_file_is_called_damaged_not_another_accounts()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllBytes(Paths.SecretsFile, new byte[64]);
        var store = new DpapiSecretStore(Paths);
        Assert.Contains("damaged", Assert.Throws<LibraryException>(() => store.Get("a")).Message);
        Assert.Equal(SettingsLoadProblem.Damaged, store.LoadProblem);
        Assert.True(store.CanStartAgain);
    }

    [Fact]
    public void Library_says_which_part_cant_be_changed_and_stops_saying_it()
    {
        Directory.CreateDirectory(Paths.LibraryFolder);
        File.WriteAllText(Paths.AutomationsFile, "[ { \"id\": \"" + Guid.NewGuid() + "\", \"schemaVersion\": 2 } ]");
        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        Assert.Contains("paused", lib.WhyReadOnly(LibraryChange.Automations));
        Assert.Null(lib.WhyReadOnly(LibraryChange.Folders));
        Assert.Null(lib.WhyReadOnly(LibraryChange.Shortcuts));

        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "a" });
        using (Lock(Path.Combine(Paths.LibraryFolder, "snippets.json")))
        {
            Assert.Throws<LibraryException>(() => lib.SaveSnippet(new Snippet { Abbreviation = ";b", Text = "b" }));
            Assert.NotNull(lib.WhyReadOnly(LibraryChange.Snippets));
        }
        lib.SaveSnippet(new Snippet { Abbreviation = ";b", Text = "b" });   // free again: no reload needed
        Assert.Null(lib.WhyReadOnly(LibraryChange.Snippets));
        Assert.Equal(2, lib.Snippets.Count);
    }

    private sealed class Data
    {
        public string? Name { get; set; }
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? More { get; set; }
    }

    [Fact]
    public void Small_settings_file_follows_the_same_rules()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "small.json");
        var file = new GuardedJsonFile<Data>(path);
        Assert.Null(file.Read().Name);
        file.Update(d => d.Name = "a");

        var original = File.ReadAllBytes(path);
        using (Lock(path))
        {
            Assert.Null(new GuardedJsonFile<Data>(path).Read().Name);
            var called = false;
            Assert.Throws<LibraryException>(() => file.Update(d => { called = true; d.Name = "b"; }));
            Assert.False(called);
            Assert.NotNull(file.LoadError);
        }
        Assert.Equal(original, File.ReadAllBytes(path));

        File.WriteAllText(path, "{ \"name\": \"n\", \"schemaVersion\": 2 }");
        original = File.ReadAllBytes(path);
        Assert.Throws<LibraryException>(() => file.Update(d => d.Name = "b"));
        Assert.Equal(original, File.ReadAllBytes(path));

        File.WriteAllText(path, "{ \"name\": \"n\", \"future\": 5 }");
        new GuardedJsonFile<Data>(path).Update(d => d.Name = "c");
        Assert.Contains("\"future\": 5", File.ReadAllText(path));

        File.WriteAllText(path, "{ \"na");
        file.Update(d => d.Name = "d");
        Assert.Contains(Directory.GetFiles(_root, "small.json.corrupt-*"), f => File.ReadAllText(f) == "{ \"na");
        Assert.Contains(Directory.GetFiles(_root, "small.json.before-damage-*"), f => File.ReadAllText(f).Contains("future"));
        Assert.Equal("d", file.Read().Name);
    }

    [Fact]
    public void Reminders_locked_at_start_fire_once_the_file_is_free()
    {
        using (var first = new ReminderStore(Paths)) first.Schedule(new Reminder { Title = "waiting", When = DateTimeOffset.Now.AddMilliseconds(100) });
        var fired = new ManualResetEventSlim();
        ReminderStore store;
        using (Lock(Paths.RemindersFile))
        {
            store = new ReminderStore(Paths) { RetryAfter = TimeSpan.FromMilliseconds(100) };
            store.Due += (_, r) => { if (r.Title == "waiting") fired.Set(); };
            store.Start();
        }
        using (store) Assert.True(fired.Wait(TimeSpan.FromSeconds(15)));
    }

    /// <summary>The watcher may still be looking at the file that was just written, and Windows doesn't move a folder with an open file.</summary>
    private static void MoveWhenFree(string from, string to)
    {
        for (var i = 0; ; i++)
        {
            try { Directory.Move(from, to); return; }
            catch (IOException) when (i < 50) { Thread.Sleep(50); }
        }
    }

    [Fact]
    public void Library_folder_that_comes_back_is_noticed_and_watched_again()
    {
        using var lib = new JsonShortcutLibrary(Paths, null, watch: true) { FolderCheckMs = 100 };
        lib.SaveFolder(new ShortcutFolder { Name = "first" });
        var away = Paths.LibraryFolder + "-away";
        MoveWhenFree(Paths.LibraryFolder, away);
        Assert.Throws<LibraryException>(() => lib.SaveFolder(new ShortcutFolder { Name = "refused" }));
        Thread.Sleep(500);
        Assert.Equal("first", Assert.Single(lib.Folders).Name);

        var seen = new ManualResetEventSlim();
        lib.Changed += (_, e) => { if (e.External) seen.Set(); };
        Directory.Move(away, Paths.LibraryFolder);
        Assert.True(seen.Wait(TimeSpan.FromSeconds(10)));

        // A change made by something else is noticed again, without any save here.
        seen.Reset();
        File.WriteAllText(Paths.FoldersFile, "[ { \"id\": \"" + Guid.NewGuid() + "\", \"name\": \"theirs\" } ]");
        for (var i = 0; i < 100 && lib.Folders.All(f => f.Name != "theirs"); i++) Thread.Sleep(100);
        Assert.Equal("theirs", Assert.Single(lib.Folders).Name);
    }
}
