using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class AiSettingsPanelStateModelTests
{
    private static readonly AiProviderInfo CloudProvider = new(
        Id: "openai",
        Name: "OpenAI (ChatGPT)",
        Help: "Help text",
        IsLocal: false,
        NeedsKey: true,
        OptionalKey: false,
        NeedsEndpoint: false,
        UsesDeployment: false,
        DefaultEndpoint: null);

    private static readonly AiProviderInfo ClaudeProvider = new(
        Id: AiProviderIds.Claude,
        Name: "Claude (Anthropic)",
        Help: "Help text",
        IsLocal: false,
        NeedsKey: true,
        OptionalKey: false,
        NeedsEndpoint: false,
        UsesDeployment: false,
        DefaultEndpoint: null);

    private static readonly AiProviderInfo AzureProvider = new(
        Id: "azure",
        Name: "Azure OpenAI",
        Help: "Help text",
        IsLocal: false,
        NeedsKey: true,
        OptionalKey: false,
        NeedsEndpoint: true,
        UsesDeployment: true,
        DefaultEndpoint: null);

    private static readonly AiProviderInfo LocalProvider = new(
        Id: "ollama",
        Name: "Ollama",
        Help: "Help text",
        IsLocal: true,
        NeedsKey: false,
        OptionalKey: true,
        NeedsEndpoint: false,
        UsesDeployment: false,
        DefaultEndpoint: "http://localhost:11434");

    // ---- Portal AI Host card -----------------------------------------------------------------------

    [Fact]
    public void Host_null_state_is_checking_with_no_actions()
    {
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: null,
            Note: null,
            IsBusy: false,
            IsDefault: false,
            HasHostToken: true));

        Assert.Equal(AiHostCardState.Checking, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_CheckingThisPC"), view.StatusLine);
        Assert.False(view.ShowHint);
        Assert.Equal(AiHostPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryActionLabel);
        Assert.False(view.CanRunActions);
        Assert.False(view.ShowForget);
        Assert.False(view.ShowRefresh);
    }

    [Theory]
    [InlineData(PortalAiHostPhase.NotInstalled, AiHostCardState.NotInstalled, AiHostPrimaryAction.InstallHost)]
    [InlineData(PortalAiHostPhase.NotRunning, AiHostCardState.NotRunning, AiHostPrimaryAction.StartHost)]
    [InlineData(PortalAiHostPhase.NoModel, AiHostCardState.NoModel, AiHostPrimaryAction.StartHost)]
    [InlineData(PortalAiHostPhase.NeedsAccess, AiHostCardState.NeedsAccess, AiHostPrimaryAction.AllowAccess)]
    [InlineData(PortalAiHostPhase.AccessRemoved, AiHostCardState.AccessRemoved, AiHostPrimaryAction.AllowAccess)]
    public void Host_prerequisite_states_map_to_single_primary_action_and_hint(
        PortalAiHostPhase phase,
        AiHostCardState expectedState,
        AiHostPrimaryAction expectedAction)
    {
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: new PortalAiHostState(phase, "Status detail."),
            Note: null,
            IsBusy: false,
            IsDefault: false,
            HasHostToken: false));

        Assert.Equal(expectedState, view.State);
        Assert.Equal(expectedAction, view.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(view.PrimaryActionLabel));
        Assert.True(view.ShowHint);
        Assert.True(view.CanRunActions);
        Assert.True(view.ShowRefresh);
        Assert.False(view.ShowForget);
    }

    [Fact]
    public void Host_ready_not_default_offers_use_as_default_and_shows_model_details()
    {
        var caps = new PortalAiHostCapabilities(1, true, null, "Phi-4", 16384, 4096, true, true, true, true);
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: new PortalAiHostState(PortalAiHostPhase.Ready, "Ready", caps),
            Note: null,
            IsBusy: false,
            IsDefault: false,
            HasHostToken: true));

        Assert.Equal(AiHostCardState.Ready, view.State);
        Assert.Equal(Strings.Format("AiSettingsPanel_HostReady", "Phi-4", 16384), view.StatusLine);
        Assert.False(view.ShowHint);
        Assert.False(view.ShowDefaultBadge);
        Assert.Equal(AiHostPrimaryAction.UseAsDefault, view.PrimaryAction);
        Assert.Equal(Strings.Get("AiSettingsPanel_UseAsDefault"), view.PrimaryActionLabel);
        Assert.True(view.ShowForget);
        Assert.True(view.ShowRefresh);
    }

    [Fact]
    public void Host_ready_default_hides_primary_action_and_shows_default_badge()
    {
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: new PortalAiHostState(PortalAiHostPhase.Ready, "Ready"),
            Note: null,
            IsBusy: false,
            IsDefault: true,
            HasHostToken: false));

        Assert.Equal(AiHostCardState.ReadyDefault, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_HostReadyNoDetail"), view.StatusLine);
        Assert.True(view.ShowDefaultBadge);
        Assert.Equal(AiHostPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryActionLabel);
    }

    [Fact]
    public void Host_busy_disables_actions_and_prefers_note()
    {
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: new PortalAiHostState(PortalAiHostPhase.NotRunning, "Not running"),
            Note: "Starting...",
            IsBusy: true,
            IsDefault: false,
            HasHostToken: false));

        Assert.Equal(AiHostCardState.Busy, view.State);
        Assert.Equal("Starting...", view.StatusLine);
        Assert.False(view.ShowHint);
        Assert.False(view.CanRunActions);
    }

    // ---- Windows AI card ---------------------------------------------------------------------------

    [Fact]
    public void WindowsAi_null_availability_is_checking()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: null,
            CanGetReady: false,
            IsEnabled: false,
            IsDefault: false,
            DefaultHasSetupProblem: true,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.Checking, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_CheckingThisPC"), view.StatusLine);
        Assert.Equal(WindowsAiPrimaryAction.None, view.PrimaryAction);
        Assert.False(view.CanToggle);
        Assert.False(view.ShowGetItReady);
        Assert.False(view.ShowSuggestedBadge);
    }

    [Fact]
    public void WindowsAi_needs_setup_shows_get_it_ready_primary_action()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(false, "Model not downloaded"),
            CanGetReady: true,
            IsEnabled: false,
            IsDefault: false,
            DefaultHasSetupProblem: false,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.NeedsSetup, view.State);
        Assert.Equal("Model not downloaded.", view.StatusLine);
        Assert.Equal(WindowsAiPrimaryAction.GetItReady, view.PrimaryAction);
        Assert.True(view.ShowGetItReady);
        Assert.True(view.CanGetItReady);
        Assert.False(view.CanToggle);
    }

    [Fact]
    public void WindowsAi_getting_ready_disables_button_and_shows_progress()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(false, "Model not downloaded"),
            CanGetReady: true,
            IsEnabled: false,
            IsDefault: false,
            DefaultHasSetupProblem: false,
            ProgressNote: "Downloading 45%",
            IsBusy: true));

        Assert.Equal(WindowsAiCardState.GettingReady, view.State);
        Assert.Equal("Downloading 45%", view.StatusLine);
        Assert.True(view.ShowGetItReady);
        Assert.False(view.CanGetItReady);
        Assert.False(view.CanToggle);
    }

    [Fact]
    public void WindowsAi_unavailable_has_no_actions()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(false, "Requires a Copilot+ PC"),
            CanGetReady: false,
            IsEnabled: false,
            IsDefault: false,
            DefaultHasSetupProblem: true,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.Unavailable, view.State);
        Assert.Equal("Requires a Copilot+ PC.", view.StatusLine);
        Assert.Equal(WindowsAiPrimaryAction.None, view.PrimaryAction);
        Assert.False(view.ShowGetItReady);
        Assert.False(view.CanToggle);
    }

    [Fact]
    public void WindowsAi_available_disabled_suggests_turn_on_and_shows_suggested_badge()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(true),
            CanGetReady: false,
            IsEnabled: false,
            IsDefault: false,
            DefaultHasSetupProblem: true,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.AvailableDisabled, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_AvailableOnThisPC"), view.StatusLine);
        Assert.Equal(WindowsAiPrimaryAction.TurnOn, view.PrimaryAction);
        Assert.True(view.ShowSuggestedBadge);
        Assert.False(view.ShowDefaultBadge);
        Assert.True(view.CanToggle);
        Assert.False(view.IsToggleChecked);
        Assert.False(view.ShowUseAsDefault);
    }

    [Fact]
    public void WindowsAi_ready_non_default_offers_use_as_default()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(true),
            CanGetReady: false,
            IsEnabled: true,
            IsDefault: false,
            DefaultHasSetupProblem: false,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.Ready, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_ReadyToUseFree"), view.StatusLine);
        Assert.Equal(WindowsAiPrimaryAction.UseAsDefault, view.PrimaryAction);
        Assert.True(view.ShowUseAsDefault);
        Assert.True(view.IsToggleChecked);
    }

    [Fact]
    public void WindowsAi_ready_default_shows_default_badge_and_no_primary_action()
    {
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: new AiAvailability(true),
            CanGetReady: false,
            IsEnabled: true,
            IsDefault: true,
            DefaultHasSetupProblem: true,
            ProgressNote: null,
            IsBusy: false));

        Assert.Equal(WindowsAiCardState.ReadyDefault, view.State);
        Assert.Equal(WindowsAiPrimaryAction.None, view.PrimaryAction);
        Assert.True(view.ShowDefaultBadge);
        Assert.False(view.ShowSuggestedBadge);
        Assert.False(view.ShowUseAsDefault);
    }

    // ---- Cloud & Local provider cards --------------------------------------------------------------

    [Fact]
    public void Provider_turned_off_shows_turn_on_primary_action()
    {
        var view = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: CloudProvider,
            Settings: new AiProviderSettings { Enabled = false },
            HasKey: false,
            EffectiveEndpoint: "",
            IsReady: false,
            IsDefault: false,
            IsExpanded: false));

        Assert.Equal(AiProviderCardState.TurnedOff, view.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_TurnedOff"), view.StatusLine);
        Assert.Equal(AiProviderPrimaryAction.TurnOn, view.PrimaryAction);
        Assert.True(view.ShowToggle);
        Assert.False(view.IsToggleChecked);
        Assert.Equal("Set up", view.ExpandLabel);
        Assert.True(view.ShowKeySection);
        Assert.False(view.ShowRemoveKey);
    }

    [Fact]
    public void Provider_claude_never_shows_toggle_and_asks_for_key_when_missing()
    {
        var view = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: ClaudeProvider,
            Settings: new AiProviderSettings { Enabled = false },
            HasKey: false,
            EffectiveEndpoint: "",
            IsReady: false,
            IsDefault: true,
            IsExpanded: true));

        Assert.Equal(AiProviderCardState.NeedsKey, view.State);
        Assert.Equal("Add your key to start using Claude.", view.StatusLine);
        Assert.Equal(AiProviderPrimaryAction.Configure, view.PrimaryAction);
        Assert.False(view.ShowToggle);
        Assert.True(view.ShowDefaultBadge);
        Assert.False(view.ShowUseAsDefault);
        Assert.Equal("Hide", view.ExpandLabel);
    }

    [Fact]
    public void Provider_missing_endpoint_and_deployment_report_exact_causes()
    {
        var missingEndpoint = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: AzureProvider,
            Settings: new AiProviderSettings { Enabled = true, Deployment = "gpt-4o" },
            HasKey: true,
            EffectiveEndpoint: "",
            IsReady: false,
            IsDefault: false,
            IsExpanded: true));

        Assert.Equal(AiProviderCardState.NeedsEndpoint, missingEndpoint.State);
        Assert.Equal("Enter the address to start using Azure OpenAI.", missingEndpoint.StatusLine);
        Assert.True(missingEndpoint.ShowEndpointSection);
        Assert.True(missingEndpoint.ShowDeploymentSection);
        Assert.True(missingEndpoint.ShowRemoveKey);

        var missingDeployment = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: AzureProvider,
            Settings: new AiProviderSettings { Enabled = true, Deployment = "" },
            HasKey: true,
            EffectiveEndpoint: "https://example.openai.azure.com",
            IsReady: false,
            IsDefault: false,
            IsExpanded: true));

        Assert.Equal(AiProviderCardState.NeedsDeployment, missingDeployment.State);
        Assert.Equal("Enter the deployment name to start using Azure OpenAI.", missingDeployment.StatusLine);
    }

    [Fact]
    public void Provider_ready_and_ready_default_states()
    {
        var ready = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: LocalProvider,
            Settings: new AiProviderSettings { Enabled = true },
            HasKey: false,
            EffectiveEndpoint: "http://localhost:11434",
            IsReady: true,
            IsDefault: false,
            IsExpanded: false));

        Assert.Equal(AiProviderCardState.Ready, ready.State);
        Assert.Equal(Strings.Get("AiSettingsPanel_ReadyToUse"), ready.StatusLine);
        Assert.Equal(AiProviderPrimaryAction.UseAsDefault, ready.PrimaryAction);
        Assert.True(ready.ShowEndpointSection);
        Assert.True(ready.ShowKeySection);
        Assert.False(ready.ShowRemoveKey);
        Assert.True(ready.ShowUseAsDefault);

        var readyDefault = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: LocalProvider,
            Settings: new AiProviderSettings { Enabled = true },
            HasKey: false,
            EffectiveEndpoint: "http://localhost:11434",
            IsReady: true,
            IsDefault: true,
            IsExpanded: false));

        Assert.Equal(AiProviderCardState.ReadyDefault, readyDefault.State);
        Assert.Equal(AiProviderPrimaryAction.None, readyDefault.PrimaryAction);
        Assert.True(readyDefault.ShowDefaultBadge);
        Assert.False(readyDefault.ShowUseAsDefault);
    }

    [Fact]
    public void ShortName_strips_parenthetical_suffix()
    {
        Assert.Equal("Claude", AiSettingsPanelStateModel.ShortName(ClaudeProvider));
        Assert.Equal("Ollama", AiSettingsPanelStateModel.ShortName(LocalProvider));
    }

    [Fact]
    public void Null_inputs_throw_argument_null_exception()
    {
        Assert.Throws<ArgumentNullException>(() => AiSettingsPanelStateModel.EvaluateHost(null!));
        Assert.Throws<ArgumentNullException>(() => AiSettingsPanelStateModel.EvaluateWindowsAi(null!));
        Assert.Throws<ArgumentNullException>(() => AiSettingsPanelStateModel.EvaluateProvider(null!));
    }
}
