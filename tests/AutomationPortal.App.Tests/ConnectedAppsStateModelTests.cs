using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class ConnectedAppsStateModelTests
{
    [Fact]
    public void Panel_initial_checking_disables_refresh_with_reason_and_shows_checking_status()
    {
        var state = ConnectedAppsStateModel.EvaluatePanel(isChecking: true, hasLoadedOnce: false);

        Assert.True(state.IsChecking);
        Assert.False(state.CanRefresh);
        Assert.False(string.IsNullOrWhiteSpace(state.RefreshTooltip));
        Assert.NotNull(state.CheckingStatusLine);
        Assert.Contains("Checking", state.CheckingStatusLine);
    }

    [Fact]
    public void Panel_subsequent_refresh_disables_refresh_without_blanking_loaded_rows()
    {
        var state = ConnectedAppsStateModel.EvaluatePanel(isChecking: true, hasLoadedOnce: true);

        Assert.True(state.IsChecking);
        Assert.False(state.CanRefresh);
        Assert.Null(state.CheckingStatusLine);
        Assert.False(string.IsNullOrWhiteSpace(state.RefreshTooltip));
    }

    [Fact]
    public void Panel_idle_enables_refresh_with_distinct_tooltip()
    {
        var busy = ConnectedAppsStateModel.EvaluatePanel(isChecking: true, hasLoadedOnce: true);
        var idle = ConnectedAppsStateModel.EvaluatePanel(isChecking: false, hasLoadedOnce: true);

        Assert.False(idle.IsChecking);
        Assert.True(idle.CanRefresh);
        Assert.Null(idle.CheckingStatusLine);
        Assert.False(string.IsNullOrWhiteSpace(idle.RefreshTooltip));
        Assert.NotEqual(busy.RefreshTooltip, idle.RefreshTooltip);
    }

    [Fact]
    public void NotInstalled_with_store_id_offers_accent_get_action_and_store_uri()
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            SiblingStatus.NotInstalled,
            "Files Portal",
            "Browse and manage your files.",
            "9N0SH8H0TH2D",
            hasOpen: true);

        Assert.Equal(SiblingStatus.NotInstalled, state.Status);
        Assert.Equal("Not installed", state.StatusSummary);
        Assert.Equal("Not installed. Browse and manage your files.", state.StatusLine);
        Assert.Equal(ConnectedAppActionKind.GetFromStore, state.PrimaryAction);
        Assert.Equal("Get it", state.PrimaryActionLabel);
        Assert.True(state.PrimaryActionIsAccent);
        Assert.Equal("Get Files Portal from the Microsoft Store", state.PrimaryActionTooltip);
        Assert.Equal("ms-windows-store://pdp/?productid=9N0SH8H0TH2D", state.StoreUri);
    }

    [Fact]
    public void NotInstalled_without_store_id_hides_action()
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            SiblingStatus.NotInstalled,
            "Desk Pal",
            "Break, focus and pause reminders at your desk.",
            storeProductId: null,
            hasOpen: true,
            isDeskPal: true);

        Assert.Equal(ConnectedAppActionKind.None, state.PrimaryAction);
        Assert.Null(state.PrimaryActionLabel);
        Assert.False(state.PrimaryActionIsAccent);
        Assert.Null(state.PrimaryActionTooltip);
        Assert.Null(state.StoreUri);
    }

    [Fact]
    public void ControlOff_for_ppm_names_ppm_setting_and_offers_accent_open_action()
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            SiblingStatus.ControlOff,
            "Power Plan Manager",
            "Switch power plans and keep your PC awake.",
            "9NC994G4LCQG",
            hasOpen: true,
            isDeskPal: false);

        Assert.Equal(SiblingStatus.ControlOff, state.Status);
        Assert.Equal("Control off", state.StatusSummary);
        Assert.Contains("Power Plan Manager", state.StatusLine);
        Assert.Contains("Allow links from other apps", state.StatusLine);
        Assert.Equal(ConnectedAppActionKind.OpenApp, state.PrimaryAction);
        Assert.Equal("Open", state.PrimaryActionLabel);
        Assert.True(state.PrimaryActionIsAccent);
        Assert.Equal("Open Power Plan Manager to turn on control", state.PrimaryActionTooltip);
        Assert.Null(state.StoreUri);
    }

    [Fact]
    public void ControlOff_for_desk_pal_names_desk_pal_setting_and_offers_accent_open_action()
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            SiblingStatus.ControlOff,
            "Desk Pal",
            "Break, focus and pause reminders at your desk.",
            storeProductId: null,
            hasOpen: true,
            isDeskPal: true);

        Assert.Equal(SiblingStatus.ControlOff, state.Status);
        Assert.Contains("Desk Pal Settings", state.StatusLine);
        Assert.Equal(ConnectedAppActionKind.OpenApp, state.PrimaryAction);
        Assert.Equal("Open", state.PrimaryActionLabel);
        Assert.True(state.PrimaryActionIsAccent);
        Assert.Equal("Open Desk Pal to turn on control", state.PrimaryActionTooltip);
    }

    [Theory]
    [InlineData(SiblingStatus.Installed, "Installed")]
    [InlineData(SiblingStatus.Running, "Running")]
    public void Installed_and_running_offer_secondary_open_action_when_supported(SiblingStatus status, string expectedSummary)
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            status,
            "Power Plan Manager",
            "Switch power plans and keep your PC awake.",
            "9NC994G4LCQG",
            hasOpen: true);

        Assert.Equal(expectedSummary, state.StatusSummary);
        Assert.StartsWith(expectedSummary + ".", state.StatusLine);
        Assert.Equal(ConnectedAppActionKind.OpenApp, state.PrimaryAction);
        Assert.Equal("Open", state.PrimaryActionLabel);
        Assert.False(state.PrimaryActionIsAccent);
        Assert.Equal("Open Power Plan Manager", state.PrimaryActionTooltip);
        Assert.Null(state.StoreUri);
    }

    [Fact]
    public void ComingSoon_hides_action_and_names_status()
    {
        var state = ConnectedAppsStateModel.EvaluateRow(
            SiblingStatus.ComingSoon,
            "Desk Pal",
            "Break, focus and pause reminders at your desk.",
            storeProductId: null,
            hasOpen: true,
            isDeskPal: true);

        Assert.Equal("Coming soon", state.StatusSummary);
        Assert.Equal("Coming soon. Break, focus and pause reminders at your desk.", state.StatusLine);
        Assert.Equal(ConnectedAppActionKind.None, state.PrimaryAction);
        Assert.Null(state.PrimaryActionLabel);
        Assert.False(state.PrimaryActionIsAccent);
        Assert.Null(state.PrimaryActionTooltip);
    }

    [Fact]
    public void Every_sibling_status_produces_a_distinct_status_line()
    {
        var statuses = new[]
        {
            SiblingStatus.NotInstalled,
            SiblingStatus.Installed,
            SiblingStatus.Running,
            SiblingStatus.ControlOff,
            SiblingStatus.ComingSoon,
        };

        var lines = statuses
            .Select(s => ConnectedAppsStateModel.EvaluateRow(s, "Power Plan Manager", "Blurb.", "9NC994G4LCQG", hasOpen: true).StatusLine)
            .ToArray();

        Assert.Equal(statuses.Length, lines.Distinct(StringComparer.Ordinal).Count());
    }
}
