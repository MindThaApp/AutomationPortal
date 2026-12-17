using AutomationPortal.Actions.Documents;

namespace AutomationPortal.App.Logic;

/// <summary>Explicit UI state of the Portal AI Host card in Settings › AI.</summary>
public enum AiHostCardState
{
    Checking,
    Busy,
    NotInstalled,
    NotRunning,
    NoModel,
    NeedsAccess,
    AccessRemoved,
    Ready,
    ReadyDefault,
}

/// <summary>The single primary action available on the Portal AI Host card.</summary>
public enum AiHostPrimaryAction
{
    None,
    InstallHost,
    StartHost,
    AllowAccess,
    UseAsDefault,
}

/// <summary>Input snapshot used to evaluate the Portal AI Host card state.</summary>
public sealed record AiHostCardInput(
    PortalAiHostState? HostState,
    string? Note,
    bool IsBusy,
    bool IsDefault,
    bool HasHostToken);

/// <summary>Explicit, unit-tested UI state for the Portal AI Host card.</summary>
public sealed record AiHostCardViewState(
    AiHostCardState State,
    string StatusLine,
    bool ShowHint,
    bool ShowDefaultBadge,
    AiHostPrimaryAction PrimaryAction,
    string? PrimaryActionLabel,
    bool CanRunActions,
    bool ShowForget,
    bool ShowRefresh);

/// <summary>Explicit UI state of the Windows AI card in Settings › AI.</summary>
public enum WindowsAiCardState
{
    Checking,
    GettingReady,
    NeedsSetup,
    Unavailable,
    AvailableDisabled,
    Ready,
    ReadyDefault,
}

/// <summary>The single primary action available on the Windows AI card.</summary>
public enum WindowsAiPrimaryAction
{
    None,
    GetItReady,
    TurnOn,
    UseAsDefault,
}

/// <summary>Input snapshot used to evaluate the Windows AI card state.</summary>
public sealed record WindowsAiCardInput(
    AiAvailability? Availability,
    bool CanGetReady,
    bool IsEnabled,
    bool IsDefault,
    bool DefaultHasSetupProblem,
    string? ProgressNote,
    bool IsBusy);

/// <summary>Explicit, unit-tested UI state for the Windows AI card.</summary>
public sealed record WindowsAiCardViewState(
    WindowsAiCardState State,
    string StatusLine,
    bool ShowDefaultBadge,
    bool ShowSuggestedBadge,
    WindowsAiPrimaryAction PrimaryAction,
    bool ShowGetItReady,
    bool CanGetItReady,
    bool ShowUseAsDefault,
    bool CanToggle,
    bool IsToggleChecked);

/// <summary>Explicit UI state of a cloud or local AI provider card in Settings › AI.</summary>
public enum AiProviderCardState
{
    TurnedOff,
    NeedsKey,
    NeedsEndpoint,
    NeedsDeployment,
    NeedsSetup,
    Ready,
    ReadyDefault,
}

/// <summary>The single primary action available on a cloud or local AI provider card.</summary>
public enum AiProviderPrimaryAction
{
    None,
    TurnOn,
    Configure,
    UseAsDefault,
}

/// <summary>Input snapshot used to evaluate a cloud or local AI provider card.</summary>
public sealed record AiProviderCardInput(
    AiProviderInfo Info,
    AiProviderSettings Settings,
    bool HasKey,
    string EffectiveEndpoint,
    bool IsReady,
    bool IsDefault,
    bool IsExpanded);

/// <summary>Explicit, unit-tested UI state for a cloud or local AI provider card.</summary>
public sealed record AiProviderCardViewState(
    AiProviderCardState State,
    string StatusLine,
    bool ShowDefaultBadge,
    bool ShowToggle,
    bool IsToggleChecked,
    string ExpandLabel,
    AiProviderPrimaryAction PrimaryAction,
    bool ShowKeySection,
    bool ShowRemoveKey,
    bool ShowEndpointSection,
    bool ShowDeploymentSection,
    bool ShowUseAsDefault);

/// <summary>Computes honest status lines, primary actions, and valid controls for Settings › AI cards.</summary>
public static class AiSettingsPanelStateModel
{
    /// <summary>The Portal AI Host card's status line. This page is Settings › AI itself, so it never names that page.</summary>
    public static string HostStatus(PortalAiHostState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Phase switch
        {
            PortalAiHostPhase.NotInstalled => Strings.Get("AiSettingsPanel_HostNotInstalled"),
            PortalAiHostPhase.NeedsAccess => Strings.Get("AiSettingsPanel_HostNeedsAccess"),
            _ => PortalAiHostProvider.Describe(state).TrimEnd('.') + ".",
        };
    }

