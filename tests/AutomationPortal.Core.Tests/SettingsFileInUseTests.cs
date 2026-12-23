using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Another program holds settings.json while the app reads or saves it: the real settings are never replaced by defaults.</summary>
public sealed class SettingsFileInUseTests : IDisposable
{
    // No settingsVersion, so loading it moves it forward and saves it.
    private const string OldFile = "{\"libraryFolder\":\"X:\\\\MyLibrary\",\"crashReportsChoice\":false}";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string SettingsFile => Paths.SettingsFile;

    public SettingsFileInUseTests()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(SettingsFile, OldFile);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private FileStream Closed() => new(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);
    /// <summary>Others can read the file but not replace it.</summary>
    private FileStream ReadOnly() => new(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read);

    [Fact]
    public void A_file_that_can_be_read_but_not_replaced_does_not_stop_the_start()
    {
        using (ReadOnly())
        {
            var store = new JsonSettingsStore(Paths);
            Assert.Null(store.LoadError);
            Assert.Equal(@"X:\MyLibrary", store.Current.LibraryFolder);
            Assert.False(store.Current.SendCrashReports);
        }
        Assert.Equal(OldFile, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void Defaults_never_replace_the_real_settings_after_a_failed_save()
    {
        JsonSettingsStore store;
        using (Closed()) store = new JsonSettingsStore(Paths);
        using (ReadOnly())
        {
            var ex = Record.Exception(() => store.Update(s => s.Theme = ThemeSetting.Dark));
            Assert.True(ex is IOException or UnauthorizedAccessException, "got " + (ex?.GetType().Name ?? "no error"));
        }
        Assert.Equal(OldFile, File.ReadAllText(SettingsFile));

        store.Update(s => s.KeepRunningInTray = false);
        Assert.Equal(@"X:\MyLibrary", store.Current.LibraryFolder);
        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(@"X:\MyLibrary", next.LibraryFolder);
        Assert.False(next.KeepRunningInTray);
        Assert.False(next.SendCrashReports);
    }

    [Fact]
    public void A_change_made_during_a_short_lock_is_kept()
    {
        JsonSettingsStore store;
        using (Closed()) store = new JsonSettingsStore(Paths);

        var held = Closed();
        var release = new Thread(() => { Thread.Sleep(50); held.Dispose(); });
        release.Start();
        try { store.Update(s => s.Theme = ThemeSetting.Dark); }
        finally { release.Join(); }

        var next = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Dark, next.Theme);
        Assert.Equal(@"X:\MyLibrary", next.LibraryFolder);
    }
}
