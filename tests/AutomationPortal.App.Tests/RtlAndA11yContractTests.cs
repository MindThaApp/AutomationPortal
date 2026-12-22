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

    [Fact]
    public void List_and_items_controls_across_app_and_editor_have_automation_names()
    {
        var root = RepoRoot();
        var targets = new (string RelPath, string ElementName)[]
        {
            ("src/AutomationPortal.App/Pages/LibraryPage.xaml", "TileList"),
            ("src/AutomationPortal.App/Shell/QuickPanelWindow.xaml", "TileList"),
            ("src/AutomationPortal.Editor/UI/ActionPanelView.xaml", "PanelList"),
            ("src/AutomationPortal.App/Pages/RunHistoryPage.xaml", "RunList"),
            ("src/AutomationPortal.App/Pages/SnippetsPage.xaml", "SnippetList"),
            ("src/AutomationPortal.App/Shell/QuickRunWindow.xaml", "ResultList"),
            ("src/AutomationPortal.Editor/ShortcutEditorWindow.xaml", "ActionList"),
        };

        foreach (var (rel, name) in targets)
        {
            var doc = XDocument.Load(Path.Combine(root, rel));
            var el = doc.Descendants().FirstOrDefault(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
            Assert.NotNull(el);
            var uiaName = el!.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(uiaName), $"{rel}:{name} lacks AutomationProperties.Name");
        }
    }

    [Fact]
    public void Status_error_and_path_surfaces_use_DsSelectableText_without_focus_suppression()
    {
        var root = RepoRoot();
        var tokensXaml = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "Resources", "Tokens.xaml"));
        Assert.Contains("x:Key=\"DsSelectableText\"", tokensXaml);

        var selectableIds = new (string RelPath, string[] Names)[]
        {
            ("src/AutomationPortal.App/Pages/LibraryPage.xaml", new[] { "ResultTitle", "ResultMessage" }),
            ("src/AutomationPortal.App/Pages/AutomationsPage.xaml", new[] { "StatusBannerText", "TestTitle", "TestMessage" }),
            ("src/AutomationPortal.App/Pages/GalleryPage.xaml", new[] { "StatusText", "AddedText" }),
            ("src/AutomationPortal.App/Pages/SnippetsPage.xaml", new[] { "SubtitleText", "StatusBannerText", "AbbrError", "PreviewText" }),
            ("src/AutomationPortal.Editor/ShortcutEditorWindow.xaml", new[] { "SaveText", "DryRunStatusText" }),
            ("src/AutomationPortal.App/Shell/QuickPanelWindow.xaml", new[] { "StatusLineText" }),
            ("src/AutomationPortal.App/Shell/QuickRunWindow.xaml", new[] { "NoMatches", "AnswerText", "AnswerPrivacy", "StatusLineText", "Hints" }),
            ("src/AutomationPortal.App/Pages/SettingsPage.xaml", new[] { "SettingsStatusText", "RevertStatusText", "HomeProblem", "QuickRunKeyProblem", "SelectionKeyProblem", "PanelKeyProblem", "LibraryPathText", "VersionText", "TrialText" }),
            ("src/AutomationPortal.App/Controls/DayStream.xaml", new[] { "StatusText", "EmptyTitle", "ErrorText" }),
            ("src/AutomationPortal.App/Pages/LaunchpadPage.xaml", new[] { "StatusText" }),
        };

        foreach (var (rel, names) in selectableIds)
        {
            var doc = XDocument.Load(Path.Combine(root, rel));
            foreach (var name in names)
            {
                var el = doc.Descendants().FirstOrDefault(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
                Assert.NotNull(el);
                Assert.Equal("TextBox", el!.Name.LocalName);
                var style = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "Style")?.Value ?? "";
                Assert.Contains("DsSelectableText", style);
                var focusVisual = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "FocusVisualStyle")?.Value;
                Assert.NotEqual("{x:Null}", focusVisual);
            }
        }
    }

    [Fact]
    public void Focus_visuals_keyboard_access_and_contrast_contracts_hold_across_views()
    {
        var root = RepoRoot();

        var quickRun = XDocument.Load(Path.Combine(root, "src", "AutomationPortal.App", "Shell", "QuickRunWindow.xaml"));
        var box = quickRun.Descendants().First(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "Box"));
        Assert.NotEqual("{x:Null}", box.Attributes().FirstOrDefault(a => a.Name.LocalName == "FocusVisualStyle")?.Value);
        var resultList = quickRun.Descendants().First(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ResultList"));
        Assert.NotEqual("False", resultList.Attributes().FirstOrDefault(a => a.Name.LocalName == "Focusable")?.Value);
        var itemFocusables = resultList.Descendants().Where(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "Focusable" && (string?)e.Attribute("Value") == "False");
        Assert.Empty(itemFocusables);

        var tileXaml = XDocument.Load(Path.Combine(root, "src", "AutomationPortal.App", "Controls", "ShortcutTile.xaml"));
        var moreBtn = tileXaml.Descendants().First(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "MoreButton"));
        Assert.Null(moreBtn.Attributes().FirstOrDefault(a => a.Name.LocalName == "Opacity"));

        var launchpadXaml = XDocument.Load(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml"));
        foreach (var countName in new[] { "PinnedCount", "AllCount" })
        {
            var countEl = launchpadXaml.Descendants().First(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == countName));
            Assert.Null(countEl.Attributes().FirstOrDefault(a => a.Name.LocalName == "Opacity"));
        }

        var automationsCs = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "AutomationsPage.xaml.cs"));
        Assert.DoesNotContain("card.Opacity", automationsCs);
        var snippetsCs = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SnippetsPage.xaml.cs"));
        Assert.DoesNotContain("EditorPanel.Opacity", snippetsCs);
        var dayStreamCs = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Controls", "DayStream.xaml.cs"));
        Assert.DoesNotContain("row.Opacity", dayStreamCs);

        var paletteCs = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Dialogs", "CommandPaletteWindow.cs"));
        var emptyActionLine = paletteCs.Split('\n').First(l => l.Contains("_emptyAction = new", StringComparison.Ordinal));
        Assert.DoesNotContain("Focusable = false", emptyActionLine);

        var upgradeCs = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Dialogs", "UpgradeDialog.cs"));
        Assert.Contains("AutomationProperties.SetHelpText(start", upgradeCs);
        Assert.DoesNotContain("trialRow.Children.Add(Ui.Text(Strings.Get(\"Trial_StartNote\")", upgradeCs);
    }

    [Fact]
    public void HistoryRowVm_exposes_theme_resource_status_brush_keys()
    {
        Assert.Equal("DsSuccessBrush", new HistoryRowVm(new RunRecord { RunId = "1", ShortcutName = "A", Status = RunStatus.Succeeded, Started = DateTimeOffset.UtcNow }).StatusBrushKey);
        Assert.Equal("DsCriticalBrush", new HistoryRowVm(new RunRecord { RunId = "2", ShortcutName = "B", Status = RunStatus.Failed, Started = DateTimeOffset.UtcNow }).StatusBrushKey);
        Assert.Equal("DsTextSecondaryBrush", new HistoryRowVm(new RunRecord { RunId = "3", ShortcutName = "C", Status = RunStatus.Cancelled, Started = DateTimeOffset.UtcNow }).StatusBrushKey);
        Assert.Equal("DsCautionBrush", new HistoryRowVm(new RunRecord { RunId = "4", ShortcutName = "D", Status = RunStatus.Stopped, Started = DateTimeOffset.UtcNow }).StatusBrushKey);
    }

    [Fact]
    public void HotkeyRecorderBox_and_Ui_Chip_expose_uia_properties_and_dynamic_focus_visuals()
    {
        SharedSta.Run(() =>
        {
            var box = new AutomationPortal.App.Controls.HotkeyRecorderBox();
            Assert.NotNull(box.ToolTip);
            Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(box)));
            Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetHelpText(box)));

            var chip = AutomationPortal.App.Infrastructure.Ui.Chip("Flash24", "blue");
            var icon = Assert.IsType<Wpf.Ui.Controls.SymbolIcon>(chip.Child);
            Assert.NotNull(icon);

            var sel = AutomationPortal.App.Infrastructure.Ui.SelectableText("hello", automationName: "Test status");
            Assert.True(sel.IsReadOnly);
            Assert.Equal("Test status", System.Windows.Automation.AutomationProperties.GetName(sel));
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(sel);
            Assert.NotNull(peer);
        });
    }
}
