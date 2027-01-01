using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>When a data file is damaged, its .bak may be the only good copy left. The saves that follow must not cost the user that one.</summary>
public sealed class DamagedFileBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static readonly byte[] Damaged = "{ cut o"u8.ToArray();

    private string FileOf(string kind) => kind switch
    {
        "secrets" => Paths.SecretsFile,
        "values" => Paths.SavedValuesFile,
        "reminders" => Paths.RemindersFile,
        "folders" => Paths.FoldersFile,
        "automations" => Paths.AutomationsFile,
        "snippets" => Path.Combine(Paths.LibraryFolder, "snippets.json"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The store as a start of the app opens it, with a way to save one more entry.</summary>
    private sealed class Opened(Action<string> save, IDisposable? owner = null) : IDisposable
    {
        public void Save(string name) => save(name);
        public void Dispose() => owner?.Dispose();
    }

    private Opened Open(string kind)
    {
        switch (kind)
        {
            case "secrets":
                var secrets = new DpapiSecretStore(Paths);
                _ = secrets.Get("any");   // the other stores read at the start, this one with every call
                return new(n => secrets.Set(n, "v"));
            case "values":
                var values = new JsonKeyValueStore(Paths);
                return new(n => values.Set(n, ContentValue.Number(1)));
            case "reminders":
                var reminders = new ReminderStore(Paths);
                return new(n => reminders.Schedule(new Reminder { Title = n, When = DateTimeOffset.Now.AddDays(1) }), reminders);
        }
        var library = new JsonShortcutLibrary(Paths, null, watch: false);
        return kind switch
        {
            "folders" => new(n => library.SaveFolder(new ShortcutFolder { Name = n }), library),
            "automations" => new(_ => library.SaveAutomation(new Automation { ShortcutId = Guid.NewGuid(), Trigger = new TriggerInstance { TriggerId = "time.daily" } }), library),
            _ => new(n => library.SaveSnippet(new Snippet { Abbreviation = n, Text = n }), library),
        };
    }

    /// <summary>A damaged file next to a good .bak. Returns what the .bak holds.</summary>
    private byte[] DamageWithGoodBackup(string kind)
    {
        var file = FileOf(kind);
        using (var store = Open(kind)) store.Save("precious");
        var good = File.ReadAllBytes(file);
        File.WriteAllBytes(file + ".bak", good);
        File.WriteAllBytes(file, Damaged);
        return good;
    }

    private string[] FilesWith(string kind, byte[] content) =>
        Directory.GetFiles(Path.GetDirectoryName(FileOf(kind))!).Where(f => File.ReadAllBytes(f).AsSpan().SequenceEqual(content)).ToArray();

    [Theory]
    [InlineData("values")]
    [InlineData("reminders")]
    [InlineData("folders")]
    [InlineData("automations")]
    [InlineData("snippets")]
    public void The_good_backup_of_a_damaged_file_survives_the_next_two_saves(string kind)
    {
        var good = DamageWithGoodBackup(kind);
        using var store = Open(kind);
        store.Save("first");
        store.Save("second");
        Assert.NotEmpty(FilesWith(kind, good));
        Assert.NotEmpty(FilesWith(kind, Damaged));
    }

    private string[] UnreadableKeys(string fileName) =>
        Directory.GetFiles(Path.GetDirectoryName(Paths.SecretsFile)!, fileName + ".unreadable-*");

    [Fact]
    public void Damaged_keys_are_never_overwritten_and_StartAgain_keeps_them_under_unique_names()
    {
        var good = DamageWithGoodBackup("secrets");
        var secrets = new DpapiSecretStore(Paths);
        Assert.Throws<LibraryException>(() => secrets.Get("any"));
        Assert.Throws<LibraryException>(() => secrets.Set("first", "v"));
        Assert.Equal(Damaged, File.ReadAllBytes(Paths.SecretsFile));
        Assert.Equal(good, File.ReadAllBytes(Paths.SecretsFile + ".bak"));
        Assert.True(secrets.CanStartAgain);
        Assert.True(secrets.HasLastGoodKeys);

        var fromLastGood = secrets.UseLastGoodKeys();
        Assert.Equal("v", secrets.Get("precious"));
        var firstKept = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, fromLastGood);
        Assert.Equal(Damaged, File.ReadAllBytes(firstKept));
        Assert.Equal(good, File.ReadAllBytes(Paths.SecretsFile + ".bak"));

        byte[] damaged2 = "{ cut 2"u8.ToArray();
        File.WriteAllBytes(Paths.SecretsFile, damaged2);
        var fromStartAgain = secrets.StartAgain();
        var secondKept = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, fromStartAgain);
        Assert.NotEqual(firstKept, secondKept);
        Assert.Equal(Damaged, File.ReadAllBytes(firstKept));
        Assert.Equal(damaged2, File.ReadAllBytes(secondKept));
        var bakKept = Assert.Single(UnreadableKeys("secrets.dat.bak"));
        Assert.Equal(good, File.ReadAllBytes(bakKept));

        secrets.Set("first", "v1");
        secrets.Set("second", "v2");
        Assert.Equal(Damaged, File.ReadAllBytes(firstKept));
        Assert.Equal(damaged2, File.ReadAllBytes(secondKept));
        Assert.Equal(good, File.ReadAllBytes(bakKept));
    }

    // Valid JSON, but a value in it is incomplete or not what it says it is.
    [Theory]
    [InlineData("automations", "[{\"trigger\":{\"triggerId\":\"x\",\"parameters\":{\"a\":{\"t\":\"num\"}}}}]")]
    [InlineData("automations", "[{\"trigger\":{\"triggerId\":\"x\",\"parameters\":{\"a\":{\"t\":\"date\",\"v\":\"secret-text\"}}}}]")]
    [InlineData("automations", "[{\"trigger\":{\"triggerId\":\"x\",\"parameters\":{\"a\":{\"t\":\"date\"}}}}]")]
    [InlineData("automations", "[{\"trigger\":{\"triggerId\":\"x\",\"parameters\":{\"a\":{\"t\":\"var\",\"ref\":{}}}}}]")]
    [InlineData("values", "{\"a\":[{\"kind\":\"Date\",\"v\":\"secret-text\"}]}")]
    [InlineData("values", "{\"a\":[{\"kind\":\"Boolean\"}]}")]
    [InlineData("folders", "[{\"name\":\"\\uD800\"}]")]
    [InlineData("snippets", "[{\"text\":\"\\uD800\"}]")]
    public void A_damaged_value_in_a_file_does_not_stop_the_start(string kind, string damaged)
    {
        var file = FileOf(kind);
        var good = DamageWithGoodBackup(kind);
        File.WriteAllText(file, damaged);
        var bytes = File.ReadAllBytes(file);

        using var store = Open(kind);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        store.Save("first");
        store.Save("second");
        if (kind == "values")   // written back as it was, and the .bak stays while it is in there
        {
            Assert.Equal(good, File.ReadAllBytes(file + ".bak"));
            using var now = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            using var was = System.Text.Json.JsonDocument.Parse(damaged);
            Assert.True(System.Text.Json.JsonElement.DeepEquals(was.RootElement.GetProperty("a"), now.RootElement.GetProperty("a")));
            return;
        }
        Assert.Equal(good, File.ReadAllBytes(Assert.Single(KeptBackups(kind))));
        Assert.NotEmpty(FilesWith(kind, bytes));
    }

    [Theory]
    [InlineData("{\"t\":\"num\"}")]
    [InlineData("{\"t\":\"date\",\"v\":\"secret-text\"}")]
    [InlineData("{\"t\":\"list\",\"items\":[{\"t\":\"time\",\"v\":\"secret-text\"}]}")]
    [InlineData("{\"t\":\"var\",\"ref\":{}}")]
    [InlineData("{\"t\":\"text\",\"parts\":[{}]}")]
    public void A_damaged_value_in_a_shortcut_file_does_not_stop_the_start(string value)
    {
        var fine = new Shortcut { Name = "Fine" };
        using (var library = new JsonShortcutLibrary(Paths, null, watch: false)) library.Save(fine);
        var id = Guid.NewGuid();
        var file = Paths.ShortcutFile(id);
        File.WriteAllText(file, $"{{\"id\":\"{id}\",\"name\":\"Broken\",\"actions\":[{{\"actionId\":\"x\",\"parameters\":{{\"a\":{value}}}}}]}}");
        File.WriteAllText(file + ".bak", "the last good one");
        var bytes = File.ReadAllBytes(file);

        using var again = new JsonShortcutLibrary(Paths, null, watch: false);
        Assert.Equal(fine.Id, Assert.Single(again.All).Id);
        var problem = Assert.Single(again.LoadErrors);
        Assert.Contains(Path.GetFileName(file), problem);
        Assert.DoesNotContain("secret-text", problem);   // the message goes to the log
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal("the last good one", File.ReadAllText(file + ".bak"));
    }

    private string[] KeptBackups(string kind) =>
        Directory.GetFiles(Path.GetDirectoryName(FileOf(kind))!, Path.GetFileName(FileOf(kind)) + ".before-damage-*");

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);

    [Theory]
    [InlineData("values")]
    [InlineData("reminders")]
    [InlineData("folders")]
    [InlineData("automations")]
    [InlineData("snippets")]
    public void While_the_backup_cannot_be_read_nothing_is_written_and_a_later_save_works(string kind)
    {
        var file = FileOf(kind);
        var good = DamageWithGoodBackup(kind);
        Opened store;
        using (Lock(file + ".bak"))
        {
            store = Open(kind);
            Assert.Throws<LibraryException>(() => store.Save("first"));
            Assert.Equal(Damaged, File.ReadAllBytes(file));
            Assert.Empty(KeptBackups(kind));
        }
        using (store)
        {
            Assert.Equal(good, File.ReadAllBytes(file + ".bak"));
            // The library tries the copy again shortly after a refused change, the others with the change itself.
            for (var tries = 1; ; tries++)
            {
                try { store.Save("second"); break; }
                catch (LibraryException) when (tries < 10) { Thread.Sleep(1500); }
            }
            store.Save("third");
        }
        Assert.Equal(good, File.ReadAllBytes(Assert.Single(KeptBackups(kind))));
        Assert.NotEqual(Damaged, File.ReadAllBytes(file));
    }

    [Fact]
    public void While_the_keys_backup_cannot_be_read_nothing_is_written_and_recovery_works_after_unlock()
    {
        var file = Paths.SecretsFile;
        DamageWithGoodBackup("secrets");
        var secrets = new DpapiSecretStore(Paths);
        using (Lock(file + ".bak"))
        {
            Assert.Throws<LibraryException>(() => secrets.Set("first", "v"));
            Assert.False(secrets.HasLastGoodKeys);
            Assert.Equal(Damaged, File.ReadAllBytes(file));
        }

        Assert.Throws<LibraryException>(() => secrets.Set("first", "v"));
        Assert.True(secrets.HasLastGoodKeys);
        var aside = Path.Combine(Path.GetDirectoryName(file)!, secrets.UseLastGoodKeys());
        Assert.Equal(Damaged, File.ReadAllBytes(aside));
        secrets.Set("second", "v2");
        Assert.Equal(Damaged, File.ReadAllBytes(aside));
    }

    [Theory]
    [InlineData("values")]
    [InlineData("reminders")]
    [InlineData("folders")]
    [InlineData("automations")]
    [InlineData("snippets")]
    public void Reading_the_damaged_file_again_makes_one_copy_only(string kind)
    {
        var good = DamageWithGoodBackup(kind);
        for (var i = 0; i < 3; i++) Open(kind).Dispose();
        var kept = Assert.Single(KeptBackups(kind));
        Assert.Equal(good, File.ReadAllBytes(kept));
        Assert.Single(FilesWith(kind, Damaged).Where(f => f != FileOf(kind)));
        Assert.DoesNotContain(kept, Directory.GetFiles(Path.GetDirectoryName(kept)!, "*.json"));
    }

    [Fact]
    public void Reading_damaged_keys_again_touches_nothing_and_leaves_the_damaged_bytes()
    {
        var good = DamageWithGoodBackup("secrets");
        var dir = Path.GetDirectoryName(Paths.SecretsFile)!;
        var before = Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToArray();
        for (var i = 0; i < 3; i++)
        {
            var secrets = new DpapiSecretStore(Paths);
            Assert.Equal(SettingsLoadProblem.Damaged, secrets.LoadProblem);
            Assert.NotNull(secrets.LoadError);
            Assert.True(secrets.CanStartAgain);
        }
        Assert.Equal(before, Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Damaged, File.ReadAllBytes(Paths.SecretsFile));
        Assert.Equal(good, File.ReadAllBytes(Paths.SecretsFile + ".bak"));
    }

    [Fact]
    public void Reloading_the_library_makes_no_more_copies()
    {
        DamageWithGoodBackup("folders");
        using var library = new JsonShortcutLibrary(Paths, null, watch: false);
        library.Reload();
        library.Reload();
        Assert.Single(KeptBackups("folders"));
    }

    [Theory]
    [InlineData("reminders")]
    [InlineData("folders")]
    public void A_backup_that_is_the_damaged_file_itself_needs_no_copy_of_its_own(string kind)
    {
        DamageWithGoodBackup(kind);
        File.WriteAllBytes(FileOf(kind) + ".bak", Damaged);
        using var store = Open(kind);
        store.Save("first");
        Assert.Empty(KeptBackups(kind));
    }

    [Fact]
    public void Damaged_keys_with_a_damaged_backup_refuse_LastGood_and_StartAgain_keeps_both()
    {
        DamageWithGoodBackup("secrets");
        File.WriteAllBytes(Paths.SecretsFile + ".bak", Damaged);
        var secrets = new DpapiSecretStore(Paths);
        Assert.False(secrets.HasLastGoodKeys);
        Assert.True(secrets.CanStartAgain);
        Assert.Throws<LibraryException>(() => secrets.Set("first", "v"));
        var asideName = secrets.StartAgain();
        var aside = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, asideName);
        var bakAside = Assert.Single(UnreadableKeys("secrets.dat.bak"));
        Assert.Equal(Damaged, File.ReadAllBytes(aside));
        Assert.Equal(Damaged, File.ReadAllBytes(bakAside));
        Assert.NotEqual(aside, bakAside);
    }

    [Fact]
    public void A_backup_of_the_keys_that_cannot_be_decrypted_here_is_kept_too()
    {
        DamageWithGoodBackup("secrets");
        byte[] other = [9, 8, 7, 6];
        File.WriteAllBytes(Paths.SecretsFile + ".bak", other);
        var secrets = new DpapiSecretStore(Paths);
        Assert.False(secrets.HasLastGoodKeys);
        Assert.True(secrets.CanStartAgain);
        Assert.Throws<LibraryException>(() => secrets.Set("first", "v"));
        var asideName = secrets.StartAgain();
        var aside = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, asideName);
        var bakAside = Assert.Single(UnreadableKeys("secrets.dat.bak"));
        secrets.Set("first", "v1");
        secrets.Set("second", "v2");
        Assert.Equal(Damaged, File.ReadAllBytes(aside));
        Assert.Equal(other, File.ReadAllBytes(bakAside));
    }

    [Theory]
    [InlineData("values")]
    [InlineData("reminders")]
    [InlineData("folders")]
    [InlineData("automations")]
    [InlineData("snippets")]
    public void The_message_names_the_kept_backup(string kind)
    {
        DamageWithGoodBackup(kind);
        // Tests in other classes report here too, so only the lines about this kind of file count.
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Listen(string message, Exception? ex) => said.Enqueue(message);
        StoreDiagnostics.Error += Listen;
        try { Open(kind).Dispose(); }
        finally { StoreDiagnostics.Error -= Listen; }
        var name = Path.GetFileName(Assert.Single(KeptBackups(kind)));
        Assert.Contains(said, m => m.Contains(Path.GetFileName(FileOf(kind)), StringComparison.Ordinal) && m.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public void Damaged_keys_report_the_problem_and_StartAgain_names_the_kept_file()
    {
        DamageWithGoodBackup("secrets");
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Listen(string message, Exception? ex) => said.Enqueue(message);
        StoreDiagnostics.Error += Listen;
        string keptName;
        try
        {
            var secrets = new DpapiSecretStore(Paths);
            Assert.Equal(SettingsLoadProblem.Damaged, secrets.LoadProblem);
            keptName = secrets.StartAgain();
        }
        finally { StoreDiagnostics.Error -= Listen; }
        Assert.Contains(said, m => m.Contains(Path.GetFileName(Paths.SecretsFile), StringComparison.Ordinal));
        var keptPath = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, keptName);
        Assert.StartsWith("secrets.dat.unreadable-", keptName, StringComparison.Ordinal);
        Assert.Equal(Damaged, File.ReadAllBytes(keptPath));
    }

    [Fact]
    public void A_list_that_could_only_be_copied_later_is_told_about_then()
    {
        DamageWithGoodBackup("automations");
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Listen(string message, Exception? ex) => said.Enqueue(message);
        StoreDiagnostics.Error += Listen;
        try
        {
            using var library = Lock(FileOf("automations") + ".bak") is var held ? new JsonShortcutLibrary(Paths) : null!;
            Assert.Empty(KeptBackups("automations"));
            held.Dispose();
            library.Reload();
            library.Reload();
        }
        finally { StoreDiagnostics.Error -= Listen; }
        var name = Path.GetFileName(Assert.Single(KeptBackups("automations")));
        Assert.Single(said, m => m.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public void Removing_the_data_takes_the_kept_backups_along_and_leaves_the_keys_with_a_word_about_them()
    {
        string[] kinds = ["values", "reminders", "folders", "automations", "snippets"];
        var good = kinds.ToDictionary(k => k, DamageWithGoodBackup);
        var keys = DamageWithGoodBackup("secrets");
        foreach (var kind in kinds) Open(kind).Dispose();
        var secrets = new DpapiSecretStore(Paths);
        var asideName = secrets.StartAgain();
        var legacyBeforeDamage = Paths.SecretsFile + ".before-damage-20261201-120000";
        File.WriteAllBytes(legacyBeforeDamage, keys);
        var names = kinds.ToDictionary(k => k, k => Path.GetFileName(Assert.Single(KeptBackups(k))));
        var stranger = Paths.RemindersFile + ".before-damage-mine";
        File.WriteAllText(stranger, "not the app's");

        var result = DataRemoval.BackupAndRemove(Paths, Path.Combine(_root, "docs"), new DateTime(2026, 12, 5));

        Assert.True(result.Completed);
        Assert.True(File.Exists(stranger));
        foreach (var kind in kinds)
        {
            Assert.DoesNotContain(names[kind], Directory.GetFiles(Path.GetDirectoryName(FileOf(kind))!).Select(Path.GetFileName));
            var copy = Assert.Single(Directory.GetFiles(result.BackupFolder!, names[kind], SearchOption.AllDirectories));
            Assert.Equal(good[kind], File.ReadAllBytes(copy));
        }
        var aside = Path.Combine(Path.GetDirectoryName(Paths.SecretsFile)!, asideName);
        var bakAside = Assert.Single(UnreadableKeys("secrets.dat.bak"));
        Assert.Equal(Damaged, File.ReadAllBytes(aside));
        Assert.Equal(keys, File.ReadAllBytes(bakAside));
        Assert.Equal(keys, File.ReadAllBytes(legacyBeforeDamage));
        Assert.Contains(result.Kept, k => k.Contains(asideName, StringComparison.Ordinal));
        Assert.Contains(result.Kept, k => k.Contains(Path.GetFileName(bakAside), StringComparison.Ordinal));
        Assert.Contains(result.Kept, k => k.Contains(Path.GetFileName(legacyBeforeDamage), StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(result.BackupFolder!, "secrets.dat*", SearchOption.AllDirectories));
    }
}
