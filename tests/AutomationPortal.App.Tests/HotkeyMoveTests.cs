using System.IO;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The hotkeys once kept in app-ui.json move to settings.json and are never lost on the way.</summary>
public sealed class HotkeyMoveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public HotkeyMoveTests()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, "{\"homeCity\":\"x\",\"settingsVersion\":1}");
        new LocalUiSettings(Paths).Update(d => { d.QuickPanelHotkey = "Ctrl+Shift+1"; d.RunOnSelectionHotkey = "Ctrl+Shift+2"; });
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private void Start() => new LocalUiSettings(Paths).MigrateHotkeys(new JsonSettingsStore(Paths));

    private void AssertMoved(string panel)
    {
        var s = new JsonSettingsStore(Paths).Current;
        Assert.Equal(panel, s.QuickPanelHotkey);
        Assert.Equal("Ctrl+Shift+2", s.RunOnSelectionHotkey);
        Assert.Equal("x", s.HomeCity);
        var old = new LocalUiSettings(Paths).Current;
        Assert.Null(old.QuickPanelHotkey);
        Assert.Null(old.RunOnSelectionHotkey);
    }

    [Fact]
    public void They_move_once()
    {
        Start();
        AssertMoved("Ctrl+Shift+1");
    }

    [Theory]
    [InlineData(FileShare.None)]   // can't be read
    [InlineData(FileShare.Read)]   // can be read but not replaced
    public void They_stay_until_settings_json_holds_them(FileShare share)
    {
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, share)) Start();
        Assert.Equal("Ctrl+Shift+1", new LocalUiSettings(Paths).Current.QuickPanelHotkey);
        Assert.Equal("Ctrl+Shift+2", new LocalUiSettings(Paths).Current.RunOnSelectionHotkey);
        Start();
        AssertMoved("Ctrl+Shift+1");
    }

    [Fact]
    public void A_key_chosen_before_the_second_try_stays()
    {
        new JsonSettingsStore(Paths).Update(s => s.QuickPanelHotkey = "Ctrl+Shift+9");
        Start();
        AssertMoved("Ctrl+Shift+9");
    }
}
