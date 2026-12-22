using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;

namespace AutomationPortal.App.Logic;

/// <summary>Explicit top-level state for the "Get AI ready" setup sheet.</summary>
public enum GetAiReadySheetState
{
    Checking,
    Busy,
    HostReady,
    HostNeedsAccess,
    HostWaitingForAccess,
    HostNotRunning,
    HostNoModel,
    HostNotInstalled,
    HostKeysUnreadable,
}

/// <summary>Actions offered by the "Get AI ready" setup sheet.</summary>
public enum GetAiReadyAction
{
    None,
    GetHost,
    StartHost,
    AllowHost,
    UseHost,
    PrepareWindowsAi,
    UseWindowsAi,
    OpenApiKeySettings,
}

/// <summary>Pure input snapshot for evaluating the "Get AI ready" sheet.</summary>
public sealed record GetAiReadySnapshot(
    PortalAiHostState? HostState,
    AiAvailability? WindowsState,
    string? HostNote,
    string? WindowsNote,
    bool IsBusy);

/// <summary>Resolved presentation state for the "Get AI ready" sheet.</summary>
public sealed record GetAiReadyPresentation(
    GetAiReadySheetState State,
    string HostStatusLine,
    GetAiReadyAction HostAction,
    string? HostActionLabel,
    bool ShowHostAction,
    bool IsHostActionPrimary,
    bool ShowWindowsRow,
    string WindowsStatusLine,
    GetAiReadyAction WindowsAction,
    string? WindowsActionLabel,
    bool ShowWindowsAction,
    bool IsWindowsActionPrimary,
    GetAiReadyAction ApiKeyAction,
    string ApiKeyActionLabel,
    bool ShowApiKeyAction,
    bool IsApiKeyActionPrimary,
    GetAiReadyAction PrimaryAction,
    bool CanTriggerProviderActions);

/// <summary>Pure state model for <c>GetAiReadySheet</c>.</summary>
public static class GetAiReadyStateModel
{
    public static GetAiReadyPresentation Evaluate(GetAiReadySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var state = ResolveState(snapshot);
        var hostStatusLine = ResolveHostStatusLine(snapshot);
        var (hostAction, hostActionLabel) = ResolveHostAction(snapshot);
        var showHostAction = hostAction != GetAiReadyAction.None;

        var showWindowsRow = snapshot.WindowsState is { } w
            && (w.IsAvailable || WindowsAiProvider.CanGetReady(w));
        var windowsStatusLine = snapshot.WindowsNote ?? Strings.Get("GetAiReady_WindowsAbout");
        var (windowsAction, windowsActionLabel) = ResolveWindowsAction(snapshot, showWindowsRow);
        var showWindowsAction = windowsAction != GetAiReadyAction.None;

        var apiKeyAction = GetAiReadyAction.OpenApiKeySettings;
        var apiKeyActionLabel = Strings.Get("GetAiReady_ApiKey");
        const bool showApiKeyAction = true;

        var isHostPrimary = showHostAction;
        var isWindowsPrimary = !isHostPrimary && showWindowsAction;
        var isApiKeyPrimary = !isHostPrimary && !isWindowsPrimary;

        var primaryAction = isHostPrimary
            ? hostAction
            : isWindowsPrimary
                ? windowsAction
                : apiKeyAction;

        return new GetAiReadyPresentation(
            State: state,
            HostStatusLine: hostStatusLine,
            HostAction: hostAction,
            HostActionLabel: hostActionLabel,
            ShowHostAction: showHostAction,
            IsHostActionPrimary: isHostPrimary,
            ShowWindowsRow: showWindowsRow,
            WindowsStatusLine: windowsStatusLine,
            WindowsAction: windowsAction,
            WindowsActionLabel: windowsActionLabel,
            ShowWindowsAction: showWindowsAction,
            IsWindowsActionPrimary: isWindowsPrimary,
            ApiKeyAction: apiKeyAction,
            ApiKeyActionLabel: apiKeyActionLabel,
            ShowApiKeyAction: showApiKeyAction,
            IsApiKeyActionPrimary: isApiKeyPrimary,
            PrimaryAction: primaryAction,
            CanTriggerProviderActions: !snapshot.IsBusy);
    }

    private static GetAiReadySheetState ResolveState(GetAiReadySnapshot snapshot)
    {
        if (snapshot.IsBusy)
            return GetAiReadySheetState.Busy;

        if (snapshot.HostState is null)
            return GetAiReadySheetState.Checking;

        return snapshot.HostState.Phase switch
        {
            PortalAiHostPhase.Ready => GetAiReadySheetState.HostReady,
            PortalAiHostPhase.NeedsAccess or PortalAiHostPhase.AccessRemoved => GetAiReadySheetState.HostNeedsAccess,
            PortalAiHostPhase.WaitingForAccess => GetAiReadySheetState.HostWaitingForAccess,
            PortalAiHostPhase.NotRunning => GetAiReadySheetState.HostNotRunning,
            PortalAiHostPhase.NoModel => GetAiReadySheetState.HostNoModel,
            PortalAiHostPhase.NotInstalled => GetAiReadySheetState.HostNotInstalled,
            PortalAiHostPhase.KeysUnreadable => GetAiReadySheetState.HostKeysUnreadable,
            _ => GetAiReadySheetState.HostNotRunning,
        };
    }

    private static string ResolveHostStatusLine(GetAiReadySnapshot snapshot)
    {
        if (snapshot.HostNote is not null)
            return snapshot.HostNote;

        if (snapshot.HostState is null)
            return Strings.Get("GetAiReady_Checking");

        if (snapshot.HostState.IsReady)
            return Strings.Get("GetAiReady_HostReady");

        return snapshot.HostState.Phase == PortalAiHostPhase.NotInstalled
            ? Strings.Get("GetAiReady_HostNotInstalled")
            : PortalAiHostProvider.Describe(snapshot.HostState);
    }

    private static (GetAiReadyAction Action, string? Label) ResolveHostAction(GetAiReadySnapshot snapshot)
    {
        if (snapshot.HostState is null || snapshot.IsBusy)
            return (GetAiReadyAction.None, null);

        return snapshot.HostState.Phase switch
        {
            PortalAiHostPhase.NotInstalled => (GetAiReadyAction.GetHost, Strings.Get("GetAiReady_Get")),
            PortalAiHostPhase.NotRunning => (GetAiReadyAction.StartHost, Strings.Get("GetAiReady_Start")),
            PortalAiHostPhase.NeedsAccess or PortalAiHostPhase.AccessRemoved => (GetAiReadyAction.AllowHost, Strings.Get("GetAiReady_Allow")),
            PortalAiHostPhase.NoModel => (GetAiReadyAction.StartHost, Strings.Get("GetAiReady_Start")),
            PortalAiHostPhase.Ready => (GetAiReadyAction.UseHost, Strings.Get("GetAiReady_UseHost")),
            _ => (GetAiReadyAction.None, null),
        };
    }

    private static (GetAiReadyAction Action, string? Label) ResolveWindowsAction(GetAiReadySnapshot snapshot, bool showWindowsRow)
    {
        if (!showWindowsRow || snapshot.IsBusy || snapshot.WindowsState is null)
            return (GetAiReadyAction.None, null);

        return WindowsAiProvider.CanGetReady(snapshot.WindowsState)
            ? (GetAiReadyAction.PrepareWindowsAi, Strings.Get("AiSettingsPanel_GetItReady"))
            : (GetAiReadyAction.UseWindowsAi, Strings.Get("GetAiReady_UseWindows"));
    }
}
