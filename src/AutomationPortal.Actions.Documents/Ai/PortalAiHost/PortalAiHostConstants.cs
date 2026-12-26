namespace AutomationPortal.Actions.Documents;

/// <summary>
/// Everything about Portal AI Host that may still change (its name, package, link scheme or port) lives here and nowhere else.
/// </summary>
public static class PortalAiHostConstants
{
    public const string DisplayName = "Portal AI Host";

    /// <summary>The host's link scheme. <see cref="StartUri"/> starts it without a window; <see cref="OpenUri"/> shows its window.</summary>
    public const string Scheme = "portal-ai-host";
    public const string StartUri = Scheme + ":start";
    public const string OpenUri = Scheme + ":open";

    public const int DefaultPort = 41870;

    /// <summary>What <c>GET /host/ping</c> answers in <c>service</c>.</summary>
    public const string ServiceName = "portal-ai-host";

    /// <summary>Development override for the host's address.</summary>
    public const string UrlEnvironmentVariable = "PORTAL_AI_HOST_URL";

    /// <summary>
    /// The host's package family names, Store build first.
    /// </summary>
    public static readonly IReadOnlyList<string> PackageFamilyNames = new[] { "34458MindtheApp.PortalAIHost_24e29cj9741rt" };

    /// <summary>What the host shows the user when asking whether to allow this app.</summary>
    public const string AppId = "com.mindthaapp.automationportal";
    public const string AppName = "Automation Portal";
    public static string AccessReason => Strings.Get("PortalAiHostConstants_Message_DescribeItAndThe");

    /// <summary>
    /// Where "Get Portal AI Host" goes: its Microsoft Store page.
    /// </summary>
    public const string StoreUri = "ms-windows-store://pdp/?ProductId=9MW5MTZ8LWP8";
}
