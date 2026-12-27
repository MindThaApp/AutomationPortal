using System.Text;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>A stored choice for crash reports that can't be read counts as off; a real first start and a file without the key keep the default (on).</summary>
public sealed class CrashChoiceUnreadableTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string SettingsFile => Paths.SettingsFile;

    public CrashChoiceUnreadableTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // One byte per character, so \u00FF in a test text is the single byte 0xFF, which is never valid UTF-8.
    private static byte[] Raw(string text) => Encoding.Latin1.GetBytes(text);
    private void Write(string text) => File.WriteAllBytes(SettingsFile, Raw(text));
    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);

    private void AssertBytesAreKept(byte[] original) =>
        Assert.Contains(Directory.EnumerateFiles(Paths.RoamingRoot), f => File.ReadAllBytes(f).SequenceEqual(original));

    [Theory]
    [InlineData("{\"welcomeShown\":true,\"crashReportsChoice\":false")]                    // cut off
    [InlineData("{\"welcomeShown\":true,\"crashReportsCho")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"crashReportsChoice\":false,\"homeCity\":\"\\uD800\"}")]                // half an escaped character in a value
    [InlineData("{\"crashReportsChoice\":false,\"\\uD800\":1}")]                          // and in a name
    [InlineData("{\"crashReports\\uD800Choice\":false}")]
    [InlineData("{\"crashReportsChoice\":\"no\"}")]                                       // wrong type
    [InlineData("{\"crashReportsChoice\":fal\u00FFe}")]                                   // a byte that isn't UTF-8 in the value
    [InlineData("{\"welcomeShown\":true,\"crashReports\u00FFChoice\":false}")]            // and in the name
    [InlineData("{\"welcomeShown\":true,\"crashReportsChoice\":true")]                    // even when it said "on"
    public void A_damaged_file_means_off_now_and_after_another_setting_was_saved(string text)
    {
        Write(text);
        var store = new JsonSettingsStore(Paths);
        Assert.False(store.Current.SendCrashReports);
        AssertBytesAreKept(Raw(text));

        store.Update(s => s.Theme = ThemeSetting.Dark);
        store.Update(s => s.KeepRunningInTray = false);
        Assert.False(store.Current.SendCrashReports);

        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.False(next.SendCrashReports);
        Assert.False(next.CrashReportsChoice);
        AssertBytesAreKept(Raw(text));
    }

    [Theory]
    [InlineData("{\"homeCity\":\"Zzyzx\",\"crashReportsChoice\":fal")]
    [InlineData("{\"homeCity\":\"Zzyzx\",\"crashReports\u00FFChoice\":false}")]   // readable apart from one byte, and old enough to be moved forward at once
    public void Without_a_copy_a_damaged_file_is_never_written_and_changes_wait_in_memory(string text)
    {
        Write(text);
        var canCopy = false;
        var store = new JsonSettingsStore(Paths, null, null, (path, bytes) => canCopy && StoreFile.KeepCopy(path, bytes));
        Assert.Equal(SettingsFileNotice.NotSaved, store.Current.FileNotice);
        store.Update(s => s.Theme = ThemeSetting.Dark);
        store.Update(s => s.KeepRunningInTray = false);
        Assert.Equal(Raw(text), File.ReadAllBytes(SettingsFile));
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot));
        Assert.Equal(ThemeSetting.Dark, store.Current.Theme);
        Assert.False(store.Current.SendCrashReports);

        canCopy = true;
        store.Update(s => s.ShowAdvancedActions = true);
        store.Update(s => s.HideStartHere = true);
        Assert.Equal(text.EndsWith("fal", StringComparison.Ordinal) ? SettingsFileNotice.Defaults : SettingsFileNotice.DamagedInPart, store.Current.FileNotice);
        AssertBytesAreKept(Raw(text));
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.False(next.KeepRunningInTray);
        Assert.True(next.ShowAdvancedActions);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, next.CrashChoiceProblem);
        Assert.False(next.SendCrashReports);
    }

    [Fact]
    public void Two_damaged_files_in_one_second_are_both_kept()
    {
        for (var i = 0; i < 3; i++) Assert.True(StoreFile.KeepCopy(SettingsFile, [(byte)(i % 2)]));
        Assert.Equal(2, Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*").Length);
        AssertBytesAreKept([0]);
        AssertBytesAreKept([1]);
    }

    [Fact]
    public void Turning_reports_on_after_damage_counts_at_once_and_on_the_next_start()
    {
        Write("{\"crashReportsChoice\":fal");
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.SendCrashReports = true);
        Assert.True(store.Current.SendCrashReports);
        Assert.True(new JsonSettingsStore(Paths).Current.SendCrashReports);
        AssertBytesAreKept(Raw("{\"crashReportsChoice\":fal"));
    }

    [Fact]
    public void A_bad_byte_that_costs_the_choice_is_logged_without_what_the_file_holds()
    {
        Write("{\"crashReports\u00FFChoice\":false,\"homeCity\":\"Zzyzx\"}");
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Listen(string message, Exception? ex) => said.Enqueue(message + ex);
        StoreDiagnostics.Error += Listen;
        JsonSettingsStore store;
        try { store = new JsonSettingsStore(Paths); }
        finally { StoreDiagnostics.Error -= Listen; }
        Assert.Equal("Zzyzx", store.Current.HomeCity);
        Assert.Equal(SettingsFileNotice.DamagedInPart, store.Current.FileNotice);   // the user's line, in their language
        Assert.Contains("aren't UTF-8", store.LoadError);
        Assert.Contains("Crash reports are off", store.LoadError);
        Assert.DoesNotContain("Zzyzx", store.LoadError);
        Assert.DoesNotContain(said, m => m.Contains("Zzyzx") || m.Contains("aren't UTF-8"));   // the English detail is for the log only
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void A_bad_byte_elsewhere_is_damage_too_and_never_reaches_the_backup(string stored)
    {
        var damaged = Raw("{\"crashReportsChoice\":" + stored + ",\"homeCity\":\"M\u00FFnchen\",\"theme\":\"dark\",\"settingsVersion\":1}");
        var good = Raw("{\"crashReportsChoice\":true,\"homeCity\":\"Zzyzx\",\"settingsVersion\":1}");
        File.WriteAllBytes(SettingsFile, damaged);
        File.WriteAllBytes(SettingsFile + ".bak", good);
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsFileNotice.DamagedInPart, store.Current.FileNotice);
        Assert.Contains("aren't UTF-8", store.LoadError);
        Assert.DoesNotContain("reports are off", store.LoadError);

        store.Update(s => s.HideStartHere = true);
        Assert.Equal(good, File.ReadAllBytes(SettingsFile + ".bak"));   // the first save leaves the backup alone
        var first = File.ReadAllBytes(SettingsFile);
        store.Update(s => s.KeepRunningInTray = false);
        Assert.Equal(first, File.ReadAllBytes(SettingsFile + ".bak"));   // the second one puts the file that was written and read back there
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*"))));
        foreach (var s in new[] { store.Current, new JsonSettingsStore(Paths).Current })
        {
            Assert.Equal(stored == "true", s.CrashReportsChoice);
            Assert.Equal(stored == "true", s.SendCrashReports);
            Assert.False(s.CrashChoiceLost);
            Assert.Equal(ThemeSetting.Dark, s.Theme);
            Assert.True(s.HideStartHere);
        }
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void A_bad_byte_elsewhere_without_a_copy_writes_nothing_and_keeps_the_choice(string stored)
    {
        var damaged = Raw("{\"crashReportsChoice\":" + stored + ",\"homeCity\":\"M\u00FFnchen\",\"settingsVersion\":1}");
        File.WriteAllBytes(SettingsFile, damaged);
        var canCopy = false;
        var store = new JsonSettingsStore(Paths, null, null, (path, bytes) => canCopy && StoreFile.KeepCopy(path, bytes));
        Assert.Equal(SettingsFileNotice.NotSaved, store.Current.FileNotice);
        var decided = new List<bool>();
        store.CrashReportsDecided += decided.Add;
        store.Update(s => s.HideStartHere = true);
        Assert.Equal(damaged, File.ReadAllBytes(SettingsFile));
        canCopy = true;
        store.Update(s => s.Theme = ThemeSetting.Dark);

        Assert.All(decided, on => Assert.Equal(stored == "true", on));   // reading the file again changes nothing about reports
        Assert.Equal(stored == "true", store.Current.SendCrashReports);
        AssertBytesAreKept(damaged);
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(stored == "true", next.SendCrashReports);
        Assert.True(next.HideStartHere);
        Assert.Equal(ThemeSetting.Dark, next.Theme);
    }

    [Fact]
    public void A_bad_byte_elsewhere_keeps_the_choice_and_the_other_settings()
    {
        Write("{\"crashReportsChoice\":true,\"homeCity\":\"M\u00FFnchen\",\"theme\":\"dark\"}");
        var s = new JsonSettingsStore(Paths).Current;
        Assert.True(s.SendCrashReports);
        Assert.Equal(ThemeSetting.Dark, s.Theme);
    }

    [Theory]
    [InlineData("{\"crashReportsChoice\":false}", false)]
    [InlineData("{\"crashReportsChoice\":true}", true)]
    [InlineData("{\"welcomeShown\":true}", true)]
    [InlineData("{\"crashReportsChoice\":null}", true)]
    public void A_readable_file_decides_as_before(string text, bool on)
    {
        Write(text);
        Assert.Equal(on, new JsonSettingsStore(Paths).Current.SendCrashReports);
    }

    [Theory]
    [InlineData("{\"crashChoiceLost\":true}")]
    [InlineData("{\"crashChoiceLost\":true,\"crashReportsChoice\":false}")]
    [InlineData("{\"crashChoiceLost\":true,\"crashReportsChoice\":true}")]
    public void A_choice_marked_as_lost_means_off_until_a_new_one(string text)
    {
        Write(text);
        var store = new JsonSettingsStore(Paths);
        Assert.False(store.Current.SendCrashReports);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, store.Current.CrashChoiceProblem);
        store.Update(s => s.SendCrashReports = true);
        Assert.True(new JsonSettingsStore(Paths).Current.SendCrashReports);
        Assert.DoesNotContain("crashChoiceLost", File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void The_mark_alone_means_off()
    {
        var s = new AppSettings { CrashReportsChoice = true, CrashChoiceLost = true };
        Assert.False(s.SendCrashReports);
        s.SendCrashReports = true;
        Assert.True(s.SendCrashReports);
    }

    [Fact]
    public void A_lock_neither_sets_nor_clears_the_mark()
    {
        foreach (var lost in new[] { true, false })
        {
            Write(lost ? "{\"crashReportsChoice\":false,\"crashChoiceLost\":true}" : "{\"crashReportsChoice\":false}");
            JsonSettingsStore store;
            using (Lock(SettingsFile)) store = new JsonSettingsStore(Paths);
            store.Update(s => { s.Theme = ThemeSetting.Dark; s.SendCrashReports = true; });
            Assert.Equal(CrashChoiceProblem.CantOpen, store.Current.CrashChoiceProblem);
            var next = new JsonSettingsStore(Paths).Current;
            Assert.Equal(ThemeSetting.Dark, next.Theme);
            Assert.Equal(lost, next.CrashChoiceLost);
            Assert.False(next.SendCrashReports);
        }
    }

    [Fact]
    public void A_file_without_a_lost_choice_never_mentions_it()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.SendCrashReports = false);
        Assert.DoesNotContain("crashChoiceLost", File.ReadAllText(SettingsFile));
        Assert.Equal(CrashChoiceProblem.None, new JsonSettingsStore(Paths).Current.CrashChoiceProblem);
    }

    [Fact]
    public void A_first_start_keeps_the_default()
    {
        var store = new JsonSettingsStore(Paths);
        Assert.True(store.Current.SendCrashReports);
        Assert.Null(store.Current.CrashReportsChoice);
        store.Update(s => s.WelcomeShown = true);
        Assert.Null(new JsonSettingsStore(Paths).Current.CrashReportsChoice);
        Assert.True(new JsonSettingsStore(AutomationPortalPaths.ForRoot(Path.Combine(_root, "no-folder-yet"))).Current.SendCrashReports);
    }

    [Theory]
    [InlineData(".bak", "{\"crashReportsChoice\":false}")]
    [InlineData(".bak", "{\"crashReportsChoice\":true,\"theme\":\"light\"}")]
    [InlineData(".bak", "{\"cut")]
    [InlineData(".corrupt-20260102-030405", "{\"cut")]
    public void A_missing_file_with_an_earlier_one_next_to_it_is_no_first_start(string suffix, string text)
    {
        File.WriteAllBytes(SettingsFile + suffix, Raw(text));
        var store = new JsonSettingsStore(Paths);
        Assert.False(store.Current.SendCrashReports);

        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.False(new JsonSettingsStore(Paths).Current.SendCrashReports);
        Assert.Equal(Raw(text), File.ReadAllBytes(SettingsFile + suffix));
    }

    [Fact]
    public void A_missing_file_with_a_locked_backup_writes_nothing_until_the_backup_can_be_read()
    {
        File.WriteAllBytes(SettingsFile + ".bak", Raw("{\"crashReportsChoice\":true,\"homeCity\":\"Zzyzx\"}"));
        JsonSettingsStore store;
        using (Lock(SettingsFile + ".bak"))
        {
            store = new JsonSettingsStore(Paths, _ => { });
            Assert.Equal(CrashChoiceProblem.CantOpen, store.Current.CrashChoiceProblem);
            store.Update(s => s.Theme = ThemeSetting.Dark);
            Assert.False(File.Exists(SettingsFile));
        }
        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.False(store.Current.SendCrashReports);
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal("Zzyzx", next.HomeCity);
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, next.CrashChoiceProblem);
        Assert.False(next.SendCrashReports);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    public void A_missing_file_goes_on_from_its_backup_with_reports_off(string stored)
    {
        var text = "{\"crashReportsChoice\":" + stored + ",\"homeCity\":\"Zzyzx\",\"libraryFolder\":\"X:\\\\MyLibrary\",\"settingsVersion\":1}";
        File.WriteAllBytes(SettingsFile + ".bak", Raw(text));
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsFileNotice.FromBackup, store.Current.FileNotice);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, store.Current.CrashChoiceProblem);

        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.Equal(Raw(text), File.ReadAllBytes(SettingsFile + ".bak"));   // the first save leaves the backup alone
        store.Update(s => s.KeepRunningInTray = false);
        Assert.Contains("Zzyzx", File.ReadAllText(SettingsFile + ".bak"));   // the second one has a good file to put there
        Assert.Contains("dark", File.ReadAllText(SettingsFile + ".bak"), StringComparison.OrdinalIgnoreCase);

        var again = new JsonSettingsStore(Paths);
        Assert.Equal("Zzyzx", again.Current.HomeCity);
        Assert.Equal(@"X:\MyLibrary", again.Current.LibraryFolder);
        Assert.Equal(ThemeSetting.Dark, again.Current.Theme);
        Assert.False(again.Current.KeepRunningInTray);
        Assert.False(again.Current.SendCrashReports);
        Assert.Equal(SettingsFileNotice.None, again.Current.FileNotice);
        again.Update(s => s.SendCrashReports = true);
        Assert.True(new JsonSettingsStore(Paths).Current.SendCrashReports);
    }

    [Theory]
    [InlineData("perShortcut", LinkMode.Ask)]
    [InlineData("never", LinkMode.Never)]
    public void A_backup_does_not_bring_back_access_that_may_have_been_taken_away(string links, LinkMode expected)
    {
        var (never, trusted) = (Guid.NewGuid(), Guid.NewGuid());
        File.WriteAllText(SettingsFile + ".bak", $$"""
            {"shareWithPortalApps":true,"linksMode":"{{links}}","linkTrustedShortcutIds":["{{trusted}}"],"allowedCallers":["filesportal"],
             "allowedCallerShortcuts":["filesportal|x"],"shortcutLinkModes":{"{{never}}":"never","{{trusted}}":"perShortcut"},"homeCity":"Zzyzx","settingsVersion":1}
            """);
        var s = new JsonSettingsStore(Paths).Current;
        Assert.Equal("Zzyzx", s.HomeCity);
        Assert.False(s.ShareWithPortalApps);
        Assert.Equal(expected, s.LinksMode);
        Assert.Equal([never.ToString("D")], s.ShortcutLinkModes.Keys);
        Assert.Empty(s.LinkTrustedShortcutIds);
        Assert.Empty(s.AllowedCallers);
        Assert.Empty(s.AllowedCallerShortcuts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_damaged_file_goes_on_from_its_backup_with_reports_off(bool copyWorksAtStart)
    {
        var damaged = Raw("{\"homeCity\":\"Zzy");
        var good = Raw("{\"crashReportsChoice\":true,\"homeCity\":\"Zzyzx\",\"libraryFolder\":\"X:\\\\MyLibrary\",\"settingsVersion\":1}");
        File.WriteAllBytes(SettingsFile, damaged);
        File.WriteAllBytes(SettingsFile + ".bak", good);
        var canCopy = copyWorksAtStart;
        var store = new JsonSettingsStore(Paths, null, null, (path, bytes) => canCopy && StoreFile.KeepCopy(path, bytes));
        Assert.Equal(copyWorksAtStart ? SettingsFileNotice.DamagedFromBackup : SettingsFileNotice.NotSavedFromBackup, store.Current.FileNotice);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, store.Current.CrashChoiceProblem);
        Assert.Equal("Zzyzx", store.Current.HomeCity);
        Assert.DoesNotContain("efaults", store.LoadError);
        if (!copyWorksAtStart)
        {
            store.Update(s => s.HideStartHere = true);
            Assert.Equal(damaged, File.ReadAllBytes(SettingsFile));
            canCopy = true;
        }

        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.Equal(good, File.ReadAllBytes(SettingsFile + ".bak"));   // the first save leaves the backup alone
        Assert.Equal(SettingsFileNotice.DamagedFromBackup, store.Current.FileNotice);
        store.Update(s => s.KeepRunningInTray = false);

        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal("Zzyzx", next.HomeCity);
        Assert.Equal(@"X:\MyLibrary", next.LibraryFolder);
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.False(next.KeepRunningInTray);
        Assert.Equal(!copyWorksAtStart, next.HideStartHere);
        Assert.False(next.SendCrashReports);
        Assert.Equal(CrashChoiceProblem.DamagedOrMissing, next.CrashChoiceProblem);
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*"))));
    }

    [Fact]
    public void A_damaged_file_with_a_locked_backup_writes_nothing_until_the_backup_can_be_read()
    {
        var damaged = Raw("{\"homeCity\":\"Zzy");
        File.WriteAllBytes(SettingsFile, damaged);
        File.WriteAllBytes(SettingsFile + ".bak", Raw("{\"homeCity\":\"Zzyzx\"}"));
        JsonSettingsStore store;
        using (Lock(SettingsFile + ".bak"))
        {
            store = new JsonSettingsStore(Paths, _ => { });
            store.Update(s => s.Theme = ThemeSetting.Dark);
            Assert.Equal(CrashChoiceProblem.CantOpen, store.Current.CrashChoiceProblem);
            Assert.Equal(damaged, File.ReadAllBytes(SettingsFile));
        }
        store.Update(s => s.Theme = ThemeSetting.Dark);
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal("Zzyzx", next.HomeCity);
        Assert.False(next.SendCrashReports);
        AssertBytesAreKept(damaged);
    }

    [Theory]
    [InlineData("{\"homeCity\":\"Zzyzx\",\"settingsVersion\":99}")]
    [InlineData("{\"theme\":{\"new\":1},\"settingsVersion\":99}")]   // this version can't read it
    public void A_backup_from_a_newer_version_is_never_overwritten(string text)
    {
        File.WriteAllBytes(SettingsFile + ".bak", Raw(text));
        for (var start = 0; start < 2; start++)
        {
            var store = new JsonSettingsStore(Paths);
            Assert.False(store.Current.SendCrashReports);
            store.Update(s => s.KeepRunningInTray = false);
            store.Update(s => s.HideStartHere = true);
        }
        Assert.Equal(Raw(text), File.ReadAllBytes(SettingsFile + ".bak"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_damaged_backup_is_replaced_only_after_it_was_copied(bool canCopy)
    {
        var text = Raw("{\"homeCity\":\"Zzy");
        File.WriteAllBytes(SettingsFile + ".bak", text);
        var store = new JsonSettingsStore(Paths, null, null, (path, bytes) => canCopy && StoreFile.KeepCopy(path, bytes));
        for (var i = 0; i < 3; i++) store.Update(s => s.HomeCity = "x");
        AssertBytesAreKept(text);
        Assert.Equal(!canCopy, File.ReadAllBytes(SettingsFile + ".bak").SequenceEqual(text));
        Assert.Equal("x", new JsonSettingsStore(Paths).Current.HomeCity);
    }

    [Fact]
    public async Task A_short_lock_is_waited_out()
    {
        Write("{\"crashReportsChoice\":true,\"theme\":\"dark\"}");
        var held = Lock(SettingsFile);
        try
        {
            var release = Task.Run(async () => { await Task.Delay(60); held.Dispose(); });
            var store = new JsonSettingsStore(Paths);
            await release;
            Assert.Null(store.LoadError);
            Assert.True(store.Current.SendCrashReports);
            Assert.Equal(ThemeSetting.Dark, store.Current.Theme);
        }
        finally { held.Dispose(); }
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void A_locked_file_means_off_for_this_run_and_the_stored_choice_is_never_changed(string stored)
    {
        var text = "{\"crashReportsChoice\":" + stored + ",\"libraryFolder\":\"D:\\\\MyLibrary\",\"settingsVersion\":" + AppSettings.CurrentVersion + "}";
        Write(text);
        JsonSettingsStore store;
        using (Lock(SettingsFile))
        {
            store = new JsonSettingsStore(Paths);
            Assert.False(store.Current.SendCrashReports);
            store.Update(s => s.SendCrashReports = true);
            Assert.False(store.Current.SendCrashReports);
        }
        Assert.Equal(Raw(text), File.ReadAllBytes(SettingsFile));

        // Readable again: the real settings come back, the choice in the file stays as it was, and this run stays off.
        store.Update(s => { s.Theme = ThemeSetting.Dark; s.SendCrashReports = stored != "true"; });
        Assert.Equal(@"D:\MyLibrary", store.Current.LibraryFolder);
        Assert.False(store.Current.SendCrashReports);

        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(@"D:\MyLibrary", next.LibraryFolder);
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.Equal(stored == "true", next.SendCrashReports);
        AssertBytesAreKept(Raw(text));
    }

    [Fact]
    public void A_file_that_was_locked_and_then_disappeared_is_no_first_start()
    {
        Write("{\"crashReportsChoice\":false}");
        JsonSettingsStore store;
        using (Lock(SettingsFile)) store = new JsonSettingsStore(Paths);
        File.Delete(SettingsFile);
        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.False(store.Current.SendCrashReports);
        Assert.False(new JsonSettingsStore(Paths).Current.SendCrashReports);
    }
}
