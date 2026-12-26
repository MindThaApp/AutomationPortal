namespace AutomationPortal.App.Logic;

/// <summary>Whether the Appearance Revert has anything to put back.</summary>
public enum AppearanceRevertKind { NothingToRevert, CanRevert }

/// <summary>What the Revert card shows: one honest status line, and the one big button, enabled only when it will do something.</summary>
public sealed record AppearanceRevertState(AppearanceRevertKind Kind, string StatusText, bool RevertEnabled, string RevertTooltip);

/// <summary>
/// State model for the Appearance Revert card. Changes apply live; with no change since the snapshot was taken (or no snapshot yet) the button is disabled with its
/// reason as the tooltip; after a change it is enabled and the status line says what it restores.
/// </summary>
public static class AppearanceRevertStateModel
{
    public static AppearanceRevertState Evaluate(bool canRevert) => canRevert
        ? new AppearanceRevertState(AppearanceRevertKind.CanRevert, Strings.Get("SettingsPage_Revert_Status_CanRevert"), true, Strings.Get("SettingsPage_Revert_Tip"))
        : new AppearanceRevertState(AppearanceRevertKind.NothingToRevert, Strings.Get("SettingsPage_Revert_Status_Nothing"), false, Strings.Get("SettingsPage_Revert_Reason_Nothing"));
}
