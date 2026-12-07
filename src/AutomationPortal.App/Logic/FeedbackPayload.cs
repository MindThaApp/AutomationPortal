using System.Text;
using AutomationPortal.App.Startup;

namespace AutomationPortal.App.Logic;

public enum FeedbackType
{
    Idea,
    Problem,
    Praise,
}

public enum FeedbackSendStatus
{
    Sent,
    OptedOut,
    Unavailable,
    EmptyMessage,
    Failed,
}

/// <summary>Raw user input from the Send Feedback dialog before redaction and preview formatting.</summary>
public sealed record FeedbackDraft(
    FeedbackType Type,
    string Message,
    bool IncludeScreenshot = false,
    byte[]? ScreenshotPng = null,
    bool IncludeExample = false,
    string? ExampleContext = null,
    string? ContactEmail = null,
    string? AppVersion = null,
    string? OsVersion = null);

/// <summary>Exact, redacted payload ready for preview and Sentry user-feedback submission.</summary>
public sealed record BuiltFeedbackPayload(
    FeedbackType Type,
    string TypeTag,
    string FormattedMessage,
    string? ContactEmail,
    byte[]? ScreenshotPng,
    bool IncludesExample,
    string AppVersion,
    string OsVersion,
    string PreviewText)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(FormattedMessage);
}

/// <summary>
/// Builds and redacts user feedback payloads before previewing or sending.
/// Never includes shortcut steps, files, or example context unless <see cref="FeedbackDraft.IncludeExample"/> is true,
/// and always strips secrets, paths, tokens, usernames, and machine names via <see cref="CrashReportRedactor"/>.
/// </summary>
public static class FeedbackPayloadBuilder
{
    public const int MaxMessageLength = 4000;
    public const int MaxExampleLength = 2000;
    public const int MaxScreenshotBytes = 2 * 1024 * 1024; // 2 MB cap

    public static BuiltFeedbackPayload Build(FeedbackDraft draft, CrashReportRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(redactor);

        var typeTag = draft.Type switch
        {
            FeedbackType.Idea => "idea",
            FeedbackType.Problem => "problem",
            FeedbackType.Praise => "praise",
            _ => "idea",
        };
        var typeHeader = draft.Type switch
        {
            FeedbackType.Idea => "Idea",
            FeedbackType.Problem => "Problem",
            FeedbackType.Praise => "Praise",
            _ => "Idea",
        };

        var cleanBody = SanitizeAndTrim(draft.Message, MaxMessageLength, redactor);
        var includeExample = draft.IncludeExample && !string.IsNullOrWhiteSpace(draft.ExampleContext);
        var cleanExample = includeExample ? SanitizeAndTrim(draft.ExampleContext, MaxExampleLength, redactor) : "";
        if (string.IsNullOrWhiteSpace(cleanExample)) includeExample = false;

        byte[]? screenshot = null;
        if (draft.IncludeScreenshot && draft.ScreenshotPng is { Length: > 0 and <= MaxScreenshotBytes } png)
            screenshot = png;

        var email = NormalizeEmail(draft.ContactEmail);
        var appVersion = string.IsNullOrWhiteSpace(draft.AppVersion) ? "1.0.0" : draft.AppVersion.Trim();
        var osVersion = string.IsNullOrWhiteSpace(draft.OsVersion) ? Environment.OSVersion.VersionString : draft.OsVersion.Trim();

        var messageBuilder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(cleanBody))
        {
            messageBuilder.Append('[').Append(typeHeader).Append("] ").Append(cleanBody);
            if (includeExample)
            {
                messageBuilder.AppendLine();
                messageBuilder.AppendLine();
                messageBuilder.AppendLine("[Example]");
                messageBuilder.Append(cleanExample);
            }
        }

        var formattedMessage = messageBuilder.ToString();

        var preview = new StringBuilder();
        preview.Append("Type: ").AppendLine(typeHeader);
        preview.Append("App: Automation Portal ").AppendLine(appVersion);
        preview.Append("OS: ").AppendLine(osVersion);
        preview.Append("Contact: ").AppendLine(email ?? "(none)");
        preview.Append("Window screenshot: ").AppendLine(screenshot is null ? "No" : $"Yes ({Math.Max(1, screenshot.Length / 1024)} KB PNG)");
        preview.Append("Example included: ").AppendLine(includeExample ? "Yes (redacted)" : "No");
        preview.AppendLine();
        preview.Append(string.IsNullOrWhiteSpace(formattedMessage) ? "(empty message)" : formattedMessage);

        return new BuiltFeedbackPayload(
            draft.Type,
            typeTag,
            formattedMessage,
            email,
            screenshot,
            includeExample,
            appVersion,
            osVersion,
            preview.ToString());
    }

    private static string SanitizeAndTrim(string? text, int maxLength, CrashReportRedactor redactor)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var trimmed = text.Trim();
        if (trimmed.Length > maxLength) trimmed = trimmed[..maxLength];
        return redactor.Redact(trimmed) ?? "";
    }

    private static string? NormalizeEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Length > 254) return null;
        var at = trimmed.IndexOf('@');
        if (at <= 0 || at >= trimmed.Length - 3) return null;
        if (trimmed.IndexOf('.', at) < 0 || trimmed.Any(char.IsWhiteSpace)) return null;
        return trimmed;
    }
}
