using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AutomationPortal.App.Tests;

public class SoakAndLifecycleTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string ReadAppFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root(), "src", "AutomationPortal.App" }.Concat(parts).ToArray()));

    [Theory]
    [InlineData("Pages", "LibraryPage.xaml.cs", "_host.Library.Changed", "_host.Runs.StateChanged", "_host.Runs.ProgressChanged")]
    [InlineData("Pages", "AutomationsPage.xaml.cs", "_host.Library.Changed", "_host.Settings.Changed", "_host.TriggerHost.Automations.AutomationRan", "_host.TriggerHost.Automations.StatusChanged", "_host.Runs.StateChanged")]
    [InlineData("Pages", "SnippetsPage.xaml.cs", "_host.Library.Changed")]
    [InlineData("Pages", "RunHistoryPage.xaml.cs", "_host.Runs.StateChanged")]
    [InlineData("Pages", "SettingsPage.xaml.cs", "_host.Settings.Changed", "_host.HotkeyProblemsChanged", "_host.Plan.Changed")]
    public void Cached_pages_subscribe_on_loaded_and_unsubscribe_on_unloaded(string folder, string file, params string[] events)
    {
        var code = ReadAppFile(folder, file);
        Assert.Contains("Loaded +=", code);
        Assert.Contains("Unloaded +=", code);
        foreach (var ev in events)
        {
            Assert.Contains(ev + " +=", code);
            Assert.Contains(ev + " -=", code);
        }
    }

    [Fact]
    public void SnippetsPage_flushes_pending_save_timer_on_unload()
    {
        var code = ReadAppFile("Pages", "SnippetsPage.xaml.cs");
        Assert.Contains("FlushSave();", code);
        var idxUnload = code.IndexOf("private void Unsubscribe()", StringComparison.Ordinal);
        Assert.True(idxUnload >= 0);
        Assert.Contains("FlushSave();", code[idxUnload..]);
    }

    [Fact]
    public void MainWindow_and_TrayService_unsubscribe_host_events_on_teardown()
    {
        var main = ReadAppFile("MainWindow.xaml.cs");
        Assert.Contains("_host.Library.Changed -=", main);
        Assert.Contains("_host.Runs.StateChanged -=", main);
        Assert.Contains("_host.Runs.ProgressChanged -=", main);
        Assert.Contains("_host.Plan.Changed -=", main);
        Assert.Contains("_host.UpdateNoticeChanged -=", main);

        var tray = ReadAppFile("Shell", "TrayService.cs");
        Assert.Contains("_host.Settings.Changed -=", tray);
        Assert.Contains("_host.Runs.StateChanged -=", tray);
    }

    [Fact]
    public void MainWindow_OnClosing_honors_Recycling_before_hiding_or_exiting()
    {
        var main = ReadAppFile("MainWindow.xaml.cs");
        var idxClosing = main.IndexOf("protected override void OnClosing", StringComparison.Ordinal);
        Assert.True(idxClosing >= 0);
        var body = main[idxClosing..];
        var idxRecycling = body.IndexOf("Recycling", StringComparison.Ordinal);
        var idxTray = body.IndexOf("KeepRunningInTray", StringComparison.Ordinal);
        Assert.True(idxRecycling >= 0 && idxTray > idxRecycling);
    }

    [Fact]
    public void Settings_CtrlF_routes_to_SettingsSearchBox_when_on_SettingsPage()
    {
        var main = ReadAppFile("MainWindow.xaml.cs");
        Assert.Contains("AppPage.Settings", main);
        Assert.Contains("settings.FocusSearch()", main);

        var settings = ReadAppFile("Pages", "SettingsPage.xaml.cs");
        Assert.Contains("public void FocusSearch()", settings);
        Assert.Contains("SettingsSearchBox.Focus()", settings);
    }

    [Fact]
    public void UserGuide_documents_verified_shortcuts_and_features()
    {
        var guide = File.ReadAllText(Path.Combine(Root(), "docs", "USER-GUIDE.md"));
        foreach (var expected in new[]
        {
            "Ctrl+1 to Ctrl+6",
            "Ctrl+K",
            "Ctrl+,",
            "Ctrl+N",
            "Ctrl+E",
            "Ctrl+F",
            "F5",
            "Shift+F5",
            "Search settings",
            "Record a new shortcut",
            "Show all shortcuts",
            "Quick Panel",
            "Command palette",
            "Quick Run",
            "Pinned",
            "All Shortcuts",
        })
        {
            Assert.Contains(expected, guide);
        }
        Assert.DoesNotContain("Nothing found. Try another word...", guide);
        Assert.DoesNotContain("Settings > General > Shortcut tiles", guide);
    }

    [Fact]
    public void All_20_App_and_Editor_resx_files_are_valid_xml_with_matching_keys()
    {
        foreach (var project in new[] { "AutomationPortal.App", "AutomationPortal.Editor" })
        {
            var dir = Path.Combine(Root(), "src", project);
            var files = Directory.GetFiles(dir, "Strings*.resx");
            Assert.Equal(20, files.Length);
            var baseDoc = XDocument.Load(Path.Combine(dir, "Strings.resx"));
            var baseKeys = baseDoc.Descendants("data").Select(e => (string?)e.Attribute("name")).Where(n => n is not null).ToHashSet();
            Assert.NotEmpty(baseKeys);
            foreach (var file in files)
            {
                var doc = XDocument.Load(file);
                var keys = doc.Descendants("data").Select(e => (string?)e.Attribute("name")).Where(n => n is not null).ToHashSet();
                Assert.True(baseKeys.SetEquals(keys), $"Key parity mismatch in {file}");
            }
        }
    }

    [Fact]
    public void CommandPalette_handles_window_PreviewKeyDown_and_Release_build_is_deterministic()
    {
        var palette = ReadAppFile("Dialogs", "CommandPaletteWindow.cs");
        Assert.Contains("\n        PreviewKeyDown += OnKeyDown;", palette.Replace("\r\n", "\n"));

        var props = File.ReadAllText(Path.Combine(Root(), "Directory.Build.props"));
        Assert.Contains("<Deterministic>true</Deterministic>", props);
        Assert.Contains("ContinuousIntegrationBuild", props);
    }
}
