using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class WaitingSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_waiting_change_writes_no_new_file_after_the_data_was_removed_and_is_saved_again_once_that_is_undone()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RoamingRoot);
        File.WriteAllText(paths.SettingsFile, "{\"settingsVersion\":1}");
        JsonSettingsStore store;
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store = new JsonSettingsStore(paths);
            store.Update(s => s.HideStartHere = true);
            Assert.False(WaitingSettings.Save(store, dataRemoved: false));
        }
        File.Delete(paths.SettingsFile);   // what the removal does with it

        Assert.True(WaitingSettings.Save(store, dataRemoved: true));
        Assert.Empty(Directory.GetFiles(paths.RoamingRoot));

        Assert.True(WaitingSettings.Save(store, dataRemoved: false));
        Assert.True(new JsonSettingsStore(paths).Current.HideStartHere);
    }

    [Fact]
    public void Links_that_could_not_be_turned_off_are_not_turned_off_later()
    {
        var paths = WithSettings();
        var store = new JsonSettingsStore(paths);
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(string.IsNullOrEmpty(WaitingSettings.OnlyIfSaved(store, s => s.ShellLinksOff = true)));
            Assert.False(store.Current.ShellLinksOff);
        }
        Assert.True(WaitingSettings.Save(store, dataRemoved: false));
        Assert.False(new JsonSettingsStore(paths).Current.ShellLinksOff);

        Assert.Null(WaitingSettings.OnlyIfSaved(store, s => s.ShellLinksOff = true));
        Assert.True(new JsonSettingsStore(paths).Current.ShellLinksOff);
        Assert.Contains("disk full", Strings.Format("SettingsPage_LinksNotChanged", "disk full"));
    }

    private AutomationPortalPaths WithSettings()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RoamingRoot);
        File.WriteAllText(paths.SettingsFile, "{\"homeCity\":\"Zzyzx\",\"settingsVersion\":" + AppSettings.CurrentVersion + "}");
        return paths;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // others have it open and it can't be replaced
    public void A_settings_file_that_cannot_be_written_does_not_stop_what_is_noted_at_the_start(bool readOnly)
    {
        var paths = WithSettings();
        var before = File.ReadAllText(paths.SettingsFile);
        var store = new JsonSettingsStore(paths);
        if (readOnly) File.SetAttributes(paths.SettingsFile, FileAttributes.ReadOnly);
        try
        {
            using (readOnly ? null : new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                WaitingSettings.Note(store, s => s.WhatsNewSeenVersion = "1.0.15.0");
                WaitingSettings.Note(store, s => s.WelcomeShown = true);
            }
        }
        finally { File.SetAttributes(paths.SettingsFile, FileAttributes.Normal); }
        Assert.Equal(before, File.ReadAllText(paths.SettingsFile));
        Assert.Equal("1.0.15.0", store.Current.WhatsNewSeenVersion);

        Assert.True(WaitingSettings.Save(store, dataRemoved: false));
        var next = new JsonSettingsStore(paths).Current;
        Assert.Equal("1.0.15.0", next.WhatsNewSeenVersion);
        Assert.True(next.WelcomeShown);
        Assert.Equal("Zzyzx", next.HomeCity);
    }

    [Fact]
    public void The_tries_go_on_until_the_file_could_be_written_too()
    {
        var paths = WithSettings();
        JsonSettingsStore store;
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store = new JsonSettingsStore(paths);
            Assert.Equal(WaitingSettings.FirstWait, WaitingSettings.TryAgain(store, false, WaitingSettings.FirstWait));   // nothing waits, but the line in Settings has to go
            store.Update(s => s.HideStartHere = true);
            Assert.Equal(WaitingSettings.FirstWait, WaitingSettings.TryAgain(store, false, WaitingSettings.FirstWait));
        }
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var wait = WaitingSettings.TryAgain(store, false, WaitingSettings.FirstWait);
            Assert.Equal(SettingsFileNotice.None, store.Current.FileNotice);   // it could be read
            Assert.Equal(WaitingSettings.FirstWait * 2, wait);
            for (var i = 0; i < 10; i++) wait = WaitingSettings.TryAgain(store, false, wait!.Value);
            Assert.Equal(WaitingSettings.LongestWait, wait);
            Assert.Null(WaitingSettings.TryAgain(store, dataRemoved: true, WaitingSettings.FirstWait));
        }
        Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(paths.RoamingRoot, "settings.json*").Where(f => !f.EndsWith(".bak")).Select(Path.GetFileName));
        Assert.False(new JsonSettingsStore(paths).Current.HideStartHere);

        Assert.Null(WaitingSettings.TryAgain(store, false, WaitingSettings.LongestWait));
        Assert.True(new JsonSettingsStore(paths).Current.HideStartHere);
        Assert.Null(WaitingSettings.TryAgain(store, false, WaitingSettings.FirstWait));
    }

    [Fact]
    public void Another_error_in_what_is_noted_at_the_start_is_not_hidden()
    {
        var store = new JsonSettingsStore(WithSettings());
        Assert.Throws<InvalidOperationException>(() => WaitingSettings.Note(store, _ => throw new InvalidOperationException()));
    }
}
