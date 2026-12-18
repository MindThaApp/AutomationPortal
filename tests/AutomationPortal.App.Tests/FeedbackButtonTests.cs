using System;
using System.IO;
using System.Xml.Linq;
using AutomationPortal.App;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class FeedbackButtonTests
{
    [Fact]
    public void BuildMailtoUri_includes_support_email_and_version()
    {
        var uri = FeedbackLink.BuildMailtoUri(new Version(1, 2, 3, 4));
        Assert.Equal("mailto:mindthaapp@gmail.com?subject=Automation%20Portal%201.2.3%20Feedback", uri);
        Assert.True(Uri.TryCreate(uri, UriKind.Absolute, out var parsed));
        Assert.Equal("mailto", parsed.Scheme);
    }

    [Fact]
    public void BuildMailtoUri_uses_fallback_version_when_null()
    {
        var uri = FeedbackLink.BuildMailtoUri(null);
        Assert.Equal("mailto:mindthaapp@gmail.com?subject=Automation%20Portal%201.0.0%20Feedback", uri);
    }

    [Fact]
    public void SendFeedback_string_resources_are_non_empty()
    {
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("SettingsPage_SendFeedback")));
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("SettingsPage_SendFeedback_Name")));
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("SettingsPage_SendFeedback_Tip")));
    }

    [Fact]
    public void SettingsPage_has_accessible_SendFeedbackButton()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var xamlPath = Path.Combine(dir!.FullName, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml");
        var doc = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace ui = "http://schemas.lepo.co/wpfui/2022/xaml";

        var button = Assert.Single(doc.Descendants(ui + "Button"), e => (string?)e.Attribute(x + "Name") == "SendFeedbackButton");
        Assert.Equal("OnSendFeedback", (string?)button.Attribute("Click"));
        Assert.Equal("{local:Str SettingsPage_SendFeedback}", (string?)button.Attribute("Content"));
        Assert.Equal("{local:Str SettingsPage_SendFeedback_Name}", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.Equal("{local:Str SettingsPage_SendFeedback_Tip}", (string?)button.Attribute("ToolTip"));
        Assert.Equal("{local:Str SettingsPage_SendFeedback_Tip}", (string?)button.Attribute("AutomationProperties.HelpText"));
    }
}
