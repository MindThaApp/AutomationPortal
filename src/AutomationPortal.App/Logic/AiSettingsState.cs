using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;

namespace AutomationPortal.App.Logic;

public enum HostCardPhase
{
    Checking,
    NotInstalled,
    NotRunning,
    NoModel,
    NeedsAccess,
    AccessRemoved,
    Ready,
    ReadyDefault,
}

public enum HostPrimaryAction
{
    None,
    Get,
    Start,
    Allow,
    UseAsDefault,
}

public sealed record HostCardModel(
    HostCardPhase Phase,
    string StatusLine,
    bool ShowHint,
    HostPrimaryAction PrimaryAction,
    string? PrimaryLabel,
    bool PrimaryEnabled,
    bool ShowForget,
    bool ShowRefresh,
    bool SecondaryEnabled,
    string? DisabledReason);

public enum WindowsAiCardPhase
{
    Checking,
    Busy,
    Unavailable,
    NeedsDownload,
    AvailableOff,
    Ready,
    ReadyDefault,
}

public enum WindowsAiPrimaryAction
{
    None,
    GetItReady,
    UseAsDefault,
}

public sealed record WindowsAiCardModel(
    WindowsAiCardPhase Phase,
    string StatusLine,
    bool ShowDefaultBadge,
    bool ShowSuggestedBadge,
    WindowsAiPrimaryAction PrimaryAction,
    string? PrimaryLabel,
    bool PrimaryEnabled,
    bool ToggleEnabled,
    bool ToggleChecked,
    string? ToggleDisabledReason);

public enum ProviderCardPhase
{
    TurnedOff,
    NeedsKey,
    NeedsEndpoint,
    NeedsDeployment,
    Incomplete,
    Ready,
    ReadyDefault,
}

public sealed record ProviderCardModel(
    ProviderCardPhase Phase,
    string StatusLine,
    bool ShowDefaultBadge,
    bool CanFindModels,
    bool CanTest,
    bool ShowUseAsDefault,
    bool CanUseAsDefault,
    string? DisabledReason);

/// <summary>
/// Explicit state model for every card in Settings › AI. Each state has one honest status line,
/// one primary action that fixes it (when applicable), and disables or hides controls that cannot
/// take effect in the current state with a reason tooltip.
/// </summary>
public static class AiSettingsState
{
    public static HostCardModel EvaluateHost(
        PortalAiHostState? state,
        bool isDefault,
        bool hasHostToken,
        bool busy,
        string? note)
    {
        if (state is null)
        {
            var checking = note ?? Strings.Get("AiSettingsPanel_CheckingThisPC");
            return new HostCardModel(
                HostCardPhase.Checking,
                checking,
                ShowHint: false,
                HostPrimaryAction.None,
                PrimaryLabel: null,
                PrimaryEnabled: false,
                ShowForget: false,
                ShowRefresh: false,
                SecondaryEnabled: false,
                DisabledReason: checking);
        }

        string status;
        if (note is not null)
        {
            status = note;
        }
        else if (state.IsReady)
        {
            status = state.Capabilities is { ModelName: { } model, ContextTokens: > 0 and var ctx }
                ? Strings.Format("AiSettingsPanel_HostReady", model, ctx)
                : Strings.Get("AiSettingsPanel_HostReadyNoDetail");
        }
        else
        {
            status = HostStatus(state);
        }

        var phase = state.Phase switch
        {
            PortalAiHostPhase.NotInstalled => HostCardPhase.NotInstalled,
            PortalAiHostPhase.NotRunning => HostCardPhase.NotRunning,
            PortalAiHostPhase.NoModel => HostCardPhase.NoModel,
            PortalAiHostPhase.NeedsAccess => HostCardPhase.NeedsAccess,
            PortalAiHostPhase.AccessRemoved => HostCardPhase.AccessRemoved,
            PortalAiHostPhase.Ready => isDefault ? HostCardPhase.ReadyDefault : HostCardPhase.Ready,
            _ => HostCardPhase.NotRunning,
        };

        var (action, label) = phase switch
        {
            HostCardPhase.NotInstalled => (HostPrimaryAction.Get, Strings.Get("GetAiReady_Get")),
            HostCardPhase.NotRunning or HostCardPhase.NoModel => (HostPrimaryAction.Start, Strings.Get("GetAiReady_Start")),
            HostCardPhase.NeedsAccess or HostCardPhase.AccessRemoved => (HostPrimaryAction.Allow, Strings.Get("GetAiReady_Allow")),
            HostCardPhase.Ready => (HostPrimaryAction.UseAsDefault, Strings.Get("AiSettingsPanel_UseAsDefault")),
            _ => (HostPrimaryAction.None, (string?)null),
        };

        return new HostCardModel(
            phase,
            status,
            ShowHint: !state.IsReady && note is null,
            action,
            label,
            PrimaryEnabled: !busy,
            ShowForget: hasHostToken,
            ShowRefresh: true,
            SecondaryEnabled: !busy,
            DisabledReason: busy ? status : null);
    }

    public static string HostStatus(PortalAiHostState state) => state.Phase switch
    {
        PortalAiHostPhase.NotInstalled => Strings.Get("AiSettingsPanel_HostNotInstalled"),
        PortalAiHostPhase.NeedsAccess => Strings.Get("AiSettingsPanel_HostNeedsAccess"),
        _ => PortalAiHostProvider.Describe(state).TrimEnd('.') + ".",
    };

