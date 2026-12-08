using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Xunit;

namespace AutomationPortal.App.Tests;

public class RtlAndA11yContractTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void RtlLayout_tracks_rtl_culture_and_mirrors_directional_elements_in_rtl()
    {
        SharedSta.Run(() =>
        {
            var prevUi = Thread.CurrentThread.CurrentUICulture;
            var prev = Thread.CurrentThread.CurrentCulture;
            try
            {
                // Set only this STA thread's culture so parallel xUnit threads keep their default culture.
                var ar = CultureInfo.GetCultureInfo("ar-SA");
                Thread.CurrentThread.CurrentUICulture = ar;
                Thread.CurrentThread.CurrentCulture = ar;
                Assert.True(RtlLayout.IsRightToLeft);
                Assert.Equal(FlowDirection.RightToLeft, RtlLayout.Direction);

                var box = new Border();
                RtlLayout.SetMirrorInRtl(box, true);
                var transform = Assert.IsType<ScaleTransform>(box.RenderTransform);
                Assert.Equal(-1, transform.ScaleX);
                Assert.Equal(1, transform.ScaleY);

                var ltrBox = new Border();
                RtlLayout.KeepLtr(ltrBox);
                Assert.Equal(FlowDirection.LeftToRight, ltrBox.FlowDirection);

                var applied = new Border();
                RtlLayout.Apply(applied);
                Assert.Equal(FlowDirection.RightToLeft, applied.FlowDirection);

                var de = CultureInfo.GetCultureInfo("de-DE");
                Thread.CurrentThread.CurrentUICulture = de;
                Thread.CurrentThread.CurrentCulture = de;
                Assert.False(RtlLayout.IsRightToLeft);
                Assert.Equal(FlowDirection.LeftToRight, RtlLayout.Direction);

                RtlLayout.SetMirrorInRtl(box, false);
                Assert.NotEqual(-1, (box.RenderTransform as ScaleTransform)?.ScaleX);
            }
            finally
            {
                Thread.CurrentThread.CurrentUICulture = prevUi;
                Thread.CurrentThread.CurrentCulture = prev;
            }
        });
    }

    [Fact]
    public void RtlLayout_parses_lang_override_and_marks_technical_parameters_ltr()
    {
        Assert.Equal("ar-SA", RtlLayout.CultureOverrideFromArgs(["--no-global-input", "--lang", "ar-SA", "--show", "library"]));

        Assert.True(RtlLayout.IsTechnicalLtrParameter(new ParameterDescriptor { Key = "path", Label = "File", Type = ParamType.File }));
        Assert.True(RtlLayout.IsTechnicalLtrParameter(new ParameterDescriptor { Key = "url", Label = "URL", Type = ParamType.Url }));
        Assert.True(RtlLayout.IsTechnicalLtrParameter(new ParameterDescriptor { Key = "cron", Label = "Schedule", Type = ParamType.Text }));
        Assert.True(RtlLayout.IsTechnicalLtrParameter(new ParameterDescriptor { Key = "pattern", Label = "Regex", Type = ParamType.Text }));
        Assert.False(RtlLayout.IsTechnicalLtrParameter(new ParameterDescriptor { Key = "message", Label = "Message", Type = ParamType.Text }));
    }

    [Fact]
    public void ViewModel_ToString_provides_readable_uia_labels_not_clr_type_names()
    {
        var palette = new PaletteEntry(PaletteKind.Command, "Run Check", "Shortcut", "cmd:1");
        Assert.Equal("Run Check, Shortcut", palette.ToString());

        var record = new RunRecord
        {
            RunId = "r1",
            ShortcutName = "Daily Export",
            Status = RunStatus.Succeeded,
            Source = RunSource.Library,
            Started = DateTimeOffset.UtcNow,
            DurationMs = 1500,
        };
        var row = new HistoryRowVm(record);
        var str = row.ToString();
        Assert.Contains("Daily Export", str);
        Assert.DoesNotContain(nameof(HistoryRowVm), str);
    }

    [Fact]
    public void ScrollViewer_tabstop_and_heading_levels_match_a11y_contract()
    {
        var root = RepoRoot();

        // Only SettingsScroll keeps IsTabStop="False"; dynamic pages keep default keyboard scrollability.
        var settingsXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml"));
        Assert.Contains("x:Name=\"SettingsScroll\"", settingsXaml);
        Assert.Contains("IsTabStop=\"False\"", settingsXaml);

        foreach (var path in new[]
        {
            Path.Combine(root, "src", "AutomationPortal.App", "Pages", "LibraryPage.xaml"),
            Path.Combine(root, "src", "AutomationPortal.App", "Pages", "AutomationsPage.xaml"),
            Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SnippetsPage.xaml"),
            Path.Combine(root, "src", "AutomationPortal.App", "Pages", "GalleryPage.xaml"),
            Path.Combine(root, "src", "AutomationPortal.App", "Pages", "RunHistoryPage.xaml"),
            Path.Combine(root, "src", "AutomationPortal.App", "Shell", "QuickPanelWindow.xaml"),
        })
        {
            var xaml = File.ReadAllText(path);
            var doc = XDocument.Parse(xaml);
            var scrollViewers = doc.Descendants().Where(e => e.Name.LocalName == "ScrollViewer");
            foreach (var sv in scrollViewers)
            {
                var tabStop = sv.Attributes().FirstOrDefault(a => a.Name.LocalName == "IsTabStop")?.Value;
                Assert.NotEqual("False", tabStop);
            }
        }

        var stylesXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Resources", "Styles.xaml"));
        Assert.Contains("AutomationProperties.HeadingLevel\" Value=\"Level1\"", stylesXaml);
        Assert.Contains("AutomationProperties.HeadingLevel\" Value=\"Level2\"", stylesXaml);
        Assert.Contains("FlowSelectedBorderBrush", stylesXaml);

        var editorStylesXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "Resources", "EditorResources.xaml"));
        Assert.Contains("FlowSelectedBorderBrush", editorStylesXaml);
        Assert.Contains("FlowHoverBorderBrush", editorStylesXaml);
    }

    [Fact]
    public void Technical_islands_in_app_and_editor_keep_ltr_and_directional_glyphs_mirror()
    {
        var root = RepoRoot();

        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "MainWindow.xaml"));
        Assert.Contains("MinWidth=\"460\"", mainXaml);

        var snippetsXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SnippetsPage.xaml"));
        Assert.Contains("FlowDirection=\"LeftToRight\"", snippetsXaml);

        var settingsXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml"));
        Assert.Contains("FlowDirection=\"LeftToRight\"", settingsXaml);

        var historyXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "RunHistoryPage.xaml"));
        Assert.Contains("FlowDirection=\"LeftToRight\"", historyXaml);

        var panelXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "UI", "ActionPanelView.xaml"));
        Assert.Contains("RtlLayout.MirrorInRtl", panelXaml);

        var editorXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "ShortcutEditorWindow.xaml"));
        Assert.Contains("RtlLayout.MirrorInRtl=\"True\"", editorXaml);
    }

    [Fact]
    public void HighContrast_class_defines_selected_border_brush()
    {
        var root = RepoRoot();
        var hc = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "HighContrast.cs"));
        Assert.Contains("FlowSelectedBorderBrush", hc);
        Assert.Contains("FlowHoverBorderBrush", hc);
    }
}
