using AutomationPortal.App.Logic;
using AutomationPortal.App.Startup;
using Sentry;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class FeedbackTests
{
    private static CrashReportRedactor Redactor() =>
        new("Bob", "BOBS-PC", @"C:\Program Files\WindowsApps\AutomationPortal", [@"C:\Windows", @"C:\Program Files"]);

    [Theory]
    [InlineData(FeedbackType.Idea, "idea", "[Idea]")]
    [InlineData(FeedbackType.Problem, "problem", "[Problem]")]
    [InlineData(FeedbackType.Praise, "praise", "[Praise]")]
    public void Payload_formats_each_feedback_type_and_preview(FeedbackType type, string expectedTag, string expectedPrefix)
    {
        var draft = new FeedbackDraft(type, "Great workflow!", AppVersion: "1.0.10", OsVersion: "Windows 11");
        var built = FeedbackPayloadBuilder.Build(draft, Redactor());

        Assert.True(built.IsValid);
        Assert.Equal(expectedTag, built.TypeTag);
        Assert.StartsWith(expectedPrefix, built.FormattedMessage);
        Assert.Contains("Great workflow!", built.FormattedMessage);
        Assert.Contains("Automation Portal 1.0.10", built.PreviewText);
        Assert.Contains("Window screenshot: No", built.PreviewText);
        Assert.Contains("Example included: No", built.PreviewText);
    }

    [Fact]
    public void Example_context_is_never_included_unless_explicitly_checked()
    {
        var draft = new FeedbackDraft(
            FeedbackType.Problem,
            "Shortcut did not trigger.",
            IncludeExample: false,
            ExampleContext: @"Step 1: Read C:\Users\Bob\Documents\secret.docx with key sk-proj-AbCdEf1234567890XyZ");

        var built = FeedbackPayloadBuilder.Build(draft, Redactor());

        Assert.False(built.IncludesExample);
        Assert.DoesNotContain("[Example]", built.FormattedMessage);
        Assert.DoesNotContain("Step 1", built.FormattedMessage);
        Assert.DoesNotContain("secret", built.FormattedMessage);
        Assert.DoesNotContain("AbCdEf", built.FormattedMessage);
    }

    [Fact]
    public void Opt_in_example_and_message_are_redacted_before_preview_and_send()
    {
        var draft = new FeedbackDraft(
            FeedbackType.Problem,
            @"Failed on C:\Users\Bob\Tax2026.pdf for bob@example.com with sk-proj-AbCdEf1234567890XyZ",
            IncludeExample: true,
            ExampleContext: @"Step: Open \\fileserver\HR\Salaries.xlsx on BOBS-PC");

        var built = FeedbackPayloadBuilder.Build(draft, Redactor());

        Assert.True(built.IncludesExample);
        Assert.Contains("[Example]", built.FormattedMessage);
        Assert.Contains("Example included: Yes (redacted)", built.PreviewText);
        foreach (var leak in new[] { "Bob", "BOBS-PC", "Tax2026", "bob@example.com", "AbCdEf1234567890XyZ", "fileserver", "Salaries" })
        {
            Assert.DoesNotContain(leak, built.FormattedMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(leak, built.PreviewText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Screenshot_is_included_only_when_checked_and_within_size_cap()
    {
        var samplePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        var uncheckedDraft = new FeedbackDraft(FeedbackType.Idea, "Add dark icon", IncludeScreenshot: false, ScreenshotPng: samplePng);
        var builtUnchecked = FeedbackPayloadBuilder.Build(uncheckedDraft, Redactor());
        Assert.Null(builtUnchecked.ScreenshotPng);
        Assert.Contains("Window screenshot: No", builtUnchecked.PreviewText);

        var checkedDraft = new FeedbackDraft(FeedbackType.Idea, "Add dark icon", IncludeScreenshot: true, ScreenshotPng: samplePng);
        var builtChecked = FeedbackPayloadBuilder.Build(checkedDraft, Redactor());
        Assert.NotNull(builtChecked.ScreenshotPng);
        Assert.Equal(samplePng.Length, builtChecked.ScreenshotPng!.Length);
        Assert.Contains("Window screenshot: Yes", builtChecked.PreviewText);

        var oversized = new byte[FeedbackPayloadBuilder.MaxScreenshotBytes + 1];
        var builtOversized = FeedbackPayloadBuilder.Build(new FeedbackDraft(FeedbackType.Idea, "Too big", IncludeScreenshot: true, ScreenshotPng: oversized), Redactor());
        Assert.Null(builtOversized.ScreenshotPng);
    }

    [Fact]
    public void Contact_email_is_validated_and_empty_message_is_invalid()
    {
        var invalidEmail = FeedbackPayloadBuilder.Build(new FeedbackDraft(FeedbackType.Praise, "Nice!", ContactEmail: "not an email"), Redactor());
        Assert.Null(invalidEmail.ContactEmail);

        var validEmail = FeedbackPayloadBuilder.Build(new FeedbackDraft(FeedbackType.Praise, "Nice!", ContactEmail: "user@example.org"), Redactor());
        Assert.Equal("user@example.org", validEmail.ContactEmail);

        var empty = FeedbackPayloadBuilder.Build(new FeedbackDraft(FeedbackType.Idea, "   "), Redactor());
        Assert.False(empty.IsValid);
    }

    [Fact]
    public void SendFeedback_respects_opt_out_and_sandbox_without_network()
    {
        var payload = FeedbackPayloadBuilder.Build(new FeedbackDraft(FeedbackType.Idea, "Hello"), Redactor());

        var optedOut = CrashReporting.Create(null, sandbox: true);
        optedOut.SetWanted(false);
        Assert.Equal(FeedbackSendStatus.OptedOut, optedOut.SendFeedback(payload));
        Assert.False(optedOut.CanSendFeedback);
        Assert.False(optedOut.IsRunning);

        var sandboxed = CrashReporting.Create(null, sandbox: true);
        sandboxed.SetWanted(true);
        Assert.Equal(FeedbackSendStatus.Unavailable, sandboxed.SendFeedback(payload));
        Assert.False(sandboxed.CanSendFeedback);
        Assert.False(sandboxed.IsRunning);
    }

    [Fact]
    public void RedactFeedback_strips_pii_and_extra_while_keeping_safe_feedback_tags()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var evt = new SentryEvent
        {
            ServerName = Environment.MachineName,
            Message = new SentryMessage { Message = @"Problem at C:\Users\" + Environment.UserName + @"\secret.txt" },
            User = { Username = Environment.UserName, IpAddress = "203.0.113.5", Id = "u-1", Email = "user@example.org" },
        };
        evt.SetTag("feedback_type", "problem");
        evt.SetTag("app_version", "1.0.10");
        evt.SetTag("shortcut_name", "Secret shortcut");
        evt.SetExtra("clipboard", "hunter2");

        reporter.RedactFeedback(evt);

        Assert.Null(evt.ServerName);
        Assert.Null(evt.User.Username);
        Assert.Null(evt.User.IpAddress);
        Assert.Null(evt.User.Id);
        Assert.Equal("problem", evt.Tags["feedback_type"]);
        Assert.Equal("1.0.10", evt.Tags["app_version"]);
        Assert.Equal("<removed>", evt.Tags["shortcut_name"]);
        Assert.Equal("<removed>", evt.Extra["clipboard"]);
        Assert.DoesNotContain("secret", evt.Message!.Message, StringComparison.OrdinalIgnoreCase);
    }
}