    public static WindowsAiCardModel EvaluateWindowsAi(
        AiAvailability? state,
        bool enabled,
        bool isDefault,
        bool defaultHasProblem,
        bool busy,
        string? progressNote)
    {
        var available = state?.IsAvailable == true;
        var suggested = available && !isDefault && defaultHasProblem;

        if (busy)
        {
            var busyStatus = progressNote ?? Strings.Get("AiSettingsPanel_WindowsIsGettingOn");
            return new WindowsAiCardModel(
                WindowsAiCardPhase.Busy,
                busyStatus,
                ShowDefaultBadge: isDefault,
                ShowSuggestedBadge: suggested,
                WindowsAiPrimaryAction.None,
                PrimaryLabel: null,
                PrimaryEnabled: false,
                ToggleEnabled: false,
                ToggleChecked: available && enabled,
                ToggleDisabledReason: busyStatus);
        }

        if (state is null)
        {
            var checking = Strings.Get("AiSettingsPanel_CheckingThisPC");
            return new WindowsAiCardModel(
                WindowsAiCardPhase.Checking,
                checking,
                ShowDefaultBadge: isDefault,
                ShowSuggestedBadge: false,
                WindowsAiPrimaryAction.None,
                PrimaryLabel: null,
                PrimaryEnabled: false,
                ToggleEnabled: false,
                ToggleChecked: false,
                ToggleDisabledReason: checking);
        }

        if (!available)
        {
            var reason = progressNote ?? ((state.Reason ?? "").TrimEnd('.') + ".");
            var canGetReady = WindowsAiProvider.CanGetReady(state);
            return new WindowsAiCardModel(
                canGetReady ? WindowsAiCardPhase.NeedsDownload : WindowsAiCardPhase.Unavailable,
                reason,
                ShowDefaultBadge: isDefault,
                ShowSuggestedBadge: false,
                canGetReady ? WindowsAiPrimaryAction.GetItReady : WindowsAiPrimaryAction.None,
                canGetReady ? Strings.Get("AiSettingsPanel_GetItReady") : null,
                PrimaryEnabled: canGetReady,
                ToggleEnabled: false,
                ToggleChecked: false,
                ToggleDisabledReason: reason);
        }

        if (!enabled)
        {
            return new WindowsAiCardModel(
                WindowsAiCardPhase.AvailableOff,
                progressNote ?? Strings.Get("AiSettingsPanel_AvailableOnThisPC"),
                ShowDefaultBadge: isDefault,
                ShowSuggestedBadge: suggested,
                WindowsAiPrimaryAction.None,
                PrimaryLabel: null,
                PrimaryEnabled: false,
                ToggleEnabled: true,
                ToggleChecked: false,
                ToggleDisabledReason: null);
        }

        var readyStatus = progressNote ?? Strings.Get("AiSettingsPanel_ReadyToUseFree");
        return new WindowsAiCardModel(
            isDefault ? WindowsAiCardPhase.ReadyDefault : WindowsAiCardPhase.Ready,
            readyStatus,
            ShowDefaultBadge: isDefault,
            ShowSuggestedBadge: suggested,
            isDefault ? WindowsAiPrimaryAction.None : WindowsAiPrimaryAction.UseAsDefault,
            isDefault ? null : Strings.Get("AiSettingsPanel_UseAsDefault"),
            PrimaryEnabled: !isDefault,
            ToggleEnabled: true,
            ToggleChecked: true,
            ToggleDisabledReason: null);
    }

    public static ProviderCardModel EvaluateProvider(
        AiProviderInfo info,
        AiProviderSettings settings,
        bool hasKey,
        string endpoint,
        bool ready,
        bool isDefault)
    {
        if (ready)
        {
            return new ProviderCardModel(
                isDefault ? ProviderCardPhase.ReadyDefault : ProviderCardPhase.Ready,
                Strings.Get("AiSettingsPanel_ReadyToUse"),
                ShowDefaultBadge: isDefault,
                CanFindModels: true,
                CanTest: true,
                ShowUseAsDefault: !isDefault,
                CanUseAsDefault: !isDefault,
                DisabledReason: null);
        }

        var isClaude = info.Id == AiProviderIds.Claude;
        var name = ShortName(info);
        var (phase, status) = (!isClaude && !settings.Enabled)
            ? (ProviderCardPhase.TurnedOff, Strings.Get("AiSettingsPanel_TurnedOff"))
            : (info.NeedsKey && !hasKey)
                ? (ProviderCardPhase.NeedsKey, $"Add your key to start using {name}.")
                : (info.NeedsEndpoint && string.IsNullOrWhiteSpace(endpoint))
                    ? (ProviderCardPhase.NeedsEndpoint, $"Enter the address to start using {name}.")
                    : (info.UsesDeployment && string.IsNullOrWhiteSpace(settings.Deployment))
                        ? (ProviderCardPhase.NeedsDeployment, $"Enter the deployment name to start using {name}.")
                        : (ProviderCardPhase.Incomplete, $"Finish setting up {name} to start using it.");

        return new ProviderCardModel(
            phase,
            status,
            ShowDefaultBadge: isDefault,
            CanFindModels: false,
            CanTest: false,
            ShowUseAsDefault: false,
            CanUseAsDefault: false,
            DisabledReason: status);
    }

    /// <summary>"Claude (Anthropic)" becomes "Claude".</summary>
    public static string ShortName(AiProviderInfo info)
    {
        var i = info.Name.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? info.Name[..i] : info.Name;
    }
}
