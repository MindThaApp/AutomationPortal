namespace AutomationPortal.App.Logic;

/// <summary>The single primary action available on a Connected apps row.</summary>
public enum ConnectedAppActionKind
{
    None,
    GetFromStore,
    OpenApp,
}

/// <summary>Explicit, unit-tested UI state for one row in Settings › Connected apps.</summary>
public sealed record ConnectedAppRowState(
    SiblingStatus Status,
    string StatusSummary,
    string StatusLine,
    ConnectedAppActionKind PrimaryAction,
    string? PrimaryActionLabel,
    bool PrimaryActionIsAccent,
    string? PrimaryActionTooltip,
    string? StoreUri);

/// <summary>Explicit, unit-tested UI state for the Settings › Connected apps panel header and loading view.</summary>
public sealed record ConnectedAppsPanelState(
    bool IsChecking,
    bool CanRefresh,
    string RefreshTooltip,
    string? CheckingStatusLine);

/// <summary>Computes the honest status line and valid controls for every Connected apps state.</summary>
public static class ConnectedAppsStateModel
{
    public static ConnectedAppsPanelState EvaluatePanel(bool isChecking, bool hasLoadedOnce) => new(
        IsChecking: isChecking,
        CanRefresh: !isChecking,
        RefreshTooltip: isChecking
            ? Strings.Get("ConnectedAppsPanel_RefreshBusyTooltip")
            : Strings.Get("ConnectedAppsPanel_RefreshTooltip"),
        CheckingStatusLine: isChecking && !hasLoadedOnce
            ? Strings.Get("ConnectedAppsPanel_Checking")
            : null);

    public static ConnectedAppRowState EvaluateRow(
        SiblingStatus status,
        string appName,
        string blurb,
        string? storeProductId,
        bool hasOpen,
        bool isDeskPal = false)
    {
        var summary = StatusSummary(status);
        var statusLine = status == SiblingStatus.ControlOff
            ? $"{summary}. {(isDeskPal ? Strings.Get("ConnectedAppsPanel_FixDeskPal") : Strings.Get("ConnectedAppsPanel_FixPpm"))}"
            : $"{summary}. {blurb}";

        return status switch
        {
            SiblingStatus.NotInstalled => EvaluateNotInstalled(summary, statusLine, appName, storeProductId),
            SiblingStatus.ControlOff => hasOpen
                ? new ConnectedAppRowState(
                    status,
                    summary,
                    statusLine,
                    ConnectedAppActionKind.OpenApp,
                    Strings.Get("ConnectedAppsPanel_Open"),
                    PrimaryActionIsAccent: true,
                    Strings.Format("ConnectedAppsPanel_OpenToTurnOnControl", appName),
                    StoreUri: null)
                : NoAction(status, summary, statusLine),
            SiblingStatus.Installed or SiblingStatus.Running => hasOpen
                ? new ConnectedAppRowState(
                    status,
                    summary,
                    statusLine,
                    ConnectedAppActionKind.OpenApp,
                    Strings.Get("ConnectedAppsPanel_Open"),
                    PrimaryActionIsAccent: false,
                    Strings.Format("ConnectedAppsPanel_OpenApp", appName),
                    StoreUri: null)
                : NoAction(status, summary, statusLine),
            _ => NoAction(status, summary, statusLine),
        };
    }

    private static ConnectedAppRowState EvaluateNotInstalled(string summary, string statusLine, string appName, string? storeProductId)
    {
        var storeUri = ConnectedApps.StoreUri(storeProductId);
        if (storeUri is null)
            return NoAction(SiblingStatus.NotInstalled, summary, statusLine);

        return new ConnectedAppRowState(
            SiblingStatus.NotInstalled,
            summary,
            statusLine,
            ConnectedAppActionKind.GetFromStore,
            Strings.Get("ConnectedAppsPanel_GetIt"),
            PrimaryActionIsAccent: true,
            Strings.Format("ConnectedAppsPanel_GetFromStore", appName),
            StoreUri: storeUri);
    }

    private static ConnectedAppRowState NoAction(SiblingStatus status, string summary, string statusLine) => new(
        status,
        summary,
        statusLine,
        ConnectedAppActionKind.None,
        PrimaryActionLabel: null,
        PrimaryActionIsAccent: false,
        PrimaryActionTooltip: null,
        StoreUri: null);

    private static string StatusSummary(SiblingStatus status) => status switch
    {
        SiblingStatus.NotInstalled => Strings.Get("ConnectedAppsPanel_StatusNotInstalled"),
        SiblingStatus.Installed => Strings.Get("ConnectedAppsPanel_StatusInstalled"),
        SiblingStatus.Running => Strings.Get("ConnectedAppsPanel_StatusRunning"),
        SiblingStatus.ControlOff => Strings.Get("ConnectedAppsPanel_StatusControlOff"),
        _ => Strings.Get("ConnectedAppsPanel_StatusComingSoon"),
    };
}
