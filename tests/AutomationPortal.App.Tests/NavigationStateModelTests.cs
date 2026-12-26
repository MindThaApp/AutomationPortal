using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The navigation that replaced the left pane: title bar strip, folder chips and which page or shelf is marked.</summary>
public class NavigationStateModelTests
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Photos = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static NavFolder[] TwoFolders() => [new(Work, "Work", "Briefcase24"), new(Photos, "Photos", "Image24")];

    private static NavInput Input(AppPage page = AppPage.Library, double width = 1280, NavFolder[]? folders = null, Guid? folderId = null, int? trial = null) =>
        new(page, folderId, folders ?? [], width, trial);

    private static NavButton Btn(NavigationModel m, NavDestination d) => m.Buttons.Single(b => b.Destination == d);

    [Theory]
    [InlineData(1280, NavStripLayout.Labels)]
    [InlineData(1100, NavStripLayout.Labels)]
    [InlineData(1099, NavStripLayout.IconsOnly)]
    [InlineData(860, NavStripLayout.IconsOnly)]
    [InlineData(600, NavStripLayout.IconsOnly)]
    [InlineData(599, NavStripLayout.Overflow)]
    [InlineData(460, NavStripLayout.Overflow)]
    [InlineData(0, NavStripLayout.Labels)]
    public void Strip_layout_follows_the_window_width(double width, NavStripLayout layout) =>
        Assert.Equal(layout, NavigationStateModel.Evaluate(Input(width: width)).Layout);

    [Fact]
    public void Wide_window_shows_all_three_buttons_with_labels_and_no_more_flyout()
    {
        var m = NavigationStateModel.Evaluate(Input(width: 1280));
        Assert.All(m.Buttons, b => { Assert.True(b.Shown); Assert.False(b.InOverflow); Assert.True(b.ShowLabel); });
        Assert.False(m.MoreShown);
    }

    [Fact]
    public void Narrow_window_keeps_every_button_reachable_as_icons_only()
    {
        var m = NavigationStateModel.Evaluate(Input(width: 860));
        Assert.All(m.Buttons, b => { Assert.True(b.Shown); Assert.False(b.ShowLabel); });
        Assert.False(m.MoreShown);
    }

    [Fact]
    public void Very_narrow_window_moves_Automations_and_History_into_More_and_keeps_Settings_in_the_strip()
    {
        var m = NavigationStateModel.Evaluate(Input(width: 480));
        Assert.True(m.MoreShown);
        Assert.True(Btn(m, NavDestination.Settings).Shown);
        foreach (var d in new[] { NavDestination.Automations, NavDestination.History })
        {
            Assert.False(Btn(m, d).Shown);
            Assert.True(Btn(m, d).InOverflow);
        }
        // Nothing is unreachable: every destination is either in the strip or in the flyout.
        Assert.All(m.Buttons, b => Assert.True(b.Shown || b.InOverflow));
    }

    [Theory]
    [InlineData(AppPage.Automations, NavDestination.Automations)]
    [InlineData(AppPage.History, NavDestination.History)]
    [InlineData(AppPage.Settings, NavDestination.Settings)]
    public void Only_the_current_page_button_is_marked(AppPage page, NavDestination marked)
    {
        var m = NavigationStateModel.Evaluate(Input(page));
        Assert.Equal(marked, m.Buttons.Single(b => b.Current).Destination);
        Assert.False(m.MoreCurrent);
    }

    [Theory]
    [InlineData(AppPage.Library)]
    [InlineData(AppPage.Pinned)]
    [InlineData(AppPage.Snippets)]
    [InlineData(AppPage.Gallery)]
    [InlineData(AppPage.Folder)]
    public void On_the_launchpad_no_strip_button_is_marked(AppPage page) =>
        Assert.DoesNotContain(NavigationStateModel.Evaluate(Input(page)).Buttons, b => b.Current);

    [Fact]
    public void More_is_marked_when_the_current_page_is_inside_it()
    {
        Assert.True(NavigationStateModel.Evaluate(Input(AppPage.History, width: 480)).MoreCurrent);
        Assert.True(NavigationStateModel.Evaluate(Input(AppPage.Automations, width: 480)).MoreCurrent);
        Assert.False(NavigationStateModel.Evaluate(Input(AppPage.Settings, width: 480)).MoreCurrent);
        Assert.False(NavigationStateModel.Evaluate(Input(AppPage.Library, width: 480)).MoreCurrent);
    }

    [Fact]
    public void Every_button_has_a_name_a_tip_and_the_shortcut_the_old_pane_item_had()
    {
        var m = NavigationStateModel.Evaluate(Input());
        Assert.All(m.Buttons, b =>
        {
            Assert.False(string.IsNullOrWhiteSpace(b.Name));
            Assert.False(string.IsNullOrWhiteSpace(b.Tip));
            Assert.Contains(b.Accelerator, b.Tip);
        });
        Assert.Equal("Ctrl+5", Btn(m, NavDestination.Automations).Accelerator);
        Assert.Equal("Ctrl+6", Btn(m, NavDestination.History).Accelerator);
        Assert.Equal("Ctrl+,", Btn(m, NavDestination.Settings).Accelerator);
    }

    [Fact]
    public void Folder_row_with_no_folders_offers_one_labelled_New_folder_action_and_its_own_hint()
    {
        var m = NavigationStateModel.Evaluate(Input());
        Assert.Equal(NavFoldersState.Empty, m.FoldersState);
        Assert.Empty(m.Chips);
        Assert.True(m.NewFolderShowLabel);
        Assert.Equal(AutomationPortal.App.Strings.Get("Nav_NoFolders_Tip"), m.NewFolderTip);
    }

    [Fact]
    public void Folder_row_with_folders_lists_them_in_order_and_keeps_New_folder_as_an_icon_with_its_own_tip()
    {
        var m = NavigationStateModel.Evaluate(Input(folders: TwoFolders()));
        Assert.Equal(NavFoldersState.Populated, m.FoldersState);
        Assert.Equal(["Work", "Photos"], m.Chips.Select(c => c.Name).ToArray());
        Assert.False(m.NewFolderShowLabel);
        Assert.Equal(AutomationPortal.App.Strings.Get("MainWindow_NewFolder_Tip"), m.NewFolderTip);
        Assert.NotEqual(AutomationPortal.App.Strings.Get("Nav_NoFolders_Tip"), m.NewFolderTip);
    }

    [Fact]
    public void The_open_folder_is_the_only_chip_marked_and_no_shelf_is_lit()
    {
        var m = NavigationStateModel.Evaluate(Input(AppPage.Folder, folders: TwoFolders(), folderId: Photos));
        Assert.Equal(Photos, m.Chips.Single(c => c.Current).Id);
        Assert.Null(m.HighlightedShelf);
    }

    [Fact]
    public void A_folder_id_that_no_longer_exists_marks_no_chip()
    {
        var m = NavigationStateModel.Evaluate(Input(AppPage.Folder, folders: TwoFolders(), folderId: Guid.NewGuid()));
        Assert.DoesNotContain(m.Chips, c => c.Current);
    }

    [Fact]
    public void Chips_are_not_marked_outside_a_folder_even_when_a_folder_id_is_left_over()
    {
        var m = NavigationStateModel.Evaluate(Input(AppPage.Library, folders: TwoFolders(), folderId: Work));
        Assert.DoesNotContain(m.Chips, c => c.Current);
    }

    [Theory]
    [InlineData(AppPage.Pinned, LaunchpadShelf.Pinned)]
    [InlineData(AppPage.Library, LaunchpadShelf.All)]
    [InlineData(AppPage.Snippets, LaunchpadShelf.Snippets)]
    [InlineData(AppPage.Gallery, LaunchpadShelf.Gallery)]
    public void The_lit_shelf_is_the_current_one(AppPage page, LaunchpadShelf shelf) =>
        Assert.Equal(shelf, NavigationStateModel.Evaluate(Input(page)).HighlightedShelf);

    [Theory]
    [InlineData(AppPage.Automations)]
    [InlineData(AppPage.History)]
    [InlineData(AppPage.Settings)]
    public void On_a_strip_page_no_shelf_is_lit(AppPage page) =>
        Assert.Null(NavigationStateModel.Evaluate(Input(page)).HighlightedShelf);

    [Fact]
    public void Trial_chip_shows_only_while_a_trial_runs_and_loses_its_label_when_narrow()
    {
        Assert.False(NavigationStateModel.Evaluate(Input()).TrialShown);
        var wide = NavigationStateModel.Evaluate(Input(trial: 3));
        Assert.True(wide.TrialShown);
        Assert.True(wide.TrialShowLabel);
        Assert.False(string.IsNullOrWhiteSpace(wide.TrialText));
        var narrow = NavigationStateModel.Evaluate(Input(width: 860, trial: 3));
        Assert.True(narrow.TrialShown);
        Assert.False(narrow.TrialShowLabel);
    }

    [Theory]
    [InlineData(1280, NavStripLayout.Labels, false)]
    [InlineData(860, NavStripLayout.IconsOnly, false)]
    [InlineData(560, NavStripLayout.IconsOnly, true)]
    [InlineData(1100, NavStripLayout.Labels, true)]
    public void Ask_bar_width_stays_within_its_limits_and_leaves_room_for_the_strip(double width, NavStripLayout layout, bool trial)
    {
        var w = NavigationStateModel.SearchWidth(width, layout, trial);
        Assert.InRange(w, 120, 380);
    }

    [Fact]
    public void Ask_bar_hides_below_the_minimum_and_shows_from_it()
    {
        Assert.False(NavigationStateModel.Evaluate(Input(width: 480)).SearchShown);
        Assert.True(NavigationStateModel.Evaluate(Input(width: 520)).SearchShown);
        Assert.True(NavigationStateModel.Evaluate(Input(width: 860)).SearchShown);
    }

    // ---- the pane is gone and nothing it did is lost (source contracts) ----------------------------

    private static string App(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!, "src", "AutomationPortal.App", .. parts]));
    }

    [Fact]
    public void Main_window_has_no_navigation_pane_and_keeps_the_strip_buttons_with_automation_ids()
    {
        var xaml = App("MainWindow.xaml");
        Assert.DoesNotContain("NavigationView", xaml);
        foreach (var id in new[] { "NavAutomationsButton", "NavHistoryButton", "NavSettingsButton", "NavMoreButton", "NavTrialChip", "NavStrip" })
            Assert.Contains($"AutomationProperties.AutomationId=\"{id}\"", xaml);
        var code = App("MainWindow.xaml.cs");
        Assert.DoesNotContain("NavigationViewItem", code);
        Assert.DoesNotContain("PaneDisplayMode", code);
    }

    [Fact]
    public void Keyboard_shortcuts_for_every_old_pane_page_still_route()
    {
        var code = App("MainWindow.xaml.cs");
        Assert.Contains("Key.OemComma", code);
        Assert.Contains("TargetForDigit", code);
        Assert.Contains("new NavTarget(n == 5 ? AppPage.Automations : AppPage.History)", code);
        Assert.Contains("LaunchpadStateModel.ShelfForDigit(n)", code);
    }

    [Fact]
    public void Folder_create_rename_icon_and_delete_are_still_wired_and_delete_only_removes_the_folder_record()
    {
        var code = App("MainWindow.xaml.cs");
        foreach (var m in new[] { "CreateFolderAsync", "RenameFolderAsync", "ChangeFolderIconAsync", "DeleteFolderAsync", "BuildFolderMenu" })
            Assert.Contains(m, code);
        Assert.Contains("_host.Library.DeleteFolder(id)", code);
        Assert.Contains("They move back to All Shortcuts.", code);
        Assert.DoesNotContain("File.Delete", code);
        Assert.DoesNotContain("Directory.Delete", code);

        var page = App("Pages", "LaunchpadPage.xaml.cs");
        Assert.Contains("BuildFolderMenu(folder)", page);
        Assert.Contains("MoveToFolder(sid, folderId)", page);
        Assert.Contains("PinShortcut(sid)", page);
        Assert.Contains("CreateFolderAsync()", page);
        Assert.Contains("NavTarget(AppPage.Folder, folderId)", page);
    }

    [Fact]
    public void New_navigation_strings_exist_in_every_locale()
    {
        var keys = new[] { "Nav_Strip_Name", "Nav_More", "Nav_More_Tip", "Nav_Folders_Name", "Nav_NoFolders_Tip", "Nav_Current" };
        var files = new[] { "", ".ar", ".de", ".es", ".fr", ".hi", ".id", ".it", ".ja", ".ko", ".nl", ".pl", ".pt-BR", ".ru", ".sv", ".th", ".tr", ".vi", ".zh-Hans", ".zh-Hant" };
        Assert.Equal(20, files.Length);
        foreach (var f in files)
        {
            var text = App($"Strings{f}.resx");
            foreach (var k in keys) Assert.Contains($"<data name=\"{k}\"", text);
        }
    }
}
