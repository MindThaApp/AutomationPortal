using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The status banners of the Snippets and Automations pages can be selected and copied, and keep their accessible name.</summary>
public class BannerSelectableTests
{
    private static string? Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        return null;
    }

    [Theory]
    [InlineData("SnippetsPage.xaml")]
    [InlineData("AutomationsPage.xaml")]
    public void Status_banner_text_is_a_read_only_selectable_box(string page)
    {
        var root = Root();
        Assert.NotNull(root);
        var doc = XDocument.Load(Path.Combine(root!, "src", "AutomationPortal.App", "Pages", page));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var banner = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "StatusBannerText");
        Assert.Equal("TextBox", banner.Name.LocalName);
        Assert.Equal("True", (string?)banner.Attribute("IsReadOnly"));
        Assert.Contains("Path=Text", (string?)banner.Attribute("AutomationProperties.Name") ?? "");
        Assert.Equal("Polite", (string?)banner.Attribute("AutomationProperties.LiveSetting"));
    }

    [Fact]
    public void Crash_reports_reason_text_in_settings_is_a_read_only_selectable_box()
    {
        var root = Root();
        Assert.NotNull(root);
        var doc = XDocument.Load(Path.Combine(root!, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var reason = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "CrashReportsReasonText");
        Assert.Equal("TextBox", reason.Name.LocalName);
        Assert.Equal("True", (string?)reason.Attribute("IsReadOnly"));
        Assert.Equal("0", (string?)reason.Attribute("BorderThickness"));
        Assert.Equal("Transparent", (string?)reason.Attribute("Background"));
    }
}
