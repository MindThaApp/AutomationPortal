using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AutomationPortal.App.Dialogs;
using AutomationPortal.Core;
using AutomationPortal.Editor.UI;
using Xunit;

namespace AutomationPortal.App.Tests;

public class DialogAccessKeyTests
{
    [Fact]
    public void ResultView_file_buttons_get_distinct_access_keys_and_clean_names()
    {
        SharedSta.Run(() =>
        {
            var value = ContentValue.Of(new FileItem(@"C:\Temp\example.txt"));
            var root = ResultView.Build(value);
            var buttons = FindLogicalButtons(root);

            Assert.Equal(2, buttons.Count);
            Assert.Equal("_Open", buttons[0].Content);
            Assert.Equal("Open", AutomationProperties.GetName(buttons[0]));

            var secondContent = Assert.IsType<string>(buttons[1].Content);
            Assert.Contains("_", secondContent);
            Assert.Equal(secondContent.Replace("_", ""), AutomationProperties.GetName(buttons[1]));
            Assert.NotEqual(AccessKeyOf(buttons[0]), AccessKeyOf(buttons[1]));
        });
    }

    [Fact]
    public void AccessKeys_assigns_distinct_keys_to_dialog_button_sets()
    {
        SharedSta.Run(() =>
        {
            var buttons = new ButtonBase[]
            {
                new Wpf.Ui.Controls.Button { Content = "Start blank" },
                new Wpf.Ui.Controls.Button { Content = "Create draft" },
                new Wpf.Ui.Controls.Button { Content = "Record a new shortcut" },
                new Wpf.Ui.Controls.Button { Content = "Import" },
            };

            AccessKeys.Apply(buttons);

            var keys = buttons.Select(AccessKeyOf).ToList();
            Assert.All(keys, k => Assert.NotNull(k));
            Assert.Equal(keys.Count, keys.Distinct().Count());
            foreach (var b in buttons)
            {
                var content = Assert.IsType<string>(b.Content);
                Assert.Equal(content.Replace("_", ""), AutomationProperties.GetName(b));
            }
        });
    }

    private static List<ButtonBase> FindLogicalButtons(DependencyObject root)
    {
        var result = new List<ButtonBase>();
        void Walk(object? node)
        {
            if (node is ButtonBase b) result.Add(b);
            if (node is DependencyObject d)
                foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(root);
        return result;
    }

    private static char? AccessKeyOf(ButtonBase button)
    {
        if (button.Content is not string s) return null;
        var idx = s.IndexOf('_');
        return idx >= 0 && idx + 1 < s.Length ? char.ToUpperInvariant(s[idx + 1]) : null;
    }
}
