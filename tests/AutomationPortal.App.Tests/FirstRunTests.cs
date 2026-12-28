using AutomationPortal.Actions.Windows.Apps;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class FirstRunTests
{
    [Fact]
    public void Welcome_shows_on_a_plain_first_start()
        => Assert.True(FirstRun.ShouldShowWelcome(new AppSettings(), background: false, customDataRoot: false, showRequested: false, shortcutCount: 0));

    [Theory]
    [InlineData(true, false, false, 0)]
    [InlineData(false, true, false, 0)]
    [InlineData(false, false, true, 0)]
    [InlineData(false, false, false, 3)]
    public void Welcome_stays_away_for_background_test_show_and_existing_users(bool background, bool customRoot, bool show, int count)
        => Assert.False(FirstRun.ShouldShowWelcome(new AppSettings(), background, customRoot, show, count));

    [Fact]
    public void Welcome_shows_only_once()
        => Assert.False(FirstRun.ShouldShowWelcome(new AppSettings { WelcomeShown = true }, false, false, false, 0));

    [Fact]
    public void Not_for_someone_whose_settings_only_couldnt_be_read()
        => Assert.False(FirstRun.ShouldShowWelcome(new AppSettings { LibraryUnknown = SettingsLoadProblem.CantRead }, false, false, false, 0));

    [Fact]
    public void Starters_prefer_the_chosen_ones_and_cap_at_four()
    {
        var files = new[] { "a.autoportal", "quick-note.autoportal", "b.autoportal", "unit-converter.autoportal", "weather-now.autoportal", "c.autoportal" };
        var picked = FirstRun.PickStarters(files.Select(f => (f, f)).ToList());
        Assert.Equal(new[] { "weather-now.autoportal", "quick-note.autoportal", "unit-converter.autoportal", "a.autoportal", "b.autoportal", "c.autoportal" }, picked);
    }

    [Fact]
    public void Three_starters_are_ticked_and_none_needs_input()
    {
        Assert.Equal(3, FirstRun.TickedByDefault.Count);
        Assert.True(FirstRun.IsTickedByDefault("x/weather-now.autoportal"));
        Assert.False(FirstRun.IsTickedByDefault("unit-converter.autoportal"));
    }

    [Fact]
    public void The_sample_shortcut_only_shows_a_notification()
    {
        var s = SampleShortcut.Create();
        Assert.Equal("Say hello", s.Name);
        Assert.Equal(new[] { "ui.notify" }, s.Actions.Select(a => a.ActionId));
        Assert.Empty(s.ImportQuestions);
        Assert.Empty(s.AcceptsInput);
        Assert.Equal(SampleShortcut.SampleId, s.Id);
    }

    [Fact]
    public void Starters_handle_an_empty_gallery()
        => Assert.Empty(FirstRun.PickStarters(new List<(string, string)>()));

    [Theory]
    [InlineData(false, false, null, SiblingStatus.ComingSoon)]
    [InlineData(true, false, null, SiblingStatus.NotInstalled)]
    [InlineData(true, true, null, SiblingStatus.Installed)]
    [InlineData(true, true, PpmLinkState.NotRunning, SiblingStatus.Installed)]
    [InlineData(true, true, PpmLinkState.Running, SiblingStatus.Running)]
    [InlineData(true, true, PpmLinkState.NoAnswer, SiblingStatus.NotAnswering)]
    [InlineData(true, true, PpmLinkState.LinksOff, SiblingStatus.ControlOff)]
    [InlineData(true, false, PpmLinkState.Running, SiblingStatus.NotInstalled)]
    public void Status_mapping(bool released, bool installed, PpmLinkState? ppm, SiblingStatus expected)
        => Assert.Equal(expected, ConnectedApps.Map(released, installed, ppm));

    [Theory]
    [InlineData(false, DeskPalLinkState.NotRunning, SiblingStatus.ComingSoon)]
    [InlineData(true, DeskPalLinkState.NotRunning, SiblingStatus.Installed)]
    [InlineData(true, DeskPalLinkState.NoAnswer, SiblingStatus.NotAnswering)]
    [InlineData(false, DeskPalLinkState.Running, SiblingStatus.Running)]
    [InlineData(true, DeskPalLinkState.Running, SiblingStatus.Running)]
    [InlineData(false, DeskPalLinkState.ControlOff, SiblingStatus.ControlOff)]
    public void Desk_Pal_status_mapping(bool registered, DeskPalLinkState probe, SiblingStatus expected)
        => Assert.Equal(expected, ConnectedApps.MapDeskPal(registered, probe));

    [Fact]
    public void Desk_Pal_control_off_points_to_its_own_setting()
    {
        Assert.Contains("Desk Pal Settings", ConnectedApps.FixText(SiblingStatus.ControlOff, "Desk Pal"));
        Assert.Contains("Power Plan Manager", ConnectedApps.FixText(SiblingStatus.ControlOff));
        Assert.Null(ConnectedApps.FixText(SiblingStatus.Running, "Desk Pal"));
    }

    [Fact]
    public void Only_control_off_has_a_fix_line()
    {
        Assert.NotNull(ConnectedApps.FixText(SiblingStatus.ControlOff));
        Assert.Null(ConnectedApps.FixText(SiblingStatus.Running));
    }

    [Fact]
    public void Store_link_is_hidden_without_a_product_id()
    {
        Assert.Null(ConnectedApps.StoreUri(""));
        Assert.Null(ConnectedApps.StoreUri(null));
        Assert.Equal("ms-windows-store://pdp/?productid=9ABC", ConnectedApps.StoreUri("9ABC"));
    }

    [Theory]
    [InlineData(SiblingStatus.NotInstalled, true, true, PrerequisiteStatus.NotInstalled, PrerequisiteAction.Install, "Not installed. Blurb.")]
    [InlineData(SiblingStatus.NotInstalled, false, false, PrerequisiteStatus.NotInstalled, PrerequisiteAction.None, "Not installed. Blurb.")]
    [InlineData(SiblingStatus.Installed, true, true, PrerequisiteStatus.Ready, PrerequisiteAction.Open, "Installed. Blurb.")]
    [InlineData(SiblingStatus.Running, true, false, PrerequisiteStatus.Ready, PrerequisiteAction.None, "Running. Blurb.")]
    [InlineData(SiblingStatus.ControlOff, true, true, PrerequisiteStatus.ControlOff, PrerequisiteAction.OpenSettings, "Control off. Turn on \"Allow links from other apps\" in Power Plan Manager.")]
    [InlineData(SiblingStatus.NotAnswering, true, true, PrerequisiteStatus.NotAnswering, PrerequisiteAction.Open, "Didn't answer. Blurb.")]
    [InlineData(SiblingStatus.NotAnswering, true, false, PrerequisiteStatus.NotAnswering, PrerequisiteAction.Retry, "Didn't answer. Blurb.")]
    [InlineData(SiblingStatus.ComingSoon, false, false, PrerequisiteStatus.ComingSoon, PrerequisiteAction.None, "Coming soon. Blurb.")]
    public void ConnectedApps_Evaluate_maps_status_line_and_action(
        SiblingStatus status,
        bool hasStoreLink,
        bool hasOpen,
        PrerequisiteStatus expectedStatus,
        PrerequisiteAction expectedAction,
        string expectedLine)
    {
        var eval = ConnectedApps.Evaluate(status, "Power Plan Manager", "Blurb.", hasStoreLink, hasOpen);
        Assert.Equal(expectedStatus, eval.Status);
        Assert.Equal(expectedAction, eval.Action);
        Assert.Equal(expectedLine, eval.StatusLine);
    }

    [Fact]
    public void ConnectedApps_Evaluate_uses_desk_pal_fix_line_for_control_off()
    {
        var eval = ConnectedApps.Evaluate(SiblingStatus.ControlOff, "Desk Pal", "Blurb.", hasStoreLink: false, hasOpen: true);
        Assert.Equal(PrerequisiteStatus.ControlOff, eval.Status);
        Assert.Equal(PrerequisiteAction.OpenSettings, eval.Action);
        Assert.Contains("Desk Pal Settings", eval.StatusLine);
    }
}
