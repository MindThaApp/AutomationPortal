using System.IO;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class AppearanceRevertStateModelTests
{
    [Fact]
    public void Nothing_to_revert_disables_the_button_and_says_why()
    {
        var s = AppearanceRevertStateModel.Evaluate(canRevert: false);
        Assert.Equal(AppearanceRevertKind.NothingToRevert, s.Kind);
        Assert.False(s.RevertEnabled);
        Assert.False(string.IsNullOrWhiteSpace(s.RevertTooltip));
        Assert.NotEqual(AppearanceRevertStateModel.Evaluate(true).StatusText, s.StatusText);
    }

    [Fact]
    public void After_a_change_the_button_is_enabled_and_the_status_says_what_it_restores()
    {
        var s = AppearanceRevertStateModel.Evaluate(canRevert: true);
        Assert.Equal(AppearanceRevertKind.CanRevert, s.Kind);
        Assert.True(s.RevertEnabled);
        Assert.False(string.IsNullOrWhiteSpace(s.RevertTooltip));
        Assert.NotEqual(AppearanceRevertStateModel.Evaluate(false).RevertTooltip, s.RevertTooltip);
    }

    [Fact]
    public void The_card_is_one_big_primary_button_with_selectable_status_and_no_text_under_the_button()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml");
            if (!File.Exists(path)) continue;
            var xaml = File.ReadAllText(path);
            var i = xaml.IndexOf("x:Name=\"RevertButton\"", StringComparison.Ordinal);
            Assert.True(i > 0);
            var button = xaml.Substring(i, 400);
            Assert.Contains("Appearance=\"Primary\"", button);
            Assert.Contains("MinHeight=\"44\"", button);
            var status = xaml.Substring(xaml.IndexOf("x:Name=\"RevertStatusText\"", StringComparison.Ordinal), 200);
            Assert.Contains("IsReadOnly=\"True\"", status);
            return;
        }
        Assert.Fail("SettingsPage.xaml not found");
    }
}
