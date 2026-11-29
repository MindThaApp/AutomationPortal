namespace AutomationPortal.Core;

/// <summary>
/// The Windows Copilot hardware key (and Windows key + C) can be set to start a packaged app. Windows starts it like any other
/// launch, with no arguments, so the app reads where the key points (a per-user registry value) to tell the two apart.
/// </summary>
public static class CopilotKey
{
    /// <summary>The app extension name the package manifest declares so the app shows up in Windows' Copilot key picker.</summary>
    public const string ProviderExtensionName = "com.microsoft.windows.copilotkeyprovider";

    /// <summary>Registry key (under HKEY_CURRENT_USER) that records the user's choice for the key.</summary>
    public const string RegistryPath = @"Software\Microsoft\Windows\Shell\BrandedKey";

    /// <summary>Whether this plain launch should open Quick Run: the user's choice for the key is an app, that app is this one,
    /// the launch carries no request of its own and wasn't the quiet start at sign-in.</summary>
    public static bool ShouldOpenQuickRun(LaunchCommand launch, bool enabled, bool startedAtSignIn, string? choiceType, string? chosenAumid, string? ownAumid) =>
        enabled && !startedAtSignIn && launch.IsEmpty && !launch.Background && launch.Error is null
        && string.Equals(choiceType, "App", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(ownAumid)
        && string.Equals(chosenAumid, ownAumid, StringComparison.OrdinalIgnoreCase);
}
