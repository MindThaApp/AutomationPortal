using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Shell;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Xunit;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.App.Tests;

[Collection("Wpf application")]
public sealed class SelectableTextAndCopyDetailsTests : IDisposable
{
    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-sel-" + Guid.NewGuid().ToString("N")[..8]);

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    private static void NewApp()
    {
        _ = typeof(AutomationPortal.App.Services.ThemeService).Assembly;
        _ = typeof(AutomationPortal.Editor.Motion).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.Contains("SelectableText")) return;
        var d = new ResourceDictionary();
        d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        d.MergedDictionaries.Add(new ControlsDictionary());
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.Light.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
        app.Resources = d;
        AutomationPortal.Editor.AppearanceTokens.Apply(app, new AppSettings());
    }

    private AppHost CreateHost()
    {
        NewApp();
        return AppHost.Create(
            new[] { "--data-root", _root, "--no-global-input", "--fake-recorder" },
            System.Windows.Threading.Dispatcher.CurrentDispatcher);
    }

    private static IEnumerable<DependencyObject> LogicalTree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep)
                foreach (var nested in LogicalTree(dep))
                    yield return nested;
        }
    }

    private static XDocument LoadAppXaml(string relativePath) =>
        XDocument.Load(Path.Combine(Repo(), "src", "AutomationPortal.App", relativePath));

    private static string? ElementName(XElement e) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value;

    private static XElement ByName(XDocument doc, string name) =>
        doc.Descendants().First(e => ElementName(e) == name);

    [Fact]
    public void Page_banners_status_and_error_elements_in_xaml_are_selectable_textboxes_with_copy_details()
    {
        var library = LoadAppXaml(@"Pages\LibraryPage.xaml");
        foreach (var name in new[] { "SubtitleText", "ResultTitle", "ResultMessage", "EmptyTitle", "EmptyText" })
            Assert.Equal("TextBox", ByName(library, name).Name.LocalName);
        Assert.NotNull(ByName(library, "ResultCopyDetails"));

        var automations = LoadAppXaml(@"Pages\AutomationsPage.xaml");
        foreach (var name in new[] { "SubtitleText", "StatusBannerText", "TestTitle", "TestMessage" })
            Assert.Equal("TextBox", ByName(automations, name).Name.LocalName);
        Assert.NotNull(ByName(automations, "StatusBannerCopyDetailsButton"));
        Assert.NotNull(ByName(automations, "TestCopyDetails"));

        var gallery = LoadAppXaml(@"Pages\GalleryPage.xaml");
        foreach (var name in new[] { "StatusText", "AddedText" })
            Assert.Equal("TextBox", ByName(gallery, name).Name.LocalName);

        var snippets = LoadAppXaml(@"Pages\SnippetsPage.xaml");
        foreach (var name in new[] { "SubtitleText", "StatusBannerText", "AbbrError", "PreviewText" })
            Assert.Equal("TextBox", ByName(snippets, name).Name.LocalName);

        var settings = LoadAppXaml(@"Pages\SettingsPage.xaml");
        foreach (var name in new[] { "HomeProblem", "QuickRunKeyProblem", "SelectionKeyProblem", "PanelKeyProblem", "SettingsStatusText", "RevertStatusText", "VersionText" })
            Assert.Equal("TextBox", ByName(settings, name).Name.LocalName);

        var history = LoadAppXaml(@"Pages\RunHistoryPage.xaml");
        foreach (var name in new[] { "SubtitleText", "TimeSavedText" })
            Assert.Equal("TextBox", ByName(history, name).Name.LocalName);

        var quickRun = LoadAppXaml(@"Shell\QuickRunWindow.xaml");
        foreach (var name in new[] { "NoMatches", "AnswerPrivacy", "StatusLineText", "Hints", "AnswerText" })
            Assert.Equal("TextBox", ByName(quickRun, name).Name.LocalName);
        Assert.NotNull(ByName(quickRun, "CopyErrorDetails"));

        var quickPanel = LoadAppXaml(@"Shell\QuickPanelWindow.xaml");
        Assert.Equal("TextBox", ByName(quickPanel, "StatusLineText").Name.LocalName);
    }

    [Fact]
    public void PlanSettingsPanel_and_UpgradeDialog_do_not_use_InfoBar_and_expose_selectable_text_and_copy_details()
    {
        var planSrc = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Pages", "PlanSettingsPanel.cs"));
        Assert.DoesNotContain("InfoBar", planSrc);

        var upgradeSrc = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Dialogs", "UpgradeDialog.cs"));
        Assert.DoesNotContain("InfoBar", upgradeSrc);

        SharedSta.Run(() =>
        {
            using var host = CreateHost();
            var panel = new PlanSettingsPanel(host);
            panel.ApplyStateForTest(Logic.PlanSettingsPhase.CatalogUnavailable);
            var catalogTree = LogicalTree(panel).ToList();
            Assert.Empty(catalogTree.OfType<InfoBar>());
            Assert.Contains(catalogTree.OfType<TextBox>(), tb => tb.IsReadOnly && tb.Text == Strings.Get("Plan_CatalogUnavailable"));
            Assert.Contains(catalogTree.OfType<Wpf.Ui.Controls.Button>(), b => string.Equals(b.Content?.ToString(), Strings.Get("SettingsPage_CopyDetails"), StringComparison.Ordinal) && b.Visibility == Visibility.Visible);

            panel.ApplyStateForTest(Logic.PlanSettingsPhase.StatusMessage, "Couldn't complete purchase.", isError: true);
            var errorTree = LogicalTree(panel).ToList();
            Assert.Contains(errorTree.OfType<TextBox>(), tb => tb.IsReadOnly && tb.Text == "Couldn't complete purchase.");
            Assert.Contains(errorTree.OfType<Wpf.Ui.Controls.Button>(), b => string.Equals(b.Content?.ToString(), Strings.Get("SettingsPage_CopyDetails"), StringComparison.Ordinal) && b.Visibility == Visibility.Visible);

            var body = UpgradeDialog.BuildContent(
                "You have 5 shortcuts.",
                out var bodyText,
                out _,
                out var catalogBanner,
                out var catalogBannerText,
                out var status,
                out var statusCopyDetails);
            Assert.True(bodyText.IsReadOnly);
            Assert.True(catalogBannerText.IsReadOnly);
            Assert.True(status.IsReadOnly);
            Assert.Equal(Strings.Get("SettingsPage_CopyDetails"), statusCopyDetails.Content);
            var bannerTree = LogicalTree(catalogBanner).ToList();
            Assert.Contains(bannerTree.OfType<Wpf.Ui.Controls.Button>(), b => string.Equals(b.Content?.ToString(), Strings.Get("SettingsPage_CopyDetails"), StringComparison.Ordinal));
            Assert.Empty(LogicalTree(body).OfType<InfoBar>());
        });
    }

    [Fact]
    public void Prompts_dialogs_use_selectable_text_and_MessageAsync_has_copy_details()
    {
        var promptsSrc = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.App", "Dialogs", "Prompts.cs"));
        Assert.DoesNotContain("Ui.Text(", promptsSrc);

        SharedSta.Run(() =>
        {
            NewApp();
            var dlg = Prompts.BuildMessageDialog("Couldn't open file", "Access to C:\\test.txt was denied.");
            var nodes = LogicalTree(dlg).ToList();
            Assert.Contains(nodes.OfType<TextBox>(), tb => tb.IsReadOnly && tb.Text.Contains("Access to C:\\test.txt was denied."));
            Assert.Contains(nodes.OfType<Wpf.Ui.Controls.Button>(), b => string.Equals(b.Content?.ToString()?.Replace("_", ""), Strings.Get("SettingsPage_CopyDetails"), StringComparison.Ordinal));
            dlg.Close();
        });
    }

    [Fact]
    public void LibraryPage_and_AutomationsPage_error_bars_expose_selectable_text_and_copy_details()
    {
        SharedSta.Run(() =>
        {
            using var host = CreateHost();
            var lib = new LibraryPage(host);
            lib.ShowErrorBarForTest("\"Test\" didn't finish", "Step 2 failed.");
            var resultTitle = Assert.IsType<TextBox>(lib.FindName("ResultTitle"));
            var resultMessage = Assert.IsType<TextBox>(lib.FindName("ResultMessage"));
            var resultCopy = Assert.IsType<Wpf.Ui.Controls.Button>(lib.FindName("ResultCopyDetails"));
            Assert.True(resultTitle.IsReadOnly);
            Assert.True(resultMessage.IsReadOnly);
            Assert.Equal(Visibility.Visible, resultCopy.Visibility);

            var auto = new AutomationsPage(host);
            auto.ShowTestFailureForTest("Test failed", "Missing trigger.");
            var testTitle = Assert.IsType<TextBox>(auto.FindName("TestTitle"));
            var testMessage = Assert.IsType<TextBox>(auto.FindName("TestMessage"));
            var testCopy = Assert.IsType<Wpf.Ui.Controls.Button>(auto.FindName("TestCopyDetails"));
            Assert.True(testTitle.IsReadOnly);
            Assert.True(testMessage.IsReadOnly);
            Assert.Equal(Visibility.Visible, testCopy.Visibility);
        });
    }

    [Fact]
    public void RunHistoryPage_details_use_selectable_textboxes_for_errors_output_and_steps()
    {
        SharedSta.Run(() =>
        {
            using var host = CreateHost();
            var run = new RunRecord
            {
                RunId = "run001",
                ShortcutId = Guid.NewGuid(),
                ShortcutName = "Broken Flow",
                Started = DateTimeOffset.Now,
                DurationMs = 120,
                Status = RunStatus.Failed,
                Source = RunSource.Library,
                ErrorMessage = "Step 1 failed because C:\\missing.txt was not found.",
                OutputPreview = "Partial output line",
                Steps =
                {
                    new StepLog { Uid = "s1", ActionId = "file.read", Title = "Read file", DurationMs = 50, Error = "File missing" }
                }
            };
            host.History.Add(run);

            var page = new RunHistoryPage(host);
            page.Navigated(new NavTarget(AppPage.History));
            var list = Assert.IsType<ListBox>(page.FindName("RunList"));
            Assert.True(list.Items.Count > 0);
            list.SelectedIndex = 0;

            var details = Assert.IsType<StackPanel>(page.FindName("DetailsPanel"));
            var nodes = LogicalTree(details).ToList();
            var boxes = nodes.OfType<TextBox>().ToList();
            Assert.All(boxes, b => Assert.True(b.IsReadOnly));
            Assert.Contains(boxes, b => b.Text.Contains("C:\\missing.txt"));
            Assert.Contains(boxes, b => b.Text.Contains("Partial output line"));
            Assert.Contains(boxes, b => b.Text.Contains("File missing"));
            Assert.Contains(nodes.OfType<Button>(), b => string.Equals(b.Content?.ToString(), Strings.Get("RunHistoryPage_CopyDetails"), StringComparison.Ordinal));
        });
    }

    [Fact]
    public void QuickRunWindow_and_QuickPanelWindow_status_lines_are_selectable_without_showing_windows()
    {
        SharedSta.Run(() =>
        {
            using var host = CreateHost();
            var qr = new QuickRunWindow(host);
            Assert.IsType<TextBox>(qr.FindName("StatusLineText"));
            Assert.True(((TextBox)qr.FindName("StatusLineText")).IsReadOnly);
            Assert.IsType<TextBox>(qr.FindName("NoMatches"));
            Assert.IsType<TextBox>(qr.FindName("Hints"));
            Assert.IsType<TextBox>(qr.FindName("AnswerPrivacy"));
            var copyError = Assert.IsType<Wpf.Ui.Controls.Button>(qr.FindName("CopyErrorDetails"));
            var copyAnswer = Assert.IsType<Wpf.Ui.Controls.Button>(qr.FindName("CopyAnswer"));
            qr.ShowAnswerErrorForTest("Provider timed out.");
            Assert.Equal(Visibility.Collapsed, copyAnswer.Visibility);
            Assert.False(copyAnswer.IsEnabled);
            Assert.Equal(Visibility.Visible, copyError.Visibility);

            var qp = new QuickPanelWindow(host);
            var qpStatus = Assert.IsType<TextBox>(qp.FindName("StatusLineText"));
            Assert.True(qpStatus.IsReadOnly);

            qr.Close();
            qp.Close();
        });
    }

    public void Dispose()
    {
        try
        {
            if (Path.GetFileName(_root).StartsWith("ap-sel-", StringComparison.Ordinal) && Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch { }
    }
}
