using System.IO;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class GetAiReadyStateModelTests
{
    [Fact]
    public void Evaluate_ThrowsOnNullSnapshot()
    {
        Assert.Throws<ArgumentNullException>(() => GetAiReadyStateModel.Evaluate(null!));
    }

    [Fact]
    public void Checking_WithoutWindowsAi_ShowsCheckingStatusAndMakesApiKeyPrimary()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: null,
            WindowsState: null,
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(GetAiReadySheetState.Checking, p.State);
        Assert.False(string.IsNullOrWhiteSpace(p.HostStatusLine));
        Assert.Equal(GetAiReadyAction.None, p.HostAction);
        Assert.False(p.ShowHostAction);
        Assert.False(p.ShowWindowsRow);
        Assert.False(p.ShowWindowsAction);
        Assert.True(p.ShowApiKeyAction);
        Assert.True(p.IsApiKeyActionPrimary);
        Assert.Equal(GetAiReadyAction.OpenApiKeySettings, p.PrimaryAction);
        Assert.True(p.CanTriggerProviderActions);
        AssertSinglePrimary(p);
    }

    [Fact]
    public void Checking_WithAvailableWindowsAi_MakesUseWindowsPrimary()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: null,
            WindowsState: new AiAvailability(true, null),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(GetAiReadySheetState.Checking, p.State);
        Assert.False(p.ShowHostAction);
        Assert.True(p.ShowWindowsRow);
        Assert.True(p.ShowWindowsAction);
        Assert.Equal(GetAiReadyAction.UseWindowsAi, p.WindowsAction);
        Assert.False(string.IsNullOrWhiteSpace(p.WindowsActionLabel));
        Assert.True(p.IsWindowsActionPrimary);
        Assert.Equal(GetAiReadyAction.UseWindowsAi, p.PrimaryAction);
        AssertSinglePrimary(p);
    }

    [Fact]
    public void Checking_WithWindowsAiCanGetReady_MakesPrepareWindowsPrimary()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: null,
            WindowsState: new AiAvailability(false, WindowsAiProvider.NotReadyReason),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(GetAiReadySheetState.Checking, p.State);
        Assert.True(p.ShowWindowsRow);
        Assert.True(p.ShowWindowsAction);
        Assert.Equal(GetAiReadyAction.PrepareWindowsAi, p.WindowsAction);
        Assert.False(string.IsNullOrWhiteSpace(p.WindowsActionLabel));
        Assert.True(p.IsWindowsActionPrimary);
        Assert.Equal(GetAiReadyAction.PrepareWindowsAi, p.PrimaryAction);
        AssertSinglePrimary(p);
    }

    [Fact]
    public void Busy_HidesProviderActionsAndKeepsNotes()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.Ready, "Ready"),
            WindowsState: new AiAvailability(true, null),
            HostNote: "Starting host...",
            WindowsNote: "Downloading model...",
            IsBusy: true));

        Assert.Equal(GetAiReadySheetState.Busy, p.State);
        Assert.Equal("Starting host...", p.HostStatusLine);
        Assert.Equal("Downloading model...", p.WindowsStatusLine);
        Assert.False(p.ShowHostAction);
        Assert.Equal(GetAiReadyAction.None, p.HostAction);
        Assert.True(p.ShowWindowsRow);
        Assert.False(p.ShowWindowsAction);
        Assert.Equal(GetAiReadyAction.None, p.WindowsAction);
        Assert.False(p.CanTriggerProviderActions);
        Assert.True(p.IsApiKeyActionPrimary);
        Assert.Equal(GetAiReadyAction.OpenApiKeySettings, p.PrimaryAction);
        AssertSinglePrimary(p);
    }

    [Fact]
    public void A_failed_Windows_check_is_named_and_can_be_repeated()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(null, new AiAvailability(false, WindowsAiProvider.CheckFailedReason), null, null, false));
        Assert.True(p.ShowWindowsRow);
        Assert.Equal(WindowsAiProvider.CheckFailedReason, p.WindowsStatusLine);
        Assert.Equal(GetAiReadyAction.CheckAgain, p.WindowsAction);
    }

    [Fact]
    public void After_opening_the_host_the_sheet_says_what_to_do_there_and_checks_again()
    {
        var before = new GetAiReadySnapshot(new PortalAiHostState(PortalAiHostPhase.NoModel, "No model"), null, null, null, false);
        Assert.Equal(GetAiReadyAction.OpenHost, GetAiReadyStateModel.Evaluate(before).HostAction);

        var p = GetAiReadyStateModel.Evaluate(before with { HostOpened = true });

        Assert.Equal(GetAiReadySheetState.HostNoModel, p.State);
        Assert.Equal(GetAiReadyAction.CheckAgain, p.HostAction);
        Assert.Equal("Choose a model in Portal AI Host, then check again", p.HostStatusLine);
        var ready = before with { HostOpened = true, HostState = new PortalAiHostState(PortalAiHostPhase.Ready, "Ready") };
        Assert.Equal(GetAiReadyAction.UseHost, GetAiReadyStateModel.Evaluate(ready).HostAction);
    }

    /// <summary>":start" opens no window, so a button that says Open has to use ":open".</summary>
    [Fact]
    public void Open_buttons_ask_for_the_hosts_window()
    {
        Assert.Equal("portal-ai-host:open", PortalAiHostConstants.OpenUri);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "AutomationPortal.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "AutomationPortal.App");
        foreach (var file in new[] { Path.Combine(app, "Dialogs", "GetAiReadySheet.cs"), Path.Combine(app, "Pages", "AiSettingsPanel.cs") })
        {
            var text = File.ReadAllText(file);
            Assert.Contains("PortalAiHostConstants.OpenUri", text);
            Assert.DoesNotContain("PortalAiHostConstants.StartUri", text);
        }
    }

    [Theory]
    [InlineData(PortalAiHostPhase.NotInstalled, GetAiReadySheetState.HostNotInstalled, GetAiReadyAction.GetHost)]
    [InlineData(PortalAiHostPhase.NotRunning, GetAiReadySheetState.HostNotRunning, GetAiReadyAction.StartHost)]
    [InlineData(PortalAiHostPhase.NeedsAccess, GetAiReadySheetState.HostNeedsAccess, GetAiReadyAction.AllowHost)]
    [InlineData(PortalAiHostPhase.AccessRemoved, GetAiReadySheetState.HostNeedsAccess, GetAiReadyAction.AllowHost)]
    [InlineData(PortalAiHostPhase.NoModel, GetAiReadySheetState.HostNoModel, GetAiReadyAction.OpenHost)]
    [InlineData(PortalAiHostPhase.NotAnswering, GetAiReadySheetState.HostNotAnswering, GetAiReadyAction.CheckAgain)]
    [InlineData(PortalAiHostPhase.Ready, GetAiReadySheetState.HostReady, GetAiReadyAction.UseHost)]
    public void HostPhase_ResolvesExpectedStateAndPrimaryAction(
        PortalAiHostPhase phase,
        GetAiReadySheetState expectedState,
        GetAiReadyAction expectedAction)
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(phase, "Status detail"),
            WindowsState: new AiAvailability(true, null),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(expectedState, p.State);
        Assert.False(string.IsNullOrWhiteSpace(p.HostStatusLine));
        Assert.True(p.ShowHostAction);
        Assert.Equal(expectedAction, p.HostAction);
        Assert.False(string.IsNullOrWhiteSpace(p.HostActionLabel));
        Assert.True(p.IsHostActionPrimary);
        Assert.Equal(expectedAction, p.PrimaryAction);
        Assert.True(p.ShowWindowsRow);
        Assert.True(p.ShowWindowsAction);
        Assert.False(p.IsWindowsActionPrimary);
        Assert.False(p.IsApiKeyActionPrimary);
        AssertSinglePrimary(p);
    }

    [Fact]
    public void HostWaitingForAccess_HidesHostActionAndPromotesNextAvailableAction()
    {
        var withWindows = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.WaitingForAccess, "Waiting for approval"),
            WindowsState: new AiAvailability(true, null),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(GetAiReadySheetState.HostWaitingForAccess, withWindows.State);
        Assert.False(withWindows.ShowHostAction);
        Assert.Equal(GetAiReadyAction.None, withWindows.HostAction);
        Assert.True(withWindows.IsWindowsActionPrimary);
        Assert.Equal(GetAiReadyAction.UseWindowsAi, withWindows.PrimaryAction);
        AssertSinglePrimary(withWindows);

        var withoutWindows = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.WaitingForAccess, "Waiting for approval"),
            WindowsState: new AiAvailability(false, WindowsAiProvider.NotSupportedReason),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal(GetAiReadySheetState.HostWaitingForAccess, withoutWindows.State);
        Assert.False(withoutWindows.ShowHostAction);
        Assert.False(withoutWindows.ShowWindowsRow);
        Assert.True(withoutWindows.IsApiKeyActionPrimary);
        Assert.Equal(GetAiReadyAction.OpenApiKeySettings, withoutWindows.PrimaryAction);
        AssertSinglePrimary(withoutWindows);
    }

    [Fact]
    public void UnsupportedOrDisabledWindowsAi_HidesWindowsRow()
    {
        var unsupported = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.Ready, "Ready"),
            WindowsState: new AiAvailability(false, WindowsAiProvider.NotSupportedReason),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.False(unsupported.ShowWindowsRow);
        Assert.False(unsupported.ShowWindowsAction);
        Assert.Equal(GetAiReadyAction.None, unsupported.WindowsAction);

        var disabled = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.Ready, "Ready"),
            WindowsState: new AiAvailability(false, WindowsAiProvider.DisabledReason),
            HostNote: null,
            WindowsNote: null,
            IsBusy: false));

        Assert.False(disabled.ShowWindowsRow);
        Assert.False(disabled.ShowWindowsAction);
        Assert.Equal(GetAiReadyAction.None, disabled.WindowsAction);
    }

    [Fact]
    public void HostNote_OverridesDefaultHostStatusLine()
    {
        var p = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: new PortalAiHostState(PortalAiHostPhase.NeedsAccess, "Needs access"),
            WindowsState: null,
            HostNote: "Access request was denied.",
            WindowsNote: null,
            IsBusy: false));

        Assert.Equal("Access request was denied.", p.HostStatusLine);
    }

    private static void AssertSinglePrimary(GetAiReadyPresentation p)
    {
        var count = (p.IsHostActionPrimary ? 1 : 0)
            + (p.IsWindowsActionPrimary ? 1 : 0)
            + (p.IsApiKeyActionPrimary ? 1 : 0);
        Assert.Equal(1, count);
    }
}
