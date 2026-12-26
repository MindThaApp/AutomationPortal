using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using Xunit;

namespace AutomationPortal.App.Tests;

public class LibraryPageStateModelTests
{
    [Fact]
    public void Start_here_is_only_shown_when_its_Add_button_works()
    {
        var ready = new LibraryPageInput(AppPage.Library, null, 3, 3, 0, 0, CanAddMoreShortcuts: true, ShortcutCap: 10, RecentlyDeletedCount: 0, HideStartHere: false);
        Assert.True(LibraryPageStateModel.Evaluate(ready) is { ShowStartHere: true, CanCreateShortcut: true });
        Assert.False(LibraryPageStateModel.Evaluate(ready with { CanAddMoreShortcuts = false }).ShowStartHere);
        Assert.False(LibraryPageStateModel.Evaluate(ready with { ReadOnlyReason = "why" }).ShowStartHere);
        Assert.False(LibraryPageStateModel.Evaluate(ready with { LibraryMissing = true, ReadOnlyReason = "why" }).ShowStartHere);
    }

    [Fact]
    public void Search_with_no_matches_shows_empty_state_and_clear_search_primary()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: "backup",
            TotalLibraryCount: 5,
            ShownCount: 0,
            TextMatchCount: 0,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.SearchNoMatches, model.State);
        Assert.Equal(LibraryPrimaryAction.ClearSearch, model.PrimaryAction);
        Assert.True(model.ShowClearSearch);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowTileList);
        Assert.False(model.ShowNewShortcutTile);
        Assert.False(model.ShowStartHere);
        Assert.False(model.ShowUpgradeButton);
        Assert.True(model.CanCreateShortcut);
        Assert.Null(model.CreateDisabledTooltip);
        Assert.Contains("backup", model.StatusLine);
    }

    [Fact]
    public void Search_with_matches_and_related_items_shows_tiles_and_clear_search()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: "pdf",
            TotalLibraryCount: 8,
            ShownCount: 3,
            TextMatchCount: 1,
            RelatedMatchCount: 2,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 1,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.SearchResults, model.State);
        Assert.Equal(LibraryPrimaryAction.ClearSearch, model.PrimaryAction);
        Assert.True(model.ShowClearSearch);
        Assert.True(model.ShowTileList);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.ShowNewShortcutTile);
        Assert.False(model.ShowStartHere);
        Assert.True(model.ShowRecentlyDeleted);
        Assert.Contains("1", model.RecentlyDeletedLabel);
        Assert.Contains("pdf", model.StatusLine);
        Assert.Contains("2", model.StatusLine);
    }

    [Fact]
    public void Pinned_empty_shows_show_all_shortcuts_primary()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Pinned,
            SearchQuery: null,
            TotalLibraryCount: 4,
            ShownCount: 0,
            TextMatchCount: 0,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.PinnedEmpty, model.State);
        Assert.Equal(LibraryPrimaryAction.ShowAllShortcuts, model.PrimaryAction);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowTileList);
        Assert.False(model.ShowClearSearch);
        Assert.False(model.ShowStartHere);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void Folder_empty_with_cap_reached_shows_upgrade_primary_and_disables_create()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Folder,
            SearchQuery: null,
            TotalLibraryCount: 10,
            ShownCount: 0,
            TextMatchCount: 0,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: false,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.FolderEmpty, model.State);
        Assert.Equal(LibraryPrimaryAction.UpgradePlan, model.PrimaryAction);
        Assert.True(model.ShowEmptyState);
        Assert.True(model.ShowUpgradeButton);
        Assert.False(model.CanCreateShortcut);
        Assert.False(string.IsNullOrWhiteSpace(model.CreateDisabledTooltip));
        Assert.Contains("10", model.StatusLine);
    }

    [Fact]
    public void Library_empty_shows_browse_gallery_primary()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: "   ",
            TotalLibraryCount: 0,
            ShownCount: 0,
            TextMatchCount: 0,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.LibraryEmpty, model.State);
        Assert.Equal(LibraryPrimaryAction.BrowseGallery, model.PrimaryAction);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowTileList);
        Assert.False(model.ShowClearSearch);
        Assert.True(model.CanCreateShortcut);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void Shortcut_cap_reached_shows_upgrade_primary_and_hides_new_tile_and_start_here()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: null,
            TotalLibraryCount: 10,
            ShownCount: 10,
            TextMatchCount: 10,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: false,
            ShortcutCap: 10,
            RecentlyDeletedCount: 2,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.ShortcutCapReached, model.State);
        Assert.Equal(LibraryPrimaryAction.UpgradePlan, model.PrimaryAction);
        Assert.True(model.ShowUpgradeButton);
        Assert.True(model.ShowTileList);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.CanCreateShortcut);
        Assert.False(model.ShowNewShortcutTile);
        Assert.False(model.ShowStartHere);
        Assert.False(string.IsNullOrWhiteSpace(model.CreateDisabledTooltip));
        Assert.False(string.IsNullOrWhiteSpace(model.UpgradeButtonLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.UpgradeButtonTooltip));
        Assert.Contains("10", model.StatusLine);
    }

    [Fact]
    public void Shortcut_cap_reached_without_numeric_cap_uses_generic_status()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: null,
            TotalLibraryCount: 5,
            ShownCount: 5,
            TextMatchCount: 5,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: false,
            ShortcutCap: null,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.ShortcutCapReached, model.State);
        Assert.Equal(LibraryPrimaryAction.UpgradePlan, model.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void Ready_library_enables_create_and_shows_new_tile_and_start_here()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Library,
            SearchQuery: null,
            TotalLibraryCount: 3,
            ShownCount: 3,
            TextMatchCount: 3,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.Ready, model.State);
        Assert.Equal(LibraryPrimaryAction.NewShortcut, model.PrimaryAction);
        Assert.True(model.CanCreateShortcut);
        Assert.Null(model.CreateDisabledTooltip);
        Assert.False(model.ShowUpgradeButton);
        Assert.True(model.ShowTileList);
        Assert.True(model.ShowNewShortcutTile);
        Assert.True(model.ShowStartHere);
        Assert.False(model.ShowEmptyState);
        Assert.Contains("3", model.StatusLine);
    }

    [Fact]
    public void Ready_pinned_page_hides_new_tile_and_start_here()
    {
        var model = LibraryPageStateModel.Evaluate(new LibraryPageInput(
            Page: AppPage.Pinned,
            SearchQuery: null,
            TotalLibraryCount: 3,
            ShownCount: 1,
            TextMatchCount: 1,
            RelatedMatchCount: 0,
            CanAddMoreShortcuts: true,
            ShortcutCap: 10,
            RecentlyDeletedCount: 0,
            HideStartHere: false));

        Assert.Equal(LibraryPageState.Ready, model.State);
        Assert.False(model.ShowNewShortcutTile);
        Assert.False(model.ShowStartHere);
        Assert.Contains("1", model.StatusLine);
    }

    [Fact]
    public void Every_state_has_a_distinct_honest_status_line()
    {
        var statuses = new[]
        {
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Library, "foo", 5, 0, 0, 0, true, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Library, "foo", 5, 2, 2, 0, true, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Pinned, null, 5, 0, 0, 0, true, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Folder, null, 5, 0, 0, 0, true, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Library, null, 0, 0, 0, 0, true, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Library, null, 10, 10, 10, 0, false, 10, 0, false)).StatusLine,
            LibraryPageStateModel.Evaluate(new LibraryPageInput(AppPage.Library, null, 4, 4, 4, 0, true, 10, 0, false)).StatusLine
        };

        Assert.All(statuses, s => Assert.False(string.IsNullOrWhiteSpace(s)));
        Assert.Equal(statuses.Length, statuses.Distinct(StringComparer.Ordinal).Count());
    }
}
