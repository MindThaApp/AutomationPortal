using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// A folder chip shows its whole name up to a sensible width and cuts it with an ellipsis only past that; the tooltip always carries the full name
/// followed by the drop hint. Before: the name was cut at 160 px and the tooltip was only the drop hint, so a long folder name could not be read in full.
/// </summary>
[Collection("Wpf application")]
public class FolderChipTests
{
    private const string Hint = "Drop a shortcut here to put it in this folder";

    private static TextBlock Label(RadioButton chip) => (TextBlock)((StackPanel)chip.Content).Children[1];

    private static RadioButton Chip(string name) =>
        LaunchpadPage.CreateFolderChip(new NavFolderChip(Guid.NewGuid(), name, "Folder24", false), null, Hint, () => { }, _ => { });

    private static double Natural(string text)
    {
        var t = new TextBlock { Text = text };
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return t.DesiredSize.Width;
    }

    [Fact]
    public void The_tooltip_is_the_full_name_then_the_drop_hint_and_the_name_is_the_automation_name()
    {
        SharedSta.Run(() =>
        {
            const string name = "Holiday photos from the lake house, summer 2024, to sort and print";
            var chip = Chip(name);
            var tip = Assert.IsType<string>(chip.ToolTip);
            Assert.StartsWith(name, tip);
            Assert.EndsWith(Hint, tip);
            Assert.Equal(name, System.Windows.Automation.AutomationProperties.GetName(chip));
            Assert.Equal(tip, System.Windows.Automation.AutomationProperties.GetHelpText(chip));
        });
    }

    [Fact]
    public void A_name_up_to_the_maximum_shows_in_full_and_a_longer_one_is_cut_at_the_maximum()
    {
        SharedSta.Run(() =>
        {
            // A name that is wider than the old 160 px cut but inside the new maximum: shown whole.
            var medium = "Photos";
            while (Natural(medium) < 190) medium += " Photos";
            Assert.InRange(Natural(medium), 190, LaunchpadPage.FolderChipMaxLabelWidth - 1);
            var chip = Chip(medium);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(Natural(medium) + Label(chip).Margin.Left, Label(chip).DesiredSize.Width, 1);   // the whole name, plus the label's own left margin

            // A very long name: the label stops at the maximum (an ellipsis), so the row stays tidy.
            var huge = string.Join(" ", Enumerable.Repeat("Quarterly invoices", 12));
            var longChip = Chip(huge);
            longChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var shown = Label(longChip).DesiredSize.Width - Label(longChip).Margin.Left;
            Assert.InRange(shown, LaunchpadPage.FolderChipMaxLabelWidth - 30, LaunchpadPage.FolderChipMaxLabelWidth);   // cut at the maximum (the ellipsis stops at a whole letter)
            Assert.Equal(TextTrimming.CharacterEllipsis, Label(longChip).TextTrimming);

            // A one-letter name still gives a chip you can hit.
            var tiny = Chip("A");
            tiny.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(tiny.DesiredSize.Width >= 44);
        });
    }

    [Fact]
    public void The_tooltip_without_a_hint_is_just_the_name()
    {
        Assert.Equal("Receipts", LaunchpadPage.FolderChipTip("Receipts", ""));
    }
}
