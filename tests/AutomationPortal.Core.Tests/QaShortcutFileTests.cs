using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>The test shortcut in docs/qa must stay a valid shortcut file: the owner imports it for the package-rule check.</summary>
public class QaShortcutFileTests
{
    private static string Find(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(relative);
    }

    [Fact]
    public void PackageRuleShortcut_ParsesAndFlipsTheAppThemeThroughAProgram()
    {
        var s = ShortcutPackage.Parse(File.ReadAllText(Find(Path.Combine("docs", "qa", "package-rule-flip-theme.autoportal"))));
        Assert.Equal(2, s.Actions.Count);
        Assert.Equal("adv.runCommand", s.Actions[0].ActionId);
        Assert.Equal("ui.showResult", s.Actions[1].ActionId);
        Assert.Contains("AppsUseLightTheme", s.Actions[0].Parameters["command"].ToLiteralText());
    }
}
