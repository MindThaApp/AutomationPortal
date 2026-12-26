using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>The Appearance Revert: the values from before the first change are kept (also across a restart) and put back in one go; nothing else is written.</summary>
public sealed class AppearanceRevertTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-revert-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    [Fact]
    public void Nothing_to_revert_until_something_changes_and_no_file_is_written_before_then()
    {
        var revert = new AppearanceRevert(Paths);
        var s = new AppSettings();
        Assert.False(revert.CanRevert(s));
        Assert.Null(revert.Snapshot);
        Assert.False(File.Exists(Path.Combine(Paths.RoamingRoot, AppearanceRevert.FileName)));
    }

    [Fact]
    public void The_first_change_takes_the_snapshot_and_later_changes_keep_it_and_revert_restores_everything()
    {
        var revert = new AppearanceRevert(Paths);
        var s = new AppSettings { Theme = ThemeSetting.Light, TextScale = 120, TileSize = TileSize.Large, AccentPreset = "Rose" };
        var before = AppearanceSnapshot.Of(s);

        revert.BeforeChange(s); s.Theme = ThemeSetting.Dark;
        revert.BeforeChange(s); s.TextScale = 150; s.TileLook = TileLook.Compact;   // second change: the snapshot is not replaced
        s.QuickRunHotkey = "Ctrl+Alt+Z";                                              // not an appearance value

        Assert.True(revert.CanRevert(s));
        Assert.Equal(before, revert.Snapshot);
        revert.Revert(s);
        Assert.Equal(before, AppearanceSnapshot.Of(s));
        Assert.Equal("Ctrl+Alt+Z", s.QuickRunHotkey);
        Assert.False(revert.CanRevert(s));
    }

    [Fact]
    public void The_snapshot_survives_a_restart_and_the_new_session_takes_a_fresh_one_at_its_first_change()
    {
        var first = new AppearanceRevert(Paths);
        var s = new AppSettings { Theme = ThemeSetting.Light };
        var before = AppearanceSnapshot.Of(s);
        first.BeforeChange(s); s.Theme = ThemeSetting.Dark;

        var restarted = new AppearanceRevert(Paths);
        Assert.Equal(before, restarted.Snapshot);
        Assert.True(restarted.CanRevert(s));
        restarted.Revert(s);
        Assert.Equal(ThemeSetting.Light, s.Theme);

        // Next session: the first change replaces the old snapshot with the values at that moment.
        var next = new AppearanceRevert(Paths);
        next.BeforeChange(s); s.TileSize = TileSize.Small;
        Assert.Equal(ThemeSetting.Light, next.Snapshot!.Theme);
        Assert.True(next.CanRevert(s));
        next.Revert(s);
        Assert.NotEqual(TileSize.Small, s.TileSize);
        Assert.False(next.CanRevert(s));
    }

    [Fact]
    public void Only_the_snapshot_file_is_written_into_the_settings_folder_and_a_damaged_file_means_no_snapshot()
    {
        var revert = new AppearanceRevert(Paths);
        var s = new AppSettings();
        revert.BeforeChange(s);
        Assert.Equal(new[] { AppearanceRevert.FileName }, Directory.GetFiles(Paths.RoamingRoot).Select(Path.GetFileName).ToArray());

        File.WriteAllText(Path.Combine(Paths.RoamingRoot, AppearanceRevert.FileName), "{ not json");
        var damaged = new AppearanceRevert(Paths);
        Assert.Null(damaged.Snapshot);
        Assert.False(damaged.CanRevert(s));
        damaged.Revert(s);   // nothing to put back: does nothing
        Assert.Equal(AppearanceSnapshot.Of(new AppSettings()), AppearanceSnapshot.Of(s));
    }
}
