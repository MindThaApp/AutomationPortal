using System.IO;
using System.Text.RegularExpressions;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Nothing old disappears in the redesign: every target of the old left pane (All Shortcuts, Pinned, each folder, New folder, Automations,
/// Snippets, Gallery, Run History, Settings, the trial chip) and every palette entry (page:*, folder:*, new-folder) still has a visible, enabled
/// home in the title bar strip, the shelf switcher or the folder chips, at wide and narrow widths.
/// </summary>
public class OldNavigationWalkTests
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Photos = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly NavFolder[] Folders = [new(Work, "Work", "Briefcase24"), new(Photos, "Photos", "Image24")];

    /// <summary>The old left pane item, and what the new navigation does to reach it.</summary>
    public enum Home { Shelf, Chip, NewFolder, Strip, TrialChip }

    public static IEnumerable<object[]> OldTargets()
    {
        // (old tag, page it opened, where it lives now, shelf when a shelf)
        foreach (var width in new[] { 1280.0, 1099.0, 860.0, 600.0, 599.0, 480.0 })
        {
            yield return [width, "all-shortcuts", AppPage.Library, Home.Shelf, LaunchpadShelf.All];
            yield return [width, "pinned", AppPage.Pinned, Home.Shelf, LaunchpadShelf.Pinned];
            yield return [width, "snippets", AppPage.Snippets, Home.Shelf, LaunchpadShelf.Snippets];
            yield return [width, "gallery", AppPage.Gallery, Home.Shelf, LaunchpadShelf.Gallery];
            yield return [width, "folder", AppPage.Folder, Home.Chip, null!];
            yield return [width, "new-folder", AppPage.Library, Home.NewFolder, null!];
            yield return [width, "automations", AppPage.Automations, Home.Strip, null!];
            yield return [width, "history", AppPage.History, Home.Strip, null!];
            yield return [width, "settings", AppPage.Settings, Home.Strip, null!];
            yield return [width, "trial-chip", AppPage.Settings, Home.TrialChip, null!];
        }
    }

    [Theory]
    [MemberData(nameof(OldTargets))]
    public void Every_old_pane_target_has_a_visible_enabled_home(double width, string oldTag, AppPage page, Home home, LaunchpadShelf? shelf)
    {
        var folderId = page == AppPage.Folder ? Photos : (Guid?)null;
        var m = NavigationStateModel.Evaluate(new NavInput(page, folderId, Folders, width, TrialDaysLeft: 3));
        switch (home)
        {
            case Home.Shelf:
                // The four shelf chips are always in the switcher (their labels give way to icons when narrow, the names stay in the tooltip).
                Assert.Equal(shelf, m.HighlightedShelf);
                Assert.Equal(page, LaunchpadPage.TargetOf(shelf!.Value).Page);
                Assert.Equal(shelf, LaunchpadPage.ShelfOf(page));
                break;
            case Home.Chip:
                var chip = Assert.Single(m.Chips, c => c.Id == folderId);
                Assert.True(chip.Current, oldTag);
                Assert.Equal(NavFoldersState.Populated, m.FoldersState);
                Assert.Equal(2, m.Chips.Count);
                break;
            case Home.NewFolder:
                // The New folder chip is always drawn (labelled when there are no folders); it has its own tip.
                Assert.False(string.IsNullOrWhiteSpace(m.NewFolderTip));
                var empty = NavigationStateModel.Evaluate(new NavInput(AppPage.Library, null, [], width, null));
                Assert.True(empty.NewFolderShowLabel);
                Assert.Equal(NavFoldersState.Empty, empty.FoldersState);
                break;
            case Home.Strip:
                var b = m.Buttons.Single(x => x.Page == page);
                Assert.True(b.Shown || b.InOverflow, $"{oldTag} at {width}px has no home");
                Assert.True(b.Shown ^ b.InOverflow);
                Assert.True(b.Current);
                if (b.InOverflow) { Assert.True(m.MoreShown); Assert.True(m.MoreCurrent); }
                Assert.False(string.IsNullOrWhiteSpace(b.Name));
                break;
            case Home.TrialChip:
                // Shown with a label when wide, as an icon (name in the tooltip) when narrow; it goes to Settings.
                Assert.True(m.TrialShown);
                Assert.Equal(width >= NavigationStateModel.LabelsBelow, m.TrialShowLabel);
                Assert.False(string.IsNullOrWhiteSpace(m.TrialText));
                Assert.Equal(AppPage.Settings, page);
                break;
        }
    }

    [Fact]
    public void Every_old_pane_target_is_covered_by_the_walk()
    {
        var tags = OldTargets().Select(o => (string)o[1]).ToHashSet();
        Assert.Equal(new[] { "all-shortcuts", "automations", "folder", "gallery", "history", "new-folder", "pinned", "settings", "snippets", "trial-chip" }, tags.OrderBy(t => t).ToArray());
        // The old pane had one page enum entry per destination; the launchpad key is not a destination.
        var destinations = Enum.GetValues<AppPage>().Where(p => p != AppPage.Launchpad).ToHashSet();
        var covered = OldTargets().Select(o => (AppPage)o[2]).ToHashSet();
        Assert.Subset(covered, destinations);
    }

    private static string MainWindowSource()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, "src", "AutomationPortal.App", "MainWindow.xaml.cs"));
    }

    [Theory]
    [InlineData("page:library", AppPage.Library)]
    [InlineData("page:pinned", AppPage.Pinned)]
    [InlineData("page:snippets", AppPage.Snippets)]
    [InlineData("page:gallery", AppPage.Gallery)]
    [InlineData("page:automations", AppPage.Automations)]
    [InlineData("page:history", AppPage.History)]
    public void Each_palette_page_entry_is_registered_and_opens_a_page_the_navigation_model_shows(string id, AppPage page)
    {
        var code = MainWindowSource();
        Assert.Contains($"Command(\"{id}\"", code);
        Assert.Matches(new Regex($@"case ""{Regex.Escape(id)}"": NavigateTo\(new NavTarget\(AppPage\.{page}\)\)"), code);
        var m = NavigationStateModel.Evaluate(new NavInput(page, null, Folders, 1280, null));
        Assert.True(m.HighlightedShelf is not null || m.Buttons.Any(b => b.Current), id);
    }

    [Fact]
    public void Palette_new_folder_and_folder_entries_are_registered_and_routed()
    {
        var code = MainWindowSource();
        Assert.Contains("Command(\"new-folder\"", code);
        Assert.Contains("case \"new-folder\": _ = CreateFolderAsync()", code);
        Assert.Contains("Command(\"folder:\" + f.Id", code);
        Assert.Contains("k.StartsWith(\"folder:\"", code);
        // Settings has no page: palette command, but the strip button and Ctrl+, reach it.
        var m = NavigationStateModel.Evaluate(new NavInput(AppPage.Settings, null, Folders, 1280, null));
        Assert.Single(m.Buttons, b => b.Current && b.Page == AppPage.Settings);
    }

    [Fact]
    public void The_four_shelf_chips_the_folder_row_and_the_new_folder_button_exist_with_automation_ids()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!, "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml"));
        foreach (var name in new[] { "PinnedShelf", "AllShelf", "SnippetsShelf", "GalleryShelf", "FolderChips" })
            Assert.Contains($"x:Name=\"{name}\"", xaml);
        var code = File.ReadAllText(Path.Combine(dir!, "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml.cs"));
        Assert.Contains("\"NewFolderChip\"", code);
        Assert.Contains("\"FolderChip_\" + c.Id", code);   // set in CreateFolderChip, which BuildFolderChips calls for every chip
    }
}
