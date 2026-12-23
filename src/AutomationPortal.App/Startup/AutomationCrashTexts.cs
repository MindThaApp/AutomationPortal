using CrashPrivacy;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Automation Portal's own names and texts for the crash-text filter. A text goes on this list only when it is fixed in this
/// repository's source, can reach a crash report and holds nothing a user typed or named, no localized string and no text of another
/// program. When in doubt it stays off: type, HRESULT and stack still go.
/// </summary>
internal static class AutomationCrashTexts
{
    // The only Store call that leaves a marker (StoreLicensing.PurchaseAsync).
    private static readonly string[] StoreOperations = ["purchase"];

    private static readonly string[] Texts =
    [
        // Store breadcrumbs: StoreCatalogGuard.PurchaseAsync
        "Store purchase starting",
        "Store purchase starting (current app SKU)",
        "Store purchase skipped: catalog unavailable",
        "Store purchase skipped: SKU unavailable in catalog",
        "Store purchase skipped: catalog unavailable exception",
        "Store purchase skipped: catalog check failed",

        // PasswordGenerator.WordList (PasswordAndQrActions.cs)
        "The word list is missing from the app.",
        // Com.Create (Com.cs)
        "COM class not registered.",
        // UiaDesktop, Need
        "The control no longer offers that action.",
        // ScreenServices, CaptureRect
        "No screen device.",
        "BitBlt failed.",
        // ShareSheet.HelperWindow.Create (ShareActions.cs)
        "Couldn't create the share helper window.",
        // ShortcutIcons.RenderPng
        "The icon font is missing.",
        // LightDismissWindow.Flyout
        "Call InitializeFlyout after InitializeComponent.",
        // PickerHost.Current (Picker.cs)
        "No picker has been set up.",
        // PowerPlans.SetActive
        "Windows wouldn't switch the power plan.",
        // ShortcutAction.cs, RunAsync of a control-flow action
        "Control-flow actions are run by the shortcut engine.",
        // DataRootMigration.Resolve
        "the copy does not match the original",
        // DpapiSecretStore.UseLastGoodKeys (Stores.cs)
        "The copy didn't match.",
        // JsonlRunHistory.Trim (Stores.cs)
        "The trimmed run history didn't verify, so the existing history was left as it was.",
        // RunController.RunAsync
        "A run is already in progress.",
        // TriggerEnvironment.Current (TriggerCommon.cs)
        "Automation Portal's trigger system isn't running yet.",
        // SystemEventHub.Start
        "Automation Portal couldn't start listening for system events.",
        // SystemEventHub.Invoke
        "Automation Portal's keyboard and system listener isn't running.",
        "Automation Portal's keyboard listener didn't respond.",
        // Portal.Tools: FileTransfer.cs, Create of an inbox file
        "No free name in the inbox.",
        // PipeToolClient.ReadAsync
        "The app closed the connection.",
        "The app stopped answering.",
        // PipeToolServer.BuildSecurity
        "The current user is unknown.",
        // PortalAiHostGuard.cs, ReadLineAsync
        "A line of the reply is too long.",
    ];

    public static CrashTextProfile Profile { get; } = new(
        roots: ["AutomationPortal"],
        // Portal.Tools is this repository's own library; "Portal" counts only in a name of three parts or more.
        deepRoots: ["Portal"],
        modules:
        [
            "AutomationPortal", "ap", "AutomationPortal.Actions.Content", "AutomationPortal.Actions.Documents",
            "AutomationPortal.Actions.Windows", "AutomationPortal.Ai.Windows", "AutomationPortal.Core", "AutomationPortal.Editor",
            "AutomationPortal.Host.Wpf", "AutomationPortal.PortalTools", "AutomationPortal.Triggers", "Portal.Tools",
        ],
        texts: Texts,
        patterns:
        [
            // CrashReporting.CaptureIncompleteStoreCall: the breadcrumb and the exception
            new CrashTextPattern("Incomplete Store {word} detected on launch", StoreOperations),
            new CrashTextPattern("Previous Microsoft Store {word} call did not complete before exit.", StoreOperations),
        ]);
}
