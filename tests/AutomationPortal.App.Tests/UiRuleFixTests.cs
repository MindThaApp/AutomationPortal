using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Errors and status lines can be selected and copied, explanations sit in tooltips, and a button with nothing to do is off.</summary>
public class UiRuleFixTests
{
    private static string Source(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App")))
                return File.ReadAllText(Path.Combine([dir.FullName, "src", .. parts])).Replace("\r\n", "\n");
        throw new InvalidOperationException("Repository root not found.");
    }

    [Theory]
    [InlineData("Pages/SettingsPage.xaml", "SettingsStatusText")]
    [InlineData("Pages/SettingsPage.xaml", "HomeProblem")]
    [InlineData("Pages/SettingsPage.xaml", "QuickRunKeyProblem")]
    [InlineData("Pages/SettingsPage.xaml", "SelectionKeyProblem")]
    [InlineData("Pages/SettingsPage.xaml", "PanelKeyProblem")]
    [InlineData("Pages/SettingsPage.xaml", "LibraryPathText")]
    [InlineData("Pages/SnippetsPage.xaml", "AbbrError")]
    [InlineData("Pages/LibraryPage.xaml", "ResultTitle")]
    [InlineData("Pages/LibraryPage.xaml", "ResultMessage")]
    [InlineData("Shell/QuickPanelWindow.xaml", "StatusLineText")]
    [InlineData("Shell/QuickRunWindow.xaml", "StatusLineText")]
    public void Errors_and_status_lines_can_be_selected(string file, string name)
    {
        var tag = Regex.Match(Source(["AutomationPortal.App", .. file.Split('/')]), $@"<(\w+) x:Name=""{name}""[^>]*>");
        Assert.Equal("TextBox", tag.Groups[1].Value);
        Assert.Contains("IsReadOnly=\"True\"", tag.Value);
        Assert.Contains("BorderThickness=\"0\"", tag.Value);
    }

    [Fact]
    public void Errors_made_in_code_can_be_selected()
    {
        Assert.Contains("Ui.SelectableText(r.ErrorMessage", Source("AutomationPortal.Editor", "UI", "ResultsDrawer.cs"));
        Assert.Contains("var t = Ui.SelectableText(text, Ui.Primary, 13);", Source("AutomationPortal.Editor", "UI", "ActionRowView.cs"));
        Assert.Contains("_problem = Ui.SelectableText(", Source("AutomationPortal.Editor", "UI", "ExplainFixPanel.cs"));
        var prompts = Source("AutomationPortal.App", "Dialogs", "Prompts.cs");
        Assert.Contains("var error = Ui.SelectableText(", prompts);
        Assert.Contains("var text = Ui.SelectableText(message);", prompts);
    }

    [Fact]
    public void Explanations_sit_in_the_tooltip_not_in_the_button()
    {
        var wizard = Source("AutomationPortal.App", "Dialogs", "AutomationWizardWindow.cs");
        var card = wizard[wizard.IndexOf("FrameworkElement TriggerCard(", StringComparison.Ordinal)..];
        card = card[..card.IndexOf("return button;", StringComparison.Ordinal)];
        Assert.DoesNotContain("Ui.Text(hint", card);
        Assert.Contains("button.ToolTip = hint", card);
        Assert.Contains("AutomationProperties.SetHelpText(button, hint)", card);
        var panel = Source("AutomationPortal.Editor", "UI", "ActionPanelView.xaml");
        Assert.DoesNotContain("{Binding OneLine}", panel);
        Assert.Contains("{Binding Descriptor, Converter={x:Static local:HelpConverter.Instance}}", panel);
    }

    [Fact]
    public void Create_draft_waits_for_a_description()
    {
        var menu = Source("AutomationPortal.App", "Dialogs", "NewShortcutMenu.cs");
        Assert.Contains("IsEnabled = false", menu);
        Assert.Contains("box.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);", menu);
    }

    [Fact]
    public void Selectable_list_lines_skip_tab_order_while_lists_and_errors_stay_tab_stops()
    {
        Assert.Contains("bool isTabStop = true", Source("AutomationPortal.App", "Infrastructure", "Ui.cs"));
        Assert.Contains("IsTabStop = isTabStop", Source("AutomationPortal.App", "Infrastructure", "Ui.cs"));
        Assert.Contains("bool isTabStop = true", Source("AutomationPortal.Editor", "UI", "Ui.cs"));
        Assert.Contains("IsTabStop = isTabStop", Source("AutomationPortal.Editor", "UI", "Ui.cs"));

        var filePlan = Source("AutomationPortal.App", "Dialogs", "FilePlanView.cs");
        Assert.Contains("var line = Ui.SelectableText(c.Describe(), size: 13, brush: !c.ChangesFiles ? \"DsTextSecondaryBrush\" : \"DsTextPrimaryBrush\", isTabStop: false);", filePlan);
        Assert.Contains("Ui.SelectableText(\"Nothing would change right now.\", size: 13, brush: \"DsTextSecondaryBrush\", isTabStop: false)", filePlan);
        Assert.Contains("Focusable = true, IsTabStop = true", filePlan);
        Assert.Contains("Ui.SelectableText(\"Couldn't make the preview: \" + ex.Message, size: 13)", filePlan);

        var runHistory = Source("AutomationPortal.App", "Pages", "RunHistoryPage.xaml.cs");
        Assert.Contains("var meta = Ui.SelectableText(", runHistory);
        Assert.Contains("isTabStop: false", runHistory);
        Assert.Contains("Ui.SelectableText(r.ErrorMessage!, size: 14)", runHistory);
        Assert.Contains("Ui.SelectableText(s.Error!, size: 13, brush: \"DsCriticalBrush\")", runHistory);
        Assert.Contains("IsTabStop=\"True\"", Source("AutomationPortal.App", "Pages", "RunHistoryPage.xaml"));

        var activity = Source("AutomationPortal.App", "Dialogs", "AutomationActivityDialog.cs");
        Assert.Contains("Focusable = true, IsTabStop = true", activity);
        Assert.DoesNotContain("Ui.SelectableText(e.Text)", activity);
        Assert.Contains("Ui.SelectableText(e.Text, isTabStop: false)", activity);

        var drawer = Source("AutomationPortal.Editor", "UI", "ResultsDrawer.cs");
        Assert.Contains("Focusable = true, IsTabStop = true", drawer);
        Assert.Contains("Ui.SelectableText(\"• \" + c.Describe(), Ui.Primary, 12.5, isTabStop: false)", drawer);
        Assert.Contains("Ui.SelectableText(r.ErrorMessage ??", drawer);
    }
}
