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
    /// <summary>The saved keys can't be read or changed, so access can't be used or asked for.</summary>
    KeysUnreadable,
    /// <summary>It is there but gave no usable answer; "Check again" is all there is to do.</summary>
    NotAnswering,
}

public enum HostPrimaryAction
{
    None,
    Get,
    Start,
    /// <summary>It runs already; its own window is where a model is chosen.</summary>
    Open,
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
    /// <summary>There may be a key, but the saved keys can't be read.</summary>
    KeysUnreadable,
}

/// <summary>What the page says above the cards while keys can't be saved, and whether "Start again" can help.</summary>
public sealed record KeysNoticeModel(string StatusLine, bool ShowStartAgain, bool ShowLastGood = false);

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
    /// <summary>Null when keys can be read and saved. "Start again" only when neither waiting nor updating would bring the keys back.</summary>
    /// <param name="hasLastGood">The copy from before the last change still opens: that is offered first, because it loses the least.</param>
    public static KeysNoticeModel? EvaluateKeys(string? keysReadOnlyReason, bool canStartAgain, bool hasLastGood = false) =>
        keysReadOnlyReason is null ? null : new KeysNoticeModel(keysReadOnlyReason, canStartAgain, canStartAgain && hasLastGood);

    public static HostCardModel EvaluateHost(
        PortalAiHostState? state,
        bool isDefault,
        bool hasHostToken,
        bool busy,
        string? note,
        string? keysReadOnlyReason = null)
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
            PortalAiHostPhase.KeysUnreadable => HostCardPhase.KeysUnreadable,
            PortalAiHostPhase.NotAnswering => HostCardPhase.NotAnswering,
            _ => HostCardPhase.NotRunning,
        };
        // Access that couldn't be saved is not worth asking for.
        if (keysReadOnlyReason is not null && phase is HostCardPhase.NeedsAccess or HostCardPhase.AccessRemoved)
        {
            phase = HostCardPhase.KeysUnreadable;
            status = keysReadOnlyReason ?? status;
        }

        var (action, label) = phase switch
        {
            HostCardPhase.NotInstalled => (HostPrimaryAction.Get, Strings.Get("GetAiReady_Get")),
            HostCardPhase.NotRunning => (HostPrimaryAction.Start, Strings.Get("GetAiReady_Start")),
            HostCardPhase.NoModel => (HostPrimaryAction.Open, Strings.Get("GetAiReady_Open")),
            HostCardPhase.NeedsAccess or HostCardPhase.AccessRemoved => (HostPrimaryAction.Allow, Strings.Get("GetAiReady_Allow")),
            HostCardPhase.Ready => (HostPrimaryAction.UseAsDefault, Strings.Get("AiSettingsPanel_UseAsDefault")),
            _ => (HostPrimaryAction.None, (string?)null),
        };

        return new HostCardModel(
            phase,
            status,
            ShowHint: !state.IsReady && note is null && phase is not (HostCardPhase.KeysUnreadable or HostCardPhase.NotAnswering),
            action,
            label,
            PrimaryEnabled: !busy,
            ShowForget: hasHostToken,   // also when the file can't be changed: the host can still be told
            ShowRefresh: true,
            SecondaryEnabled: !busy,
            DisabledReason: busy ? status : null);
    }

    /// <summary>The check itself went wrong: nothing is known about the host, so it isn't called stopped or missing.</summary>
    public static PortalAiHostState HostCheckFailed(Exception ex) =>
        new(PortalAiHostPhase.NotAnswering, Strings.Format("GetAiReady_CheckFailed", ex.Message));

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
        bool isDefault,
        string? keyProblem = null)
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
            : (info.NeedsKey && keyProblem is not null)
                ? (ProviderCardPhase.KeysUnreadable, keyProblem)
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

    /// <summary>Saves a text box value only when it differs from the baseline; otherwise refreshes from the store.</summary>
    public static bool SaveIfEdited(EditBaseline shown, string text, Action save, Action refresh)
    {
        if (shown.IsEdited(text))
        {
            save();
            shown.Set(text);
            return true;
        }
        refresh();
        return false;
    }

    /// <summary>Runs a provider connection check and records either the formatted result or the failure message, replacing any prior status.</summary>
    public static async Task<string> RunConnectionCheckAsync(Func<Task<string>> checkAsync, Action<string> record)
    {
        string text;
        try { text = await checkAsync(); }
        catch (Exception ex) { text = "Couldn't check. " + ex.Message; }
        record(text);
        return text;
    }
}
