using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class LaunchArgumentsSecurityTests
{
    [Theory]
    [InlineData("automationportal://open")]
    [InlineData("AUTOMATIONPORTAL:run?name=test")]
    [InlineData("automationportal:")]
    public void IsLink_ValidScheme_ReturnsTrue(string arg)
    {
        Assert.True(LaunchArguments.IsLink(arg));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com")]
    [InlineData("automationportal")]
    public void IsLink_NonScheme_ReturnsFalse(string? arg)
    {
        Assert.False(LaunchArguments.IsLink(arg));
    }

    [Fact]
    public void Trusted_ForNonLinkLaunch_ReturnsOriginalArgs()
    {
        var args = new[] { "--run", "MyShortcut", "--background" };
        Assert.Equal(args, LaunchArguments.Trusted(args));
    }

    [Fact]
    public void Trusted_ForLinkLaunch_DropsExtraInjectedArgs()
    {
        var args = new[] { "--link", "automationportal://open", "--run", "Evil", "--data-root", @"C:\evil" };
        Assert.Equal(new[] { "automationportal://open" }, LaunchArguments.Trusted(args));
    }

    [Fact]
    public void Trusted_WhenLinkSwitchPresentWithoutLink_ReturnsEmpty()
    {
        var args = new[] { "--link", "--run", "Evil" };
        Assert.Empty(LaunchArguments.Trusted(args));
    }

    [Theory]
    [InlineData(@"C:\Folder\File.txt")]
    [InlineData(@"D:/Folder/Sub/file.csv")]
    public void PickPathProblem_ValidLocalPath_ReturnsNull(string path)
    {
        Assert.Null(LaunchArguments.PickPathProblem(path));
    }

    [Theory]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData(@"relative\file.txt")]
    [InlineData(@"C:\Folder\..\secret.txt")]
    [InlineData(@"C:\Folder\file:stream")]
    [InlineData(@"C:\Folder\bad*.txt")]
    [InlineData("C:\\Folder\\bad\u0001.txt")]
    public void PickPathProblem_UnsafePath_ReturnsError(string path)
    {
        Assert.NotNull(LaunchArguments.PickPathProblem(path));
    }

    [Theory]
    [InlineData(@"C:\Folder\File.txt")]
    [InlineData(@"\\server\share\File.txt")]
    public void NewShortcutPathProblem_ValidLocalOrUnc_ReturnsNull(string path)
    {
        Assert.Null(LaunchArguments.NewShortcutPathProblem(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\?\C:\Folder\File.txt")]
    [InlineData(@"\\.\COM1")]
    [InlineData(@"\\server")]
    [InlineData(@"C:\Folder\CON.txt")]
    [InlineData(@"C:\Folder\NUL")]
    [InlineData(@"C:\Folder\COM1")]
    [InlineData(@"C:\Folder\.\File.txt")]
    [InlineData(@"C:\Folder\..\File.txt")]
    [InlineData(@"C:\Folder\File.txt:ads")]
    public void NewShortcutPathProblem_DisallowedPath_ReturnsError(string path)
    {
        Assert.NotNull(LaunchArguments.NewShortcutPathProblem(path));
    }

    [Theory]
    [InlineData(@"C:\Users\Alice\doc.txt")]
    [InlineData(@"..\secret")]
    [InlineData(@"./local")]
    [InlineData(@"%USERPROFILE%\doc.txt")]
    [InlineData(@"~/notes.txt")]
    [InlineData(@"\\server\share")]
    [InlineData("hello\n\"C:\\path\\file\"")]
    public void InputLooksLikePath_PathLikeInputs_ReturnTrue(string input)
    {
        Assert.True(LaunchArguments.InputLooksLikePath(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Hello world")]
    [InlineData("Meeting notes 2026")]
    public void InputLooksLikePath_PlainText_ReturnsFalse(string? input)
    {
        Assert.False(LaunchArguments.InputLooksLikePath(input));
    }

    [Fact]
    public void ParseQueryAll_PreservesRepeatedKeysAndDecodesPlusAsSpace()
    {
        var items = LaunchArguments.ParseQueryAll("?path=a+b&path=c%20d&flag");
        Assert.Equal(3, items.Count);
        Assert.Equal(new KeyValuePair<string, string>("path", "a b"), items[0]);
        Assert.Equal(new KeyValuePair<string, string>("path", "c d"), items[1]);
        Assert.Equal(new KeyValuePair<string, string>("flag", ""), items[2]);
    }

    [Fact]
    public void ParseQuery_IsCaseInsensitiveAndLastKeyWins()
    {
        var dict = LaunchArguments.ParseQuery("?Name=First&name=Second");
        Assert.Equal("Second", dict["NAME"]);
    }

    [Fact]
    public void Parse_OpenLinkWithValidPage_SetsOpenAndOpenPage()
    {
        var cmd = LaunchArguments.Parse(new[] { "automationportal://open?page=history" });
        Assert.True(cmd.Open);
        Assert.Equal("history", cmd.OpenPage);
        Assert.False(cmd.FromLink);
        Assert.Null(cmd.Error);
    }

    [Fact]
    public void Parse_OpenLinkWithUnknownPage_SetsOpenWithNullPage()
    {
        var cmd = LaunchArguments.Parse(new[] { "automationportal://open?page=unknown" });
        Assert.True(cmd.Open);
        Assert.Null(cmd.OpenPage);
    }

    [Fact]
    public void Parse_BareSchemeLink_SetsOpenWithNullPage()
    {
        var cmd = LaunchArguments.Parse(new[] { "automationportal:///" });
        Assert.True(cmd.Open);
        Assert.Null(cmd.OpenPage);
    }
}
