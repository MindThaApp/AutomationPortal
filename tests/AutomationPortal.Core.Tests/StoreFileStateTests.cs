using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>
/// The per-PC store files (secrets.dat, saved-values.json, reminders.json, settings.json and the three purge states) in every state they
/// can be found in: locked, damaged, saved by a newer version, or holding fields this version doesn't know.
/// </summary>
public sealed class StoreFileStateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "state-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);

    private static byte[] Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return File.ReadAllBytes(file);
    }

    private static string[] Copies(string file) => Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".corrupt-*");

    // ---- secrets.dat --------------------------------------------------------------------------

    private static readonly byte[] SecretEntropy = Encoding.UTF8.GetBytes("Flowmate.Secrets.v1");

    private byte[] PutSecrets(string json, string? entropy = null)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var key = entropy is null ? SecretEntropy : Encoding.UTF8.GetBytes(entropy);
        File.WriteAllBytes(Paths.SecretsFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(json), key, DataProtectionScope.CurrentUser));
        return File.ReadAllBytes(Paths.SecretsFile);
    }

    private JsonNode ReadSecrets() =>
        JsonNode.Parse(ProtectedData.Unprotect(File.ReadAllBytes(Paths.SecretsFile), SecretEntropy, DataProtectionScope.CurrentUser))!;

    [Fact]
    public void Secrets_that_cant_be_decrypted_are_never_replaced()
    {
        // The same file as another Windows account would see it: whole, but not readable here.
        var original = PutSecrets("{\"a\":\"placeholder\"}", entropy: "someone else");
        var store = new DpapiSecretStore(Paths);

        Assert.Throws<LibraryException>(() => store.Get("a"));
        Assert.Throws<LibraryException>(() => store.Set("b", "placeholder"));
        Assert.Throws<LibraryException>(() => store.Remove("a"));
        Assert.Throws<LibraryException>(() => new DpapiSecretStore(Paths).Set("b", "placeholder"));

        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot));   // nothing made next to it either
    }

    [Fact]
    public void Secrets_that_decrypt_to_something_unreadable_are_never_replaced()
    {
        var original = PutSecrets("{\"a\":\"placeh");
        var store = new DpapiSecretStore(Paths);
        Assert.Throws<LibraryException>(() => store.Get("a"));
        Assert.Throws<LibraryException>(() => store.Set("b", "placeholder"));
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
    }

    [Fact]
    public void Secrets_from_a_newer_version_can_be_read_but_not_changed()
    {
        var original = PutSecrets("{\"schemaVersion\":2,\"a\":\"one\",\"b\":{\"value\":\"two\"}}");
        var store = new DpapiSecretStore(Paths);
        Assert.Equal("one", store.Get("a"));
        Assert.Throws<LibraryException>(() => store.Get("b"));   // there, but only the newer version can read it
        Assert.Null(store.Get("not there"));
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => store.Set("c", "three")).Message);
        Assert.Throws<LibraryException>(() => store.Remove("a"));
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
    }

    [Fact]
    public void Secrets_unknown_entries_are_kept()
    {
        PutSecrets("{\"a\":\"one\",\"future\":{\"kept\":true}}");
        var store = new DpapiSecretStore(Paths);
        store.Set("b", "two");
        store.Remove("a");
        var o = ReadSecrets();
        Assert.True((bool?)o["future"]?["kept"]);
        Assert.Equal("two", (string?)o["b"]);
        Assert.Null(o["a"]);
    }

    [Fact]
    public void Secrets_locked_reads_as_unknown_not_empty()
    {
        var original = PutSecrets("{\"a\":\"one\",\"b\":\"two\"}");
        var store = new DpapiSecretStore(Paths);
        using (Lock(Paths.SecretsFile))
        {
            Assert.Throws<LibraryException>(() => store.Get("a"));
            Assert.Throws<LibraryException>(() => store.Set("c", "three"));
            Assert.Throws<LibraryException>(() => store.Remove("a"));
        }
        Assert.Equal(original, File.ReadAllBytes(Paths.SecretsFile));
        store.Set("c", "three");
        Assert.Equal("one", store.Get("a"));
    }

    [Fact]
    public void Secret_values_never_reach_a_message()
    {
        var heard = new List<string>();
        void OnError(string m, Exception? ex) { lock (heard) heard.Add(m + ex); }
        StoreDiagnostics.Error += OnError;
        try
        {
            PutSecrets("{\"a\":\"canary-value\",\"b\":canary-value}");
            var store = new DpapiSecretStore(Paths);
            var unread = Assert.Throws<LibraryException>(() => store.Get("a")).ToString();
            lock (heard) heard.Add(unread);
            var refused = Assert.Throws<LibraryException>(() => store.Set("c", "canary-value")).ToString();
            lock (heard) heard.Add(refused);
        }
        finally { StoreDiagnostics.Error -= OnError; }
        lock (heard) Assert.DoesNotContain(heard, m => m.Contains("canary"));
    }

    // ---- saved-values.json --------------------------------------------------------------------

    [Fact]
    public void Saved_values_from_a_newer_version_can_be_read_but_not_changed()
    {
        var original = Put(Paths.SavedValuesFile, "{ \"schemaVersion\": 2, \"n\": [ { \"kind\": \"Number\", \"v\": 5 } ], \"odd\": [ { \"kind\": \"Hologram\" } ] }");
        var kv = new JsonKeyValueStore(Paths);
        Assert.NotNull(kv.Get("n"));
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => kv.Set("x", ContentValue.Text("1"))).Message);
        Assert.Throws<LibraryException>(() => kv.Remove("n"));
        Assert.Null(kv.Get("x"));
        Assert.NotNull(kv.Get("n"));
        Assert.Equal(original, File.ReadAllBytes(Paths.SavedValuesFile));
        Assert.Empty(Copies(Paths.SavedValuesFile));
    }

    [Fact]
    public void Saved_values_unknown_fields_are_kept()
    {
        Put(Paths.SavedValuesFile, "{ \"future\": { \"kept\": true }, \"n\": [ { \"kind\": \"Number\", \"v\": 5, \"unit\": \"cm\" } ] }");
        var kv = new JsonKeyValueStore(Paths);
        Assert.Equal(new[] { "n" }, kv.Keys);
        kv.Set("x", ContentValue.Text("1"));
        var o = JsonNode.Parse(File.ReadAllText(Paths.SavedValuesFile))!;
        Assert.True((bool?)o["future"]?["kept"]);
        Assert.Equal("cm", (string?)o["n"]![0]!["unit"]);
        Assert.Equal("1", (string?)o["x"]![0]!["v"]);
    }

    [Fact]
    public void Saved_value_in_an_unexpected_form_is_kept_and_copied_before_it_is_replaced()
    {
        Put(Paths.SavedValuesFile, "{ \"good\": [ { \"kind\": \"Number\", \"v\": 5 } ], \"bad\": [ { \"kind\": \"Date\", \"v\": \"not a date\" } ] }");
        var kv = new JsonKeyValueStore(Paths);
        Assert.NotNull(kv.Get("good"));
        kv.Set("x", ContentValue.Text("1"));
        Assert.Empty(Copies(Paths.SavedValuesFile));
        var o = JsonNode.Parse(File.ReadAllText(Paths.SavedValuesFile))!;
        Assert.Equal("not a date", (string?)o["bad"]![0]!["v"]);
        Assert.NotNull(o["good"]);

        var before = File.ReadAllBytes(Paths.SavedValuesFile);
        kv.Set("bad", ContentValue.Text("replaced"));
        Assert.Equal(before, File.ReadAllBytes(Assert.Single(Copies(Paths.SavedValuesFile))));
        Assert.Equal("replaced", new JsonKeyValueStore(Paths).Get("bad")!.AsText());
    }

    [Fact]
    public void Damaged_saved_values_are_copied_aside_before_a_save()
    {
        var damaged = Put(Paths.SavedValuesFile, "{ \"n\": [ {");
        var kv = new JsonKeyValueStore(Paths);
        kv.Set("x", ContentValue.Text("1"));
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(Paths.SavedValuesFile))));
        Assert.NotNull(new JsonKeyValueStore(Paths).Get("x"));
    }

    [Fact]
    public void Saved_values_locked_during_a_save_keep_the_file_and_the_old_value()
    {
        var kv = new JsonKeyValueStore(Paths);
        kv.Set("a", ContentValue.Text("old"));
        var original = File.ReadAllBytes(Paths.SavedValuesFile);
        using (Lock(Paths.SavedValuesFile))
            Assert.Throws<LibraryException>(() => kv.Set("a", ContentValue.Text("new")));
        Assert.Equal("old", kv.Get("a")!.AsText());
        Assert.Equal(original, File.ReadAllBytes(Paths.SavedValuesFile));
    }

    [Fact]
    public void Saved_values_written_by_another_copy_of_the_app_are_not_lost()
    {
        var app = new JsonKeyValueStore(Paths);
        app.Set("a", ContentValue.Text("1"));
        new JsonKeyValueStore(Paths).Set("b", ContentValue.Text("2"));   // the command line, say
        app.Set("c", ContentValue.Text("3"));
        Assert.Equal(new[] { "a", "b", "c" }, new JsonKeyValueStore(Paths).Keys.OrderBy(k => k));
    }

    // ---- reminders.json -----------------------------------------------------------------------

    private static string ReminderJson(DateTimeOffset when, string extra) =>
        "{ \"id\": \"" + Guid.NewGuid() + "\", \"when\": \"" + when.ToString("o") + "\", \"title\": \"r\"" + extra + " }";

    [Fact]
    public void Reminders_from_a_newer_version_are_listed_but_not_changed_and_missed_ones_dont_repeat()
    {
        var original = Put(Paths.RemindersFile, "[ " + ReminderJson(DateTimeOffset.Now.AddHours(3), ", \"schemaVersion\": 2, \"repeat\": \"daily\"") + ", "
            + ReminderJson(DateTimeOffset.Now.AddHours(-3), ", \"schemaVersion\": 2") + " ]");
        using var store = new ReminderStore(Paths);
        var fired = 0;
        store.Due += (_, _) => Interlocked.Increment(ref fired);
        store.Start();
        var r = Assert.Single(store.List());
        Assert.Contains("newer version", Assert.Throws<LibraryException>(() => store.Schedule(new Reminder { Title = "x", When = DateTimeOffset.Now.AddHours(1) })).Message);
        Assert.Throws<LibraryException>(() => store.Cancel(r.Id));
        Assert.Single(store.List());
        Thread.Sleep(300);
        Assert.Equal(0, fired);   // it can't be marked as shown, so it would come back at every start
        Assert.Equal(original, File.ReadAllBytes(Paths.RemindersFile));
    }

    [Fact]
    public void Reminders_unknown_fields_are_kept()
    {
        Put(Paths.RemindersFile, "[ " + ReminderJson(DateTimeOffset.Now.AddHours(3), ", \"repeat\": \"daily\"") + " ]");
        using var store = new ReminderStore(Paths);
        store.Schedule(new Reminder { Title = "x", When = DateTimeOffset.Now.AddHours(1) });
        Assert.Contains(JsonNode.Parse(File.ReadAllText(Paths.RemindersFile))!.AsArray(), i => (string?)i!["repeat"] == "daily");
    }

    [Fact]
    public void Damaged_reminders_are_copied_aside_before_a_save()
    {
        var damaged = Put(Paths.RemindersFile, "[ { \"id\"");
        using var store = new ReminderStore(Paths);
        store.Schedule(new Reminder { Title = "x", When = DateTimeOffset.Now.AddHours(1) });
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(Paths.RemindersFile))));
    }

    [Fact]
    public void Reminders_locked_during_a_save_keep_the_file_and_the_list()
    {
        using (var first = new ReminderStore(Paths)) first.Schedule(new Reminder { Title = "a", When = DateTimeOffset.Now.AddHours(1) });
        var original = File.ReadAllBytes(Paths.RemindersFile);
        using var store = new ReminderStore(Paths);
        using (Lock(Paths.RemindersFile))
        {
            Assert.Throws<LibraryException>(() => store.Schedule(new Reminder { Title = "b", When = DateTimeOffset.Now.AddHours(2) }));
            using var late = new ReminderStore(Paths);
            Assert.Throws<LibraryException>(() => late.Schedule(new Reminder { Title = "c", When = DateTimeOffset.Now.AddHours(2) }));
        }
        Assert.Equal("a", Assert.Single(store.List()).Title);
        Assert.Equal(original, File.ReadAllBytes(Paths.RemindersFile));
    }

    // ---- settings.json ------------------------------------------------------------------------

    [Fact]
    public void Settings_that_become_newer_while_the_app_runs_are_not_written_over()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.QuickRunHotkey = "Ctrl+1");
        var original = Put(Paths.SettingsFile, "{ \"settingsVersion\": " + (AppSettings.CurrentVersion + 1) + ", \"future\": 1 }");
        store.Update(s => s.QuickRunHotkey = "Ctrl+2");
        Assert.Equal(SettingsLoadProblem.NewerVersion, store.LoadProblem);
        Assert.Equal("Ctrl+2", store.Current.QuickRunHotkey);
        Assert.Equal(original, File.ReadAllBytes(Paths.SettingsFile));
    }

    [Fact]
    public void Damaged_settings_are_copied_aside_before_a_save()
    {
        var damaged = Put(Paths.SettingsFile, "{ \"theme\": ");
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, store.LoadProblem);
        store.Update(s => s.QuickRunHotkey = "Ctrl+1");
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(Paths.SettingsFile))));
    }

    // ---- purge-state.dat (Recently deleted, version history, file change records) ---------------

    /// <summary>One item that is long overdue for removal in one of the three folders that keep a purge state.</summary>
    private (string StateFile, string Item, Func<DateTimeOffset, int> Purge) Purger(string which)
    {
        var old = DateTimeOffset.Now.AddDays(-200);
        var b = new ShortcutBuilder("Old"); b.Add("flow.nothing");
        var s = b.Build();
        switch (which)
        {
            case "deleted":
                {
                    var bin = new RecentlyDeleted(Paths.DeletedFolder);
                    var source = Path.Combine(_root, "source.json");
                    Put(source, AutomationPortalJson.Serialize(s));
                    var entry = bin.Add(source, s.Id, "Old", 0, old);
                    return (Path.Combine(bin.Folder, "purge-state.dat"), Path.Combine(bin.Folder, entry.Key), bin.Purge);
                }
            case "versions":
                {
                    var versions = new ShortcutVersions(Paths.VersionsFolder);
                    versions.Keep(s.Id, Encoding.UTF8.GetBytes(AutomationPortalJson.Serialize(s)), old);
                    return (Path.Combine(versions.Folder, "purge-state.dat"), Path.Combine(versions.Folder, s.Id.ToString("D"), versions.List(s.Id)[0].Key), versions.Purge);
                }
            default:
                {
                    var journal = new FileJournal(Paths);
                    journal.Append("run1", new FileChange { Kind = FileChangeKind.Created, Path = "x" });
                    var file = Path.Combine(journal.Folder, "run1.jsonl");
                    File.SetLastWriteTimeUtc(file, old.UtcDateTime);
                    return (Path.Combine(journal.Folder, "purge-state.dat"), file, journal.Purge);
                }
        }
    }

    public static TheoryData<string> Purgers => new() { "deleted", "versions", "journal" };

    [Theory, MemberData(nameof(Purgers))]
    public void Purge_state_locked_removes_nothing_and_is_not_written(string which)
    {
        var (state, item, purge) = Purger(which);
        var now = DateTimeOffset.Now;
        Assert.Equal(0, purge(now));
        var original = File.ReadAllBytes(state);
        using (Lock(state)) Assert.Equal(0, purge(now.AddHours(30)));
        Assert.True(File.Exists(item));
        Assert.Equal(original, File.ReadAllBytes(state));
        Assert.Equal(1, purge(now.AddHours(31)));   // readable again: the note made at first still counts
    }

    [Theory, MemberData(nameof(Purgers))]
    public void Purge_state_damaged_removes_nothing_and_is_copied_aside(string which)
    {
        var (state, item, purge) = Purger(which);
        var now = DateTimeOffset.Now;
        purge(now);
        var damaged = Put(state, File.ReadAllText(state)[..^4]);
        Assert.Equal(0, purge(now.AddHours(30)));
        Assert.True(File.Exists(item));
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Copies(state))));
        Assert.Equal(0, purge(now.AddHours(31)));
        Assert.True(File.Exists(item));
        Assert.Equal(1, purge(now.AddHours(55)));
    }

    [Theory, MemberData(nameof(Purgers))]
    public void Purge_state_from_a_newer_version_removes_nothing_and_is_not_written(string which)
    {
        var (state, item, purge) = Purger(which);
        var now = DateTimeOffset.Now;
        purge(now);
        var o = JsonNode.Parse(File.ReadAllText(state))!.AsObject();
        o["schemaVersion"] = 2;
        var original = Put(state, o.ToJsonString());
        foreach (var hours in new[] { 30, 60, 90 }) Assert.Equal(0, purge(now.AddHours(hours)));
        Assert.True(File.Exists(item));
        Assert.Equal(original, File.ReadAllBytes(state));
    }

    [Theory, MemberData(nameof(Purgers))]
    public void Purge_state_unknown_fields_are_kept(string which)
    {
        var (state, _, purge) = Purger(which);
        var now = DateTimeOffset.Now;
        purge(now);
        var o = JsonNode.Parse(File.ReadAllText(state))!.AsObject();
        o["future"] = "kept";
        Put(state, o.ToJsonString());
        purge(now.AddHours(1));
        Assert.Equal("kept", (string?)JsonNode.Parse(File.ReadAllText(state))!["future"]);
    }

    [Theory, MemberData(nameof(Purgers))]
    public void Purge_note_without_a_time_never_counts_as_seen_long_ago(string which)
    {
        var (state, item, purge) = Purger(which);
        var now = DateTimeOffset.Now;
        purge(now);
        var text = File.ReadAllText(state);
        foreach (var name in new[] { "seenExpiredAt", "seenDueAt" }) text = text.Replace("\"" + name + "\"", "\"lost\"");
        Put(state, text);
        Assert.Equal(0, purge(now.AddHours(30)));
        Assert.True(File.Exists(item));
    }

    [Fact]
    public void Backup_without_a_journal_is_not_removed_at_first_sight_because_of_a_note_without_a_time()
    {
        var journal = new FileJournal(Paths);
        var copy = Path.Combine(journal.Folder, "orphan.backup", "a.txt");
        Put(copy, "copy");
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(copy)!, DateTime.UtcNow.AddDays(-9));
        Put(Path.Combine(journal.Folder, "purge-state.dat"), "{ \"orphan\": { } }");
        journal.Purge(DateTimeOffset.Now);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void Versions_note_is_not_added_to_a_state_from_a_newer_version()
    {
        var versions = new ShortcutVersions(Paths.VersionsFolder);
        var id = Guid.NewGuid();
        versions.Keep(id, Encoding.UTF8.GetBytes(AutomationPortalJson.Serialize(new Shortcut { Id = id, Name = "A" })), DateTimeOffset.Now);
        var state = Path.Combine(versions.Folder, "purge-state.dat");
        var original = Put(state, "{ \"schemaVersion\": 2, \"marks\": { }, \"removed\": { } }");
        Assert.Throws<LibraryException>(() => versions.MarkRemoved(id, DateTimeOffset.Now));
        Assert.Equal(original, File.ReadAllBytes(state));
    }
}
