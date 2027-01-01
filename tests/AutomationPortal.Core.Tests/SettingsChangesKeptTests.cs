using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Changes made while settings.json can't be written reach the file later, on top of what it holds, and nobody else's file is lost.</summary>
public sealed class SettingsChangesKeptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string SettingsFile => Paths.SettingsFile;
    private string BackupFile => Paths.SettingsFile + ".bak";

    public SettingsChangesKeptTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private const string Damaged = "{\"homeCity\":\"Zzy";
    private const string Good = "{\"libraryFolder\":\"X:\\\\MyLibrary\",\"favoriteActionIds\":[\"a\"],\"homeCity\":\"Zzyzx\",\"crashReportsChoice\":true,\"settingsVersion\":1}";

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);
    private string[] Copies() => Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*");
    private JsonSettingsStore Restarted() => new(Paths);
    private JsonSettingsStore WithoutCopies(Func<bool>? canCopy = null) =>
        new(Paths, null, null, (path, bytes) => canCopy?.Invoke() == true && StoreFile.KeepCopy(path, bytes));

    [Theory]
    [InlineData(true)]    // the next change finds the file open again
    [InlineData(false)]   // or the try in between, or at exit
    public void Changes_made_during_a_lock_are_saved_in_order_on_top_of_the_file(bool byAChange)
    {
        File.WriteAllText(SettingsFile, Good);
        JsonSettingsStore store;
        using (Lock(SettingsFile))
        {
            store = new JsonSettingsStore(Paths, _ => { });
            Assert.Equal(SettingsFileNotice.CantOpen, store.Current.FileNotice);
            store.Update(s => s.Theme = ThemeSetting.Light);
            store.Update(s => s.FavoriteActionIds.Add("b"));
            store.Update(s => s.KeepRunningInTray = false);
            store.Update(s => s.Theme = ThemeSetting.Dark);
            Assert.Equal(ThemeSetting.Dark, store.Current.Theme);
            Assert.False(store.SaveWaiting());
            Assert.False(store.ChangesAreSaved);
        }
        Assert.Equal(Good, File.ReadAllText(SettingsFile));

        if (byAChange) store.Update(s => s.HideStartHere = true);
        else Assert.True(store.SaveWaiting());

        Assert.True(store.ChangesAreSaved);
        Assert.Equal(SettingsFileNotice.None, store.Current.FileNotice);
        foreach (var s in new[] { store.Current, Restarted().Current })
        {
            Assert.Equal(ThemeSetting.Dark, s.Theme);
            Assert.Equal(new[] { "a", "b" }, s.FavoriteActionIds);   // once
            Assert.False(s.KeepRunningInTray);
            Assert.Equal(byAChange, s.HideStartHere);
            Assert.Equal("Zzyzx", s.HomeCity);
            Assert.Equal(@"X:\MyLibrary", s.LibraryFolder);
        }
        Assert.False(store.Current.SendCrashReports);
        Assert.True(Restarted().Current.SendCrashReports);

        store.Update(s => s.FavoriteActionIds.Remove("b"));   // what was made again isn't made a third time
        store.Update(s => s.ShowAdvancedActions = true);
        Assert.Equal(new[] { "a" }, Restarted().Current.FavoriteActionIds);
    }

    [Fact]
    public void A_lock_without_changes_ends_with_the_file_as_it_was_and_its_settings_in_use()
    {
        File.WriteAllText(SettingsFile, Good);
        JsonSettingsStore store;
        using (Lock(SettingsFile)) store = new JsonSettingsStore(Paths, _ => { });
        var changed = 0;
        store.Changed += (_, _) => changed++;
        Assert.True(store.SaveWaiting());
        Assert.Equal(1, changed);
        Assert.Equal("Zzyzx", store.Current.HomeCity);
        Assert.Equal(SettingsFileNotice.None, store.Current.FileNotice);
        Assert.Equal(Good, File.ReadAllText(SettingsFile));
        Assert.True(store.SaveWaiting());   // nothing left to do
        Assert.Equal(1, changed);
    }

    [Fact]
    public void A_change_that_could_not_be_saved_is_announced_once_and_the_tries_after_it_are_silent()
    {
        File.WriteAllText(SettingsFile, Good);
        var store = Restarted();
        int failed = 0, changed = 0;
        store.SaveFailed += () => failed++;
        store.Changed += (_, _) => changed++;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.NotNull(Record.Exception(() => store.Update(s => s.HideStartHere = true)));
            Assert.Equal(1, failed);
            for (var i = 0; i < 3; i++) Assert.False(store.SaveWaiting());
            Assert.Equal(1, failed);
            Assert.Equal(1, changed);   // it counts for this run
        }
        Assert.True(store.SaveWaiting());
        Assert.Equal(1, changed);
        store.Update(s => s.KeepRunningInTray = false);
        Assert.Equal(1, failed);
        Assert.Equal(2, changed);
        Assert.True(Restarted().Current.HideStartHere);
    }

    [Fact]
    public void A_theme_that_could_not_be_saved_is_announced_outside_the_lock_and_a_failing_listener_does_not_hide_why()
    {
        var store = new JsonSettingsStore(Paths, null, null, null, (_, _, _) => throw new IOException("disk full"));
        var heard = new List<string>();
        store.SaveFailed += () => heard.Add("not saved");
        store.Changed += (_, s) =>
        {
            Assert.True(Task.Run(() => store.Current).Wait(TimeSpan.FromSeconds(10)));   // another thread can read the settings meanwhile
            heard.Add(s.Theme.ToString());
            throw new InvalidOperationException("the listener");
        };
        var error = Record.Exception(() => store.Update(s => s.Theme = ThemeSetting.Dark));
        Assert.Equal("disk full", Assert.IsType<IOException>(error).Message);
        Assert.Equal(new[] { "not saved", "Dark" }, heard);
        Assert.Equal(ThemeSetting.Dark, store.Current.Theme);
    }

    private static void MoveLibrary(AppSettings s) { s.LibraryFolder = @"X:\New"; s.AutomationsPaused = true; }

    [Theory]
    [InlineData("in use", true)]
    [InlineData("in use", false)]
    [InlineData("disk full", true)]
    [InlineData("disk full", false)]
    public void A_change_that_only_counts_when_saved_is_gone_after_a_failed_save_and_the_others_still_wait(string why, bool othersWait)
    {
        File.WriteAllText(SettingsFile, Good);
        var full = why == "disk full";
        var store = new JsonSettingsStore(Paths, null, null, null, (path, text, backup) =>
        {
            if (full) throw new IOException("disk full");
            StoreFile.WriteText(path, text, backup);
        });
        using (full ? null : new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (othersWait) Assert.NotNull(Record.Exception(() => store.Update(s => s.HideStartHere = true)));
            int failed = 0, changed = 0;
            var decided = new List<bool>();
            store.SaveFailed += () => failed++;
            store.Changed += (_, _) => changed++;
            store.CrashReportsDecided += decided.Add;
            Assert.True(Record.Exception(() => store.UpdateIfSaved(MoveLibrary)) is IOException or UnauthorizedAccessException);
            Assert.Equal((othersWait ? 1 : 0, 0), (failed, changed));
            Assert.Empty(decided);
            Assert.Equal(@"X:\MyLibrary", store.Current.LibraryFolder);
            Assert.False(store.Current.AutomationsPaused);
            Assert.Equal(othersWait, store.Current.HideStartHere);
            Assert.Equal(!othersWait, store.SaveWaiting());
        }
        full = false;
        Assert.True(store.SaveWaiting());   // the timer, or the exit
        store.Update(s => s.KeepRunningInTray = false);
        var next = Restarted().Current;
        Assert.Equal(@"X:\MyLibrary", next.LibraryFolder);
        Assert.False(next.AutomationsPaused);
        Assert.Equal(othersWait, next.HideStartHere);
        Assert.True(next.SendCrashReports);
    }

    [Theory]
    [InlineData(true)]    // locked since the start
    [InlineData(false)]   // damaged, and it can't be copied
    public void A_change_that_only_counts_when_saved_does_not_wait_for_a_file_that_cannot_be_used(bool locked)
    {
        File.WriteAllText(SettingsFile, locked ? Good : Damaged);
        var canCopy = locked;
        JsonSettingsStore store;
        var changed = 0;
        using (locked ? Lock(SettingsFile) : null)
        {
            store = new JsonSettingsStore(Paths, _ => { }, null, (path, bytes) => canCopy && StoreFile.KeepCopy(path, bytes));
            store.Update(s => s.HideStartHere = true);
            store.Changed += (_, _) => changed++;
            var before = store.Current;
            Assert.NotEmpty(Assert.IsType<IOException>(Record.Exception(() => store.UpdateIfSaved(MoveLibrary))).Message);
            Assert.Same(before, store.Current);
            Assert.Null(store.Current.LibraryFolder);
            Assert.False(store.Current.AutomationsPaused);
            Assert.False(store.Current.SendCrashReports);
            Assert.Equal(0, changed);
        }
        canCopy = true;
        Assert.True(store.SaveWaiting());
        var next = Restarted().Current;
        Assert.Equal(locked ? @"X:\MyLibrary" : null, next.LibraryFolder);
        Assert.False(next.AutomationsPaused);
        Assert.True(next.HideStartHere);
        Assert.Equal(locked, next.SendCrashReports);   // the choice in the file stays as it was
    }

    [Fact]
    public void A_change_that_only_counts_when_saved_takes_along_what_waited_and_is_announced_once()
    {
        File.WriteAllText(SettingsFile, Good);
        JsonSettingsStore store;
        using (Lock(SettingsFile))
        {
            store = new JsonSettingsStore(Paths, _ => { });
            store.Update(s => s.HideStartHere = true);
        }
        var changed = 0;
        store.Changed += (_, _) => changed++;
        store.UpdateIfSaved(MoveLibrary);
        Assert.Equal(1, changed);
        foreach (var s in new[] { store.Current, Restarted().Current })
        {
            Assert.Equal(@"X:\New", s.LibraryFolder);
            Assert.True(s.AutomationsPaused);
            Assert.True(s.HideStartHere);
            Assert.Equal("Zzyzx", s.HomeCity);
        }
        Assert.True(Restarted().Current.SendCrashReports);
    }

    [Fact]
    public void The_crash_report_choice_cannot_be_changed_on_the_way_that_may_be_taken_back()
    {
        File.WriteAllText(SettingsFile, Good);
        var store = Restarted();
        Assert.Throws<ArgumentException>(() => store.UpdateIfSaved(s => s.SendCrashReports = false));
        Assert.True(store.Current.SendCrashReports);
        Assert.Equal(Good, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void Tries_on_a_damaged_file_that_still_has_no_copy_are_silent()
    {
        File.WriteAllText(SettingsFile, Damaged);
        var canCopy = false;
        var store = WithoutCopies(() => canCopy);
        store.Update(s => s.HideStartHere = true);
        int changed = 0, decided = 0;
        store.Changed += (_, _) => changed++;
        store.CrashReportsDecided += _ => decided++;
        for (var i = 0; i < 3; i++) Assert.False(store.SaveWaiting());
        Assert.Equal((0, 0), (changed, decided));
        Assert.Equal(SettingsFileNotice.NotSaved, store.Current.FileNotice);
        Assert.True(store.Current.HideStartHere);
        Assert.Equal(Damaged, File.ReadAllText(SettingsFile));

        canCopy = true;
        Assert.True(store.SaveWaiting());
        Assert.Equal(1, changed);
        Assert.Equal(Damaged, File.ReadAllText(Assert.Single(Copies())));
        Assert.True(Restarted().Current.HideStartHere);
        Assert.False(Restarted().Current.SendCrashReports);
    }

    [Fact]
    public void The_try_at_exit_does_not_wait()
    {
        File.WriteAllText(SettingsFile, Good);
        var waits = 0;
        using var held = Lock(SettingsFile);
        var store = new JsonSettingsStore(Paths, _ => waits++);
        store.Update(s => s.HideStartHere = true);
        waits = 0;
        Assert.False(store.SaveWaiting());
        Assert.Equal(0, waits);
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(true, "false")]
    [InlineData(true, null)]
    [InlineData(false, "true")]
    [InlineData(false, "false")]
    [InlineData(false, null)]
    [InlineData(null, "true")]
    [InlineData(null, "false")]
    [InlineData(null, null)]
    public void After_a_repair_only_a_choice_of_this_run_turns_reports_on(bool? user, string? stored)
    {
        File.WriteAllText(SettingsFile, Damaged);
        var store = WithoutCopies();
        var decided = new List<bool>();
        store.CrashReportsDecided += decided.Add;
        store.Update(s => s.HideStartHere = true);
        if (user is { } on)
        {
            store.Update(s => s.SendCrashReports = !on);
            store.Update(s => s.SendCrashReports = on);
            Assert.Equal(on, store.Current.SendCrashReports);
        }
        Assert.Equal(Damaged, File.ReadAllText(SettingsFile));

        File.WriteAllText(SettingsFile, "{\"homeCity\":\"Zzyzx\"," + (stored is null ? "" : "\"crashReportsChoice\":" + stored + ",") + "\"settingsVersion\":1}");
        store.Update(s => s.Theme = ThemeSetting.Dark);

        bool? kept = stored is null ? null : stored == "true";
        Assert.Equal(user ?? false, store.Current.SendCrashReports);   // nothing read from the file turns reports on in the middle of a run
        Assert.Equal(user is null && kept != false ? CrashChoiceProblem.DamagedOrMissing : CrashChoiceProblem.None, store.Current.CrashChoiceProblem);
        Assert.Equal(store.Current.SendCrashReports, decided[^1]);
        var next = Restarted().Current;
        Assert.Equal(user ?? kept, next.CrashReportsChoice);
        Assert.Equal(user ?? kept ?? true, next.SendCrashReports);
        Assert.Equal("Zzyzx", next.HomeCity);
        Assert.True(next.HideStartHere);
        Assert.Equal(ThemeSetting.Dark, next.Theme);
    }

    [Fact]
    public void When_the_file_is_back_but_cannot_be_written_everyone_still_hears_what_counts_now()
    {
        File.WriteAllText(SettingsFile, Damaged);
        var store = WithoutCopies();
        store.Update(s => s.HideStartHere = true);
        File.WriteAllText(SettingsFile, "{\"crashReportsChoice\":true,\"homeCity\":\"Zzyzx\",\"settingsVersion\":1}");
        var decided = new List<bool>();
        AppSettings? heard = null;
        store.CrashReportsDecided += decided.Add;
        store.Changed += (_, s) => heard = s;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.NotNull(Record.Exception(() => store.Update(s => s.SendCrashReports = false)));
            Assert.Equal(new[] { false }, decided);   // never on in between
            Assert.Equal("Zzyzx", heard?.HomeCity);
            Assert.False(store.SaveWaiting());
        }
        Assert.True(store.SaveWaiting());
        var next = Restarted().Current;
        Assert.False(next.SendCrashReports);
        Assert.True(next.HideStartHere);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_good_file_put_there_during_the_run_is_taken_over_and_not_written_over(bool newerBackup)
    {
        const string newer = "{\"homeCity\":\"New\",\"settingsVersion\":99}";
        var store = Restarted();
        store.Update(s => s.HomeCity = "Mine");
        store.Update(s => s.HideStartHere = true);
        if (newerBackup) File.WriteAllText(BackupFile, newer);
        File.WriteAllText(SettingsFile, Good);

        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.Equal(newerBackup ? newer : Good, File.ReadAllText(BackupFile));
        store.Update(s => s.KeepRunningInTray = false);
        store.Update(s => s.ShowAdvancedActions = true);
        if (newerBackup) Assert.Equal(newer, File.ReadAllText(BackupFile));
        Assert.Empty(Copies());   // nothing of it was lost
        foreach (var now in new[] { store.Current, Restarted().Current })
        {
            Assert.Equal(@"X:\MyLibrary", now.LibraryFolder);
            Assert.Equal("Zzyzx", now.HomeCity);
            Assert.Equal(ThemeSetting.Dark, now.Theme);
        }
    }

    [Fact]
    public void What_waits_here_is_made_again_on_a_file_that_something_else_saved_meanwhile()
    {
        var full = false;
        var store = new JsonSettingsStore(Paths, null, null, null, (path, text, backup) => { if (full) throw new IOException("disk full"); StoreFile.WriteText(path, text, backup); });
        store.Update(s => s.HomeCity = "Before");
        full = true;
        Assert.IsType<IOException>(Record.Exception(() => store.Update(s => s.Theme = ThemeSetting.Dark)));
        File.WriteAllText(SettingsFile, Good);
        Assert.False(store.SaveWaiting());
        Assert.Equal((@"X:\MyLibrary", ThemeSetting.Dark), (store.Current.LibraryFolder, store.Current.Theme));
        full = false;
        Assert.True(store.SaveWaiting());
        Assert.Equal((@"X:\MyLibrary", ThemeSetting.Dark), (Restarted().Current.LibraryFolder, Restarted().Current.Theme));
    }

    [Fact]
    public void Two_stores_that_save_by_turns_lose_nothing_of_each_other()
    {
        File.WriteAllText(SettingsFile, Good);
        var stores = new[] { Restarted(), Restarted() };
        for (var i = 0; i < 3; i++)
        {
            stores[0].Update(s => s.HomeCity = "City " + i);
            stores[1].Update(s => s.TextScale = 100 + i);
        }
        var now = Restarted().Current;
        Assert.Equal((@"X:\MyLibrary", "City 2", 102), (now.LibraryFolder, now.HomeCity, now.TextScale));
        Assert.Empty(Copies());
    }

    [Fact]
    public void Crash_reports_switched_off_here_stay_off_when_something_else_saves_them_on()
    {
        var store = Restarted();
        store.Update(s => s.SendCrashReports = false);
        File.WriteAllText(SettingsFile, "{\"crashReportsChoice\":true,\"homeCity\":\"Theirs\",\"settingsVersion\":" + AppSettings.CurrentVersion + "}");
        store.Update(s => s.HideStartHere = true);
        Assert.False(store.Current.SendCrashReports);
        Assert.Equal(CrashChoiceProblem.None, store.Current.CrashChoiceProblem);
        Assert.Equal(("Theirs", false), (Restarted().Current.HomeCity, Restarted().Current.SendCrashReports));
        store.Update(s => s.SendCrashReports = true);
        Assert.True(Restarted().Current.SendCrashReports);
    }

    private const string Newer = "{\"homeCity\":\"New\",\"crashReportsChoice\":true,\"onlyInTheNewerVersion\":{\"a\":1},\"settingsVersion\":99}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]    // it comes while the app runs
    public void A_file_from_a_newer_version_is_never_written_and_crash_reports_are_off(bool later)
    {
        File.WriteAllText(SettingsFile, later ? Good : Newer);
        File.WriteAllText(BackupFile, Good);
        var store = Restarted();
        if (later) File.WriteAllText(SettingsFile, Newer);
        foreach (var size in new[] { 100, 101, 102 }) store.Update(s => s.TextScale = size);
        store.Update(s => s.SendCrashReports = true);
        Assert.Equal(102, store.Current.TextScale);
        Assert.False(store.Current.SendCrashReports);
        Assert.Equal(SettingsLoadProblem.NewerVersion, store.LoadProblem);
        Assert.False(store.SaveWaiting());
        Assert.False(store.TryAgain());
        Assert.IsType<IOException>(Record.Exception(() => store.UpdateIfSaved(s => s.HomeCity = "Mine")));
        Assert.Equal(later ? "Zzyzx" : null, store.Current.HomeCity);
        Assert.Equal(Newer, File.ReadAllText(SettingsFile));
        Assert.Equal(Good, File.ReadAllText(BackupFile));
        Assert.Equal(Newer, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.newer-v99-*"))));

        // The newer app put an older one back: what was changed here is saved on top of it.
        File.WriteAllText(SettingsFile, Good);
        Assert.True(store.SaveWaiting());
        Assert.Equal((@"X:\MyLibrary", 102), (Restarted().Current.LibraryFolder, Restarted().Current.TextScale));
    }

    [Fact]
    public void A_newer_file_that_comes_during_the_run_leaves_the_settings_in_use_as_they_are()
    {
        var store = Restarted();
        store.Update(s => { s.AutomationsPaused = true; s.LibraryFolder = @"X:\MyLibrary"; });
        File.WriteAllText(SettingsFile, Newer);
        for (var i = 0; i < 2; i++)
        {
            store.Update(s => s.HideStartHere = true);
            using (Lock(SettingsFile)) store.Update(s => s.KeepRunningInTray = false);
            Assert.True(store.Current.AutomationsPaused);   // nothing that was paused starts to run
            Assert.Equal(@"X:\MyLibrary", store.Current.LibraryFolder);
            Assert.Equal(SettingsLoadProblem.None, store.Current.LibraryUnknown);
            Assert.True(store.Current.HideStartHere);
            Assert.False(store.Current.SendCrashReports);
        }
        Assert.Equal(Newer, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void Crash_reports_switched_off_but_not_saved_stay_off_after_a_newer_file_came_and_went()
    {
        var full = false;
        var store = new JsonSettingsStore(Paths, null, null, null, (path, text, backup) => { if (full) throw new IOException("disk full"); StoreFile.WriteText(path, text, backup); });
        store.Update(s => s.SendCrashReports = true);
        full = true;
        Assert.IsType<IOException>(Record.Exception(() => store.Update(s => s.SendCrashReports = false)));
        full = false;
        File.WriteAllText(SettingsFile, Newer);
        store.Update(s => s.HideStartHere = true);
        File.WriteAllText(SettingsFile, Good);   // says on
        Assert.True(store.SaveWaiting());
        Assert.False(store.Current.SendCrashReports);
        Assert.False(Restarted().Current.SendCrashReports);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]   // locked in between
    [InlineData(Damaged, false)]
    public void After_a_newer_file_a_missing_or_damaged_one_leaves_the_settings_in_use(string? then, bool locked)
    {
        var store = Restarted();
        store.Update(s => { s.AutomationsPaused = true; s.LibraryFolder = @"X:\MyLibrary"; });
        File.WriteAllText(SettingsFile, Newer);
        store.Update(s => s.HideStartHere = true);
        if (locked) using (Lock(SettingsFile)) store.Update(s => s.KeepRunningInTray = false);
        File.Delete(BackupFile);
        if (then is null) File.Delete(SettingsFile); else File.WriteAllText(SettingsFile, then);
        store.Update(s => s.Theme = ThemeSetting.Dark);
        foreach (var now in new[] { store.Current, Restarted().Current })
        {
            Assert.True(now.AutomationsPaused);
            Assert.True(now.HideStartHere);
            Assert.Equal((@"X:\MyLibrary", ThemeSetting.Dark), (now.LibraryFolder, now.Theme));
        }
        Assert.False(store.Current.SendCrashReports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_damaged_from_outside_is_copied_first_and_never_becomes_the_backup(bool canCopy)
    {
        var store = WithoutCopies(() => canCopy);
        store.Update(s => s.HomeCity = "Mine");
        store.Update(s => s.HideStartHere = true);
        var backup = File.ReadAllText(BackupFile);
        File.WriteAllText(SettingsFile, Damaged);

        var error = Record.Exception(() => store.Update(s => s.Theme = ThemeSetting.Dark));
        Assert.Equal(backup, File.ReadAllText(BackupFile));
        if (!canCopy)
        {
            Assert.IsType<IOException>(error);
            Assert.Equal(Damaged, File.ReadAllText(SettingsFile));
            Assert.False(store.SaveWaiting());
            canCopy = true;
            Assert.True(store.SaveWaiting());
        }
        else Assert.Null(error);
        Assert.Equal(Damaged, File.ReadAllText(Assert.Single(Copies())));
        Assert.Equal(ThemeSetting.Dark, Restarted().Current.Theme);
        Assert.Equal("Mine", Restarted().Current.HomeCity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_series_of_changes_waits_for_a_locked_backup_only_once_in_a_while(bool mainIsDamaged)
    {
        if (mainIsDamaged) File.WriteAllText(SettingsFile, Damaged);
        File.WriteAllText(BackupFile, Good);
        var waits = 0;
        var now = 1000L;
        using (Lock(BackupFile))
        {
            var store = new JsonSettingsStore(Paths, _ => waits++, () => now);
            waits = 0;
            for (var i = 0; i < 20; i++) store.Update(s => s.HomeCity = "x");
            Assert.Equal(2, waits);   // three tries, once
            now += JsonSettingsStore.WaitAgainAfterMs;
            store.Update(s => s.HomeCity = "y");
            Assert.Equal(4, waits);
        }
        Assert.Equal(Good, File.ReadAllText(BackupFile));
    }

    [Theory]
    [InlineData(Damaged, null)]
    [InlineData(Damaged, Damaged)]
    [InlineData(null, Damaged)]
    public void Defaults_after_damage_are_a_notice_for_the_app_and_no_raw_message_for_the_user(string? main, string? backup)
    {
        if (main is not null) File.WriteAllText(SettingsFile, main);
        if (backup is not null) File.WriteAllText(BackupFile, backup);
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Listen(string message, Exception? ex) => said.Enqueue(message);
        StoreDiagnostics.Error += Listen;
        JsonSettingsStore store;
        try { store = Restarted(); }
        finally { StoreDiagnostics.Error -= Listen; }
        Assert.Equal(SettingsFileNotice.Defaults, store.Current.FileNotice);
        Assert.NotNull(store.LoadError);
        Assert.DoesNotContain(said, m => m.StartsWith("settings.json", StringComparison.Ordinal) && m.Contains("Defaults are used"));
        store.Update(s => s.HideStartHere = true);
        Assert.Equal(SettingsFileNotice.None, Restarted().Current.FileNotice);
    }

    [Fact]
    public void Turning_over_allowed_apps_made_again_leaves_the_list_of_the_repaired_file_alone()
    {
        File.WriteAllText(SettingsFile, Damaged);
        File.WriteAllText(BackupFile, "{\"allowedCallers\":[\"filesportal\"],\"settingsVersion\":1}");
        var store = WithoutCopies();
        // Restoring from settings.json.bak intentionally clears AllowedCallers (and per-shortcut/program allows) so no access is brought back without asking again.
        Assert.Empty(store.Current.AllowedCallers);
        Assert.Equal(0, CallerConsent.MigrateWholeCallers(store, new[] { new Shortcut { Name = "One" } }));
        Assert.Empty(store.Current.AllowedCallerShortcuts);
        Assert.Empty(store.Current.AllowedCallers);

        File.WriteAllText(SettingsFile, "{\"allowedCallers\":[\"otherapp\"],\"settingsVersion\":1}");
        Assert.True(store.SaveWaiting());
        Assert.Equal(new[] { "otherapp" }, store.Current.AllowedCallers);
        Assert.Empty(store.Current.AllowedCallerShortcuts);   // nobody is allowed anything the file doesn't say
    }

    [Fact]
    public void Half_an_escaped_character_in_the_other_files_does_not_stop_the_start()
    {
        File.WriteAllText(Paths.SavedValuesFile, "{\"\\uD800\":1}");
        File.WriteAllText(Paths.RemindersFile, "[{\"title\":\"\\uD800\"}]");
        var values = new JsonKeyValueStore(Paths);
        using var reminders = new ReminderStore(Paths);
        Assert.Empty(values.Keys);
        Assert.Empty(reminders.List());
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "saved-values.json.corrupt-*"));
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "reminders.json.corrupt-*"));
        reminders.Schedule(new Reminder { Title = "x", When = DateTimeOffset.Now.AddDays(1) });
        using var again = new ReminderStore(Paths);
        Assert.Single(again.List());
    }
}
