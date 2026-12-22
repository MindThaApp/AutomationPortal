using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Editor;
using Xunit;

namespace AutomationPortal.App.Tests;

public class DiscoverabilityAndDelightTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static XDocument LoadXaml(string project, string relativePath) =>
        XDocument.Load(Path.Combine(Root(), "src", project, relativePath), LoadOptions.SetLineInfo);

    private static XElement ByName(XDocument doc, string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return doc.Descendants().First(e => (string?)e.Attribute(x + "Name") == name);
    }

    private static string? Attr(XElement el, string localName) =>
        el.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    [Fact]
    public void Every_settings_section_is_localized_and_has_searchable_entries()
    {
        var entries = SettingsLayout.SearchEntries();
        Assert.NotEmpty(entries);
        foreach (var sec in Enum.GetValues<SettingsSection>())
        {
            var info = SettingsLayout.Info(sec);
            Assert.False(string.IsNullOrWhiteSpace(info.Title));
            Assert.Contains(entries, e => e.Section == sec);
        }

        // Convert to PaletteEntry and verify keyword search hits concrete options across sections.
        var palette = entries
            .Select(e => new PaletteEntry(PaletteKind.Command, e.Title, e.Section.ToString(), "settings:" + e.Section, null, e.Keywords))
            .ToList();

        Assert.Equal(SettingsSection.Appearance.ToString(), PaletteSearch.Rank(palette, "mica").First().Detail);
        Assert.Equal(SettingsSection.Appearance.ToString(), PaletteSearch.Rank(palette, "reduce motion").First().Detail);
        Assert.Equal(SettingsSection.LibraryAndBackup.ToString(), PaletteSearch.Rank(palette, "onedrive").First().Detail);
        Assert.Equal(SettingsSection.Notifications.ToString(), PaletteSearch.Rank(palette, "ntfy").First().Detail);
        Assert.Equal(SettingsSection.Privacy.ToString(), PaletteSearch.Rank(palette, "sentry").First().Detail);
        Assert.Equal(SettingsSection.Advanced.ToString(), PaletteSearch.Rank(palette, "cli").First().Detail);
    }

    [Theory]
    [InlineData("AutomationPortal.App", "MainWindow.xaml", "SearchBox", "Ctrl+F")]
    [InlineData("AutomationPortal.App", "MainWindow.xaml", "ActionsButton", "Ctrl+K")]
    [InlineData("AutomationPortal.App", @"Pages\LibraryPage.xaml", "NewButton", "Ctrl+N")]
    [InlineData("AutomationPortal.App", @"Pages\SettingsPage.xaml", "SettingsSearchBox", "Ctrl+F")]
    [InlineData("AutomationPortal.App", @"Controls\ShortcutTile.xaml", "RunButton", "Enter")]
    [InlineData("AutomationPortal.App", @"Controls\ShortcutTile.xaml", "EditButton", "Ctrl+E")]
    [InlineData("AutomationPortal.App", @"Controls\ShortcutTile.xaml", "MoreButton", "Shift+F10")]
    [InlineData("AutomationPortal.Editor", "ShortcutEditorWindow.xaml", "RunButton", "F5")]
    [InlineData("AutomationPortal.Editor", "ShortcutEditorWindow.xaml", "DetailsButton", "Alt+D")]
    [InlineData("AutomationPortal.Editor", "ShortcutEditorWindow.xaml", "MoreButton", "F10")]
    [InlineData("AutomationPortal.Editor", "ShortcutEditorWindow.xaml", "AddActionButton", "Alt+A")]
    [InlineData("AutomationPortal.Editor", "ShortcutEditorWindow.xaml", "RecordButton", "Alt+C")]
    [InlineData("AutomationPortal.Editor", @"UI\ActionPanelView.xaml", "SearchBox", "Ctrl+F")]
    public void Primary_controls_expose_accelerator_keys_and_tooltips(string project, string file, string controlName, string expectedAccel)
    {
        var doc = LoadXaml(project, file);
        var el = ByName(doc, controlName);
        Assert.Equal(expectedAccel, Attr(el, "AutomationProperties.AcceleratorKey"));
        Assert.False(string.IsNullOrWhiteSpace(Attr(el, "ToolTip")));
    }

    [Fact]
    public void Quick_panel_and_quick_run_action_buttons_have_tooltips()
    {
        var qp = LoadXaml("AutomationPortal.App", @"Shell\QuickPanelWindow.xaml");
        var wrap = qp.Descendants().Last(e => e.Name.LocalName == "WrapPanel");
        var buttons = wrap.Elements().Where(e => e.Name.LocalName == "Button").ToList();
        Assert.Equal(4, buttons.Count);
        foreach (var btn in buttons.Where(b => Attr(b, "Name") != "PauseButton"))
            Assert.False(string.IsNullOrWhiteSpace(Attr(btn, "ToolTip")));

        var qr = LoadXaml("AutomationPortal.App", @"Shell\QuickRunWindow.xaml");
        Assert.False(string.IsNullOrWhiteSpace(Attr(ByName(qr, "CopyAnswer"), "ToolTip")));
    }

    [Fact]
    public void Counts_timings_and_durations_use_tabular_numerals()
    {
        Assert.Equal("Tabular", Attr(ByName(LoadXaml("AutomationPortal.App", @"Pages\LibraryPage.xaml"), "SubtitleText"), "Typography.NumeralAlignment"));
        Assert.Equal("Tabular", Attr(ByName(LoadXaml("AutomationPortal.App", @"Controls\ShortcutTile.xaml"), "ProgressLine"), "Typography.NumeralAlignment"));
        Assert.Equal("Tabular", Attr(ByName(LoadXaml("AutomationPortal.App", @"Pages\AutomationsPage.xaml"), "SubtitleText"), "Typography.NumeralAlignment"));
        Assert.Equal("Tabular", Attr(ByName(LoadXaml("AutomationPortal.App", @"Pages\SettingsPage.xaml"), "VersionText"), "Typography.NumeralAlignment"));
        Assert.Equal("Tabular", Attr(ByName(LoadXaml("AutomationPortal.App", @"Pages\SettingsPage.xaml"), "TrialText"), "Typography.NumeralAlignment"));

        var history = LoadXaml("AutomationPortal.App", @"Pages\RunHistoryPage.xaml");
        Assert.Equal("Tabular", Attr(ByName(history, "SubtitleText"), "Typography.NumeralAlignment"));
        Assert.Equal("Tabular", Attr(ByName(history, "TimeSavedText"), "Typography.NumeralAlignment"));
        var tabularTexts = history.Descendants().Where(e => e.Name.LocalName is "TextBlock" or "TextBox" && Attr(e, "Typography.NumeralAlignment") == "Tabular").ToList();
        Assert.True(tabularTexts.Count >= 4, "Expected SubtitleText, TimeSavedText, When, and Duration to use Tabular numerals.");

        var actionPanel = LoadXaml("AutomationPortal.Editor", @"UI\ActionPanelView.xaml");
        Assert.Contains(actionPanel.Descendants().Where(e => e.Name.LocalName == "TextBlock"),
            tb => Attr(tb, "Text") == "{Binding Count}" && Attr(tb, "Typography.NumeralAlignment") == "Tabular");
    }

    [Fact]
    public void Empty_and_filtered_empty_states_have_actionable_CTAs()
    {
        var lib = LoadXaml("AutomationPortal.App", @"Pages\LibraryPage.xaml");
        Assert.NotNull(ByName(lib, "EmptyClearSearchButton"));
        Assert.NotNull(ByName(lib, "EmptyShowAllButton"));
        Assert.NotNull(ByName(lib, "EmptyGalleryButton"));
        Assert.NotNull(ByName(lib, "EmptyCreateButton"));
        Assert.NotNull(ByName(lib, "EmptyDescribeButton"));

        var snippets = LoadXaml("AutomationPortal.App", @"Pages\SnippetsPage.xaml");
        Assert.NotNull(ByName(snippets, "FilteredEmptyState"));
        Assert.NotNull(ByName(snippets, "ClearFilterButton"));

        var history = LoadXaml("AutomationPortal.App", @"Pages\RunHistoryPage.xaml");
        Assert.NotNull(ByName(history, "EmptyClearFiltersButton"));
        Assert.NotNull(ByName(history, "EmptyOpenButton"));

        var settings = LoadXaml("AutomationPortal.App", @"Pages\SettingsPage.xaml");
        Assert.NotNull(ByName(settings, "EmptySettingsState"));
        Assert.NotNull(ByName(settings, "ClearSettingsSearchButton"));

        var panel = LoadXaml("AutomationPortal.Editor", @"UI\ActionPanelView.xaml");
        Assert.NotNull(ByName(panel, "ClearSearchButton"));
        Assert.NotNull(ByName(panel, "ShowAdvancedButton"));
    }

    [Fact]
    public void Badges_and_tiles_avoid_hardcoded_white_text_and_support_high_contrast()
    {
        var newBadge = File.ReadAllText(Path.Combine(Root(), "src", "AutomationPortal.App", "Controls", "NewBadge.cs"));
        Assert.DoesNotContain("Brushes.White", newBadge);
        Assert.Contains("DsOnAccentTextBrush", newBadge);

        var aiPanel = File.ReadAllText(Path.Combine(Root(), "src", "AutomationPortal.App", "Pages", "AiSettingsPanel.cs"));
        Assert.DoesNotContain("Brushes.White", aiPanel);
        Assert.Contains("DsOnAccentTextBrush", aiPanel);

        var styles = File.ReadAllText(Path.Combine(Root(), "src", "AutomationPortal.App", "Resources", "Styles.xaml"));
        Assert.Contains("FlowHoverBorderBrush", styles);
        Assert.Contains("FlowPressBorderBrush", styles);

        var tile = File.ReadAllText(Path.Combine(Root(), "src", "AutomationPortal.App", "Controls", "ShortcutTile.xaml"));
        Assert.DoesNotContain("Foreground=\"White\"", tile);
    }

    [Fact]
    public void Resx_files_across_all_20_locales_in_App_and_Editor_are_valid_utf8_xml_without_bom()
    {
        foreach (var project in new[] { "AutomationPortal.App", "AutomationPortal.Editor" })
        {
            var files = Directory.GetFiles(Path.Combine(Root(), "src", project), "Strings*.resx");
            Assert.Equal(20, files.Length);
            foreach (var file in files)
            {
                var bytes = File.ReadAllBytes(file);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, $"BOM found in {file}");
                _ = XDocument.Parse(File.ReadAllText(file));
            }
        }
    }

    [Fact]
    public void EmptyReveal_and_PageSlide_are_interruptible_and_honor_reduced_motion()
    {
        SharedSta.Run(() =>
        {
            var prev = Motion.Mode;
            try
            {
                Motion.Mode = MotionMode.FollowWindows;
                var panel = new StackPanel { Visibility = Visibility.Collapsed };
                EmptyReveal.Set(panel, true);
                Assert.Equal(Visibility.Visible, panel.Visibility);
                EmptyReveal.Set(panel, false);
                Assert.Equal(Visibility.Collapsed, panel.Visibility);
                Assert.Equal(1.0, panel.Opacity);
                Assert.Equal(0.0, Assert.IsType<TranslateTransform>(panel.RenderTransform).Y);

                Motion.Mode = MotionMode.Reduced;
                EmptyReveal.Set(panel, true);
                Assert.Equal(Visibility.Visible, panel.Visibility);
                Assert.Equal(1.0, panel.Opacity);
                Assert.Equal(0.0, Assert.IsType<TranslateTransform>(panel.RenderTransform).Y);

                var page = new Grid();
                Motion.Mode = MotionMode.FollowWindows;
                PageSlide.Play(page, true);
                PageSlide.Play(page, false);
                Motion.Mode = MotionMode.Reduced;
                PageSlide.Play(page, true);
                Assert.Equal(1.0, page.Opacity);
                Assert.Same(Transform.Identity, page.RenderTransform);
            }
            finally
            {
                Motion.Mode = prev;
            }
        });
    }
}
