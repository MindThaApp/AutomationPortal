using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>A settings.json that holds none of the app's settings is damaged: this app never writes one.</summary>
public sealed class SettingsWithoutSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public SettingsWithoutSettingsTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Theory]
    [InlineData("{}")]
    [InlineData(" { \n } ")]
    [InlineData("{\"somethingElse\":1}")]
    public void It_means_crash_reports_off_now_and_later_and_a_copy_is_kept(string text)
    {
        File.WriteAllText(Paths.SettingsFile, text);
        var store = new JsonSettingsStore(Paths);
        Assert.False(store.Current.SendCrashReports);
        Assert.Contains(Directory.EnumerateFiles(Paths.RoamingRoot, "settings.json.corrupt-*"), f => File.ReadAllText(f) == text);

        store.Update(s => s.Theme = ThemeSetting.Dark);
        store.Update(s => s.KeepRunningInTray = false);
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.False(next.SendCrashReports);
    }

    [Fact]
    public void The_settings_come_from_the_backup_and_the_backup_stays()
    {
        const string good = "{\"settingsVersion\":1,\"homeCity\":\"Zzyzx\",\"crashReportsChoice\":true}";
        File.WriteAllText(Paths.SettingsFile, "{}");
        File.WriteAllText(Paths.SettingsFile + ".bak", good);
        var store = new JsonSettingsStore(Paths);
        Assert.Equal("Zzyzx", store.Current.HomeCity);
        Assert.False(store.Current.SendCrashReports);
        Assert.Equal(good, File.ReadAllText(Paths.SettingsFile + ".bak"));
    }

    [Fact]
    public void A_backup_without_settings_is_damaged_too()
    {
        File.WriteAllText(Paths.SettingsFile + ".bak", "{}");
        Assert.False(new JsonSettingsStore(Paths).Current.SendCrashReports);
    }

    [Theory]
    [InlineData("{\"homeCity\":\"Zzyzx\"}", true)]                 // from before the version number, never chose
    [InlineData("{\"settingsVersion\":1}", true)]
    [InlineData("{\"crashReportsChoice\":false}", false)]
    public void One_known_setting_is_enough_to_be_a_settings_file(string text, bool reports)
    {
        File.WriteAllText(Paths.SettingsFile, text);
        Assert.Equal(reports, new JsonSettingsStore(Paths).Current.SendCrashReports);
        Assert.Empty(Directory.EnumerateFiles(Paths.RoamingRoot, "*.corrupt-*"));
    }
}
