namespace AutomationPortal.App.Logic;

/// <summary>Builds the mailto: URI opened by the Settings -> About "Send feedback" button.</summary>
public static class FeedbackLink
{
    public const string SupportEmail = "mindthaapp@gmail.com";

    public static string BuildMailtoUri(Version? version)
    {
        var ver = version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        var subject = Uri.EscapeDataString($"Automation Portal {ver} Feedback");
        return $"mailto:{SupportEmail}?subject={subject}";
    }
}