    /// <summary>"Claude (Anthropic)" becomes "Claude".</summary>
    public static string ShortName(AiProviderInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var i = info.Name.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? info.Name[..i] : info.Name;
    }

    /// <summary>The line under a provider's name. Wording for this page: it is already on Settings › AI, so it says what to do, not where.</summary>
    public static string ProviderStatusText(AiProviderInfo info, AiProviderSettings settings, bool hasKey, string endpoint, bool ready)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(settings);

        if (ready) return Strings.Get("AiSettingsPanel_ReadyToUse");
        var isClaude = info.Id == AiProviderIds.Claude;
        if (!isClaude && !settings.Enabled) return Strings.Get("AiSettingsPanel_TurnedOff");
        var name = ShortName(info);
        if (info.NeedsKey && !hasKey) return $"Add your key to start using {name}.";
        if (info.NeedsEndpoint && string.IsNullOrWhiteSpace(endpoint)) return $"Enter the address to start using {name}.";
        if (info.UsesDeployment && string.IsNullOrWhiteSpace(settings.Deployment)) return $"Enter the deployment name to start using {name}.";
        return $"Finish setting up {name} to start using it.";
    }

    public static AiHostCardViewState EvaluateHost(AiHostCardInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var hostState = input.HostState;
        if (hostState is null)
        {
            return new AiHostCardViewState(
                State: input.IsBusy ? AiHostCardState.Busy : AiHostCardState.Checking,
                StatusLine: input.Note ?? Strings.Get("AiSettingsPanel_CheckingThisPC"),
                ShowHint: false,
                ShowDefaultBadge: input.IsDefault,
                PrimaryAction: AiHostPrimaryAction.None,
                PrimaryActionLabel: null,
                CanRunActions: false,
                ShowForget: false,
                ShowRefresh: false);
        }

        var state = input.IsBusy
            ? AiHostCardState.Busy
            : hostState.Phase switch
            {
                PortalAiHostPhase.NotInstalled => AiHostCardState.NotInstalled,
                PortalAiHostPhase.NotRunning => AiHostCardState.NotRunning,
                PortalAiHostPhase.NoModel => AiHostCardState.NoModel,
                PortalAiHostPhase.NeedsAccess => AiHostCardState.NeedsAccess,
                PortalAiHostPhase.AccessRemoved => AiHostCardState.AccessRemoved,
                PortalAiHostPhase.Ready => input.IsDefault ? AiHostCardState.ReadyDefault : AiHostCardState.Ready,
                _ => AiHostCardState.NotRunning,
            };

        string statusLine;
        if (input.Note is not null)
        {
            statusLine = input.Note;
        }
        else if (hostState.IsReady)
        {
            statusLine = hostState.Capabilities is { ModelName: { } model, ContextTokens: > 0 and var ctx }
                ? Strings.Format("AiSettingsPanel_HostReady", model, ctx)
                : Strings.Get("AiSettingsPanel_HostReadyNoDetail");
        }
        else
        {
            statusLine = HostStatus(hostState);
        }

        var (primaryAction, primaryLabel) = hostState.Phase switch
        {
            PortalAiHostPhase.NotInstalled => (AiHostPrimaryAction.InstallHost, Strings.Get("GetAiReady_Get")),
            PortalAiHostPhase.NotRunning or PortalAiHostPhase.NoModel => (AiHostPrimaryAction.StartHost, Strings.Get("GetAiReady_Start")),
            PortalAiHostPhase.NeedsAccess or PortalAiHostPhase.AccessRemoved => (AiHostPrimaryAction.AllowAccess, Strings.Get("GetAiReady_Allow")),
            PortalAiHostPhase.Ready when !input.IsDefault => (AiHostPrimaryAction.UseAsDefault, Strings.Get("AiSettingsPanel_UseAsDefault")),
            _ => (AiHostPrimaryAction.None, (string?)null),
        };

        return new AiHostCardViewState(
            State: state,
            StatusLine: statusLine,
            ShowHint: !hostState.IsReady && input.Note is null,
            ShowDefaultBadge: input.IsDefault,
            PrimaryAction: primaryAction,
            PrimaryActionLabel: primaryLabel,
            CanRunActions: !input.IsBusy,
            ShowForget: input.HasHostToken,
            ShowRefresh: true);
    }

    public static WindowsAiCardViewState EvaluateWindowsAi(WindowsAiCardInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var availability = input.Availability;
        var available = availability?.IsAvailable == true;

        var state = input.IsBusy
            ? WindowsAiCardState.GettingReady
            : availability is null
                ? WindowsAiCardState.Checking
                : available
                    ? !input.IsEnabled
                        ? WindowsAiCardState.AvailableDisabled
                        : input.IsDefault
                            ? WindowsAiCardState.ReadyDefault
                            : WindowsAiCardState.Ready
                    : input.CanGetReady
                        ? WindowsAiCardState.NeedsSetup
                        : WindowsAiCardState.Unavailable;

        var statusLine = input.ProgressNote
            ?? (availability is null
                ? Strings.Get("AiSettingsPanel_CheckingThisPC")
                : available
                    ? (input.IsEnabled
                        ? Strings.Get("AiSettingsPanel_ReadyToUseFree")
                        : Strings.Get("AiSettingsPanel_AvailableOnThisPC"))
                    : availability.Reason + ".");

        var showGetItReady = availability is not null && input.CanGetReady;
        var showUseAsDefault = available && !input.IsDefault && input.IsEnabled;
        var primaryAction = showGetItReady
            ? WindowsAiPrimaryAction.GetItReady
            : showUseAsDefault
                ? WindowsAiPrimaryAction.UseAsDefault
                : available && !input.IsEnabled
                    ? WindowsAiPrimaryAction.TurnOn
                    : WindowsAiPrimaryAction.None;

        return new WindowsAiCardViewState(
            State: state,
            StatusLine: statusLine,
            ShowDefaultBadge: input.IsDefault,
            ShowSuggestedBadge: !input.IsDefault && available && input.DefaultHasSetupProblem,
            PrimaryAction: primaryAction,
            ShowGetItReady: showGetItReady,
            CanGetItReady: showGetItReady && !input.IsBusy,
            ShowUseAsDefault: showUseAsDefault,
            CanToggle: available && !input.IsBusy,
            IsToggleChecked: available && input.IsEnabled);
    }

    public static AiProviderCardViewState EvaluateProvider(AiProviderCardInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Info);
        ArgumentNullException.ThrowIfNull(input.Settings);

        var isClaude = input.Info.Id == AiProviderIds.Claude;
        var state = input.IsReady
            ? (input.IsDefault ? AiProviderCardState.ReadyDefault : AiProviderCardState.Ready)
            : !isClaude && !input.Settings.Enabled
                ? AiProviderCardState.TurnedOff
                : input.Info.NeedsKey && !input.HasKey
                    ? AiProviderCardState.NeedsKey
                    : input.Info.NeedsEndpoint && string.IsNullOrWhiteSpace(input.EffectiveEndpoint)
                        ? AiProviderCardState.NeedsEndpoint
                        : input.Info.UsesDeployment && string.IsNullOrWhiteSpace(input.Settings.Deployment)
                            ? AiProviderCardState.NeedsDeployment
                            : AiProviderCardState.NeedsSetup;

        var primaryAction = state switch
        {
            AiProviderCardState.TurnedOff => AiProviderPrimaryAction.TurnOn,
            AiProviderCardState.NeedsKey
                or AiProviderCardState.NeedsEndpoint
                or AiProviderCardState.NeedsDeployment
                or AiProviderCardState.NeedsSetup => AiProviderPrimaryAction.Configure,
            AiProviderCardState.Ready => AiProviderPrimaryAction.UseAsDefault,
            _ => AiProviderPrimaryAction.None,
        };

        var showKeySection = input.Info.NeedsKey || input.Info.OptionalKey;

        return new AiProviderCardViewState(
            State: state,
            StatusLine: ProviderStatusText(input.Info, input.Settings, input.HasKey, input.EffectiveEndpoint, input.IsReady),
            ShowDefaultBadge: input.IsDefault,
            ShowToggle: !isClaude,
            IsToggleChecked: input.Settings.Enabled,
            ExpandLabel: input.IsExpanded ? "Hide" : "Set up",
            PrimaryAction: primaryAction,
            ShowKeySection: showKeySection,
            ShowRemoveKey: showKeySection && input.HasKey,
            ShowEndpointSection: input.Info.NeedsEndpoint || input.Info.IsLocal,
            ShowDeploymentSection: input.Info.UsesDeployment,
            ShowUseAsDefault: !input.IsDefault);
    }
}
