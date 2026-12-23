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
    [InlineData(false)]
    [InlineData(true)]
    public void A_good_file_put_there_during_the_run_is_kept_before_the_next_save(bool newerBackup)
    {
        const string newer = "{\"homeCity\":\"New\",\"settingsVersion\":99}";
        var store = Restarted();
        store.Update(s => s.HomeCity = "Mine");
        store.Update(s => s.HideStartHere = true);
        if (newerBackup) File.WriteAllText(BackupFile, newer);
        File.WriteAllText(SettingsFile, Good);

        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.Equal(newerBackup ? newer : Good, File.ReadAllText(BackupFile));
        if (newerBackup) Assert.Equal(Good, File.ReadAllText(Assert.Single(Copies())));
        else Assert.Empty(Copies());
        Assert.Equal("Mine", Restarted().Current.HomeCity);
        Assert.Equal(ThemeSetting.Dark, Restarted().Current.Theme);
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
            canCopy = true;
            store.Update(s => s.ShowAdvancedActions = true);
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
