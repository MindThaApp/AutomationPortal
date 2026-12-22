using AutomationPortal.App.Pages;

namespace AutomationPortal.App.Logic;

public enum LibraryPageState
{
    SearchNoMatches,
    SearchResults,
    PinnedEmpty,
    FolderEmpty,
    LibraryEmpty,
    ShortcutCapReached,
    Ready,
    /// <summary>The library folder isn't where it should be, and nothing of it was loaded: the person says what to do.</summary>
    LibraryMissing,
    /// <summary>Shortcuts are shown but can't be saved right now (the folder went away while the app was running).</summary>
    CantSave
}

public enum LibraryPrimaryAction
{
    ClearSearch,
    ShowAllShortcuts,
    BrowseGallery,
    UpgradePlan,
    NewShortcut,
    LookAgain,
    None
}

public sealed record LibraryPageInput(
    AppPage Page,
    string? SearchQuery,
    int TotalLibraryCount,
    int ShownCount,
    int TextMatchCount,
    int RelatedMatchCount,
    bool CanAddMoreShortcuts,
    int? ShortcutCap,
    int RecentlyDeletedCount,
    bool HideStartHere,
    bool LibraryMissing = false,
    string? ReadOnlyReason = null);

public sealed record LibraryPageModel(
    LibraryPageState State,
    string StatusLine,
    LibraryPrimaryAction PrimaryAction,
    bool ShowClearSearch,
    bool ShowRecentlyDeleted,
    string RecentlyDeletedLabel,
    bool ShowUpgradeButton,
    string UpgradeButtonLabel,
    string UpgradeButtonTooltip,
    bool CanCreateShortcut,
    string? CreateDisabledTooltip,
    bool ShowTileList,
    bool ShowNewShortcutTile,
    bool ShowStartHere,
    bool ShowEmptyState);

/// <summary>
/// Explicit state model for <see cref="Pages.LibraryPage"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class LibraryPageStateModel
{
    public static LibraryPageModel Evaluate(LibraryPageInput input)
    {
        var model = EvaluateWritable(input);
        var why = input.ReadOnlyReason ?? Strings.Get("LibraryPage_Missing_Title");
        if (input.LibraryMissing && input.TotalLibraryCount <= 0)
            return model with
            {
                State = LibraryPageState.LibraryMissing, StatusLine = Strings.Get("LibraryPage_Missing_Title"), PrimaryAction = LibraryPrimaryAction.LookAgain,
                ShowClearSearch = false, ShowRecentlyDeleted = false, ShowUpgradeButton = false, CanCreateShortcut = false, CreateDisabledTooltip = why,
                ShowTileList = false, ShowNewShortcutTile = false, ShowStartHere = false, ShowEmptyState = true,
            };
        if (input.ReadOnlyReason is null) return model;
        return model with
        {
            State = model.ShowEmptyState ? model.State : LibraryPageState.CantSave, StatusLine = why, CanCreateShortcut = false, CreateDisabledTooltip = why,
            PrimaryAction = model.PrimaryAction == LibraryPrimaryAction.NewShortcut ? LibraryPrimaryAction.None : model.PrimaryAction, ShowNewShortcutTile = false, ShowStartHere = false,
        };
    }

    private static LibraryPageModel EvaluateWritable(LibraryPageInput input)
    {
        var query = input.SearchQuery?.Trim();
        var searching = !string.IsNullOrEmpty(query);
        var totalLibrary = Math.Max(0, input.TotalLibraryCount);
        var shown = Math.Max(0, input.ShownCount);
        var textMatches = Math.Max(0, input.TextMatchCount);
        var relatedMatches = Math.Max(0, input.RelatedMatchCount);
        var recentlyDeleted = Math.Max(0, input.RecentlyDeletedCount);
        var canCreate = input.CanAddMoreShortcuts;
        var createDisabledTooltip = canCreate ? null : Strings.Get("LibraryPage_NewShortcutDisabledCap_Tip");
        var showRecentlyDeleted = recentlyDeleted > 0;
        var recentlyDeletedLabel = Strings.Format("LibraryPage_RecentlyDeletedCount", recentlyDeleted);
        var upgradeLabel = Strings.Get("LibraryPage_UpgradePlan");
        var upgradeTooltip = Strings.Get("LibraryPage_UpgradePlan_Tip");

        if (searching)
        {
            if (shown == 0)
            {
                return new LibraryPageModel(
                    State: LibraryPageState.SearchNoMatches,
                    StatusLine: Strings.Format("LibraryPage_State_SearchNoMatches", query!),
                    PrimaryAction: LibraryPrimaryAction.ClearSearch,
                    ShowClearSearch: true,
                    ShowRecentlyDeleted: showRecentlyDeleted,
                    RecentlyDeletedLabel: recentlyDeletedLabel,
                    ShowUpgradeButton: false,
                    UpgradeButtonLabel: upgradeLabel,
                    UpgradeButtonTooltip: upgradeTooltip,
                    CanCreateShortcut: canCreate,
                    CreateDisabledTooltip: createDisabledTooltip,
                    ShowTileList: false,
                    ShowNewShortcutTile: false,
                    ShowStartHere: false,
                    ShowEmptyState: true);
            }

            var matchStatus = textMatches == 1
                ? Strings.Format("LibraryPage_State_SearchOne", query!)
                : Strings.Format("LibraryPage_State_SearchMany", textMatches, query!);
            if (relatedMatches > 0)
                matchStatus += ", " + Strings.Format("LibraryPage_RelatedByMeaning", relatedMatches);

            return new LibraryPageModel(
                State: LibraryPageState.SearchResults,
                StatusLine: matchStatus,
                PrimaryAction: LibraryPrimaryAction.ClearSearch,
                ShowClearSearch: true,
                ShowRecentlyDeleted: showRecentlyDeleted,
                RecentlyDeletedLabel: recentlyDeletedLabel,
                ShowUpgradeButton: !canCreate,
                UpgradeButtonLabel: upgradeLabel,
                UpgradeButtonTooltip: upgradeTooltip,
                CanCreateShortcut: canCreate,
                CreateDisabledTooltip: createDisabledTooltip,
                ShowTileList: true,
                ShowNewShortcutTile: false,
                ShowStartHere: false,
                ShowEmptyState: false);
        }

        if (shown == 0)
        {
            if (input.Page == AppPage.Pinned)
            {
                return new LibraryPageModel(
                    State: LibraryPageState.PinnedEmpty,
                    StatusLine: Strings.Get("LibraryPage_State_PinnedEmpty"),
                    PrimaryAction: LibraryPrimaryAction.ShowAllShortcuts,
                    ShowClearSearch: false,
                    ShowRecentlyDeleted: showRecentlyDeleted,
                    RecentlyDeletedLabel: recentlyDeletedLabel,
                    ShowUpgradeButton: !canCreate,
                    UpgradeButtonLabel: upgradeLabel,
                    UpgradeButtonTooltip: upgradeTooltip,
                    CanCreateShortcut: canCreate,
                    CreateDisabledTooltip: createDisabledTooltip,
                    ShowTileList: false,
                    ShowNewShortcutTile: false,
                    ShowStartHere: false,
                    ShowEmptyState: true);
            }

            if (input.Page == AppPage.Folder)
            {
                var capStatus = FormatCapStatus(totalLibrary, input.ShortcutCap);
                return new LibraryPageModel(
                    State: LibraryPageState.FolderEmpty,
                    StatusLine: canCreate ? Strings.Get("LibraryPage_State_FolderEmpty") : capStatus,
                    PrimaryAction: canCreate ? LibraryPrimaryAction.BrowseGallery : LibraryPrimaryAction.UpgradePlan,
                    ShowClearSearch: false,
                    ShowRecentlyDeleted: showRecentlyDeleted,
                    RecentlyDeletedLabel: recentlyDeletedLabel,
                    ShowUpgradeButton: !canCreate,
                    UpgradeButtonLabel: upgradeLabel,
                    UpgradeButtonTooltip: upgradeTooltip,
                    CanCreateShortcut: canCreate,
                    CreateDisabledTooltip: createDisabledTooltip,
                    ShowTileList: false,
                    ShowNewShortcutTile: false,
                    ShowStartHere: false,
                    ShowEmptyState: true);
            }

            return new LibraryPageModel(
                State: LibraryPageState.LibraryEmpty,
                StatusLine: Strings.Get("LibraryPage_State_LibraryEmpty"),
                PrimaryAction: LibraryPrimaryAction.BrowseGallery,
                ShowClearSearch: false,
                ShowRecentlyDeleted: showRecentlyDeleted,
                RecentlyDeletedLabel: recentlyDeletedLabel,
                ShowUpgradeButton: !canCreate,
                UpgradeButtonLabel: upgradeLabel,
                UpgradeButtonTooltip: upgradeTooltip,
                CanCreateShortcut: canCreate,
                CreateDisabledTooltip: createDisabledTooltip,
                ShowTileList: false,
                ShowNewShortcutTile: false,
                ShowStartHere: false,
                ShowEmptyState: true);
        }

        if (!canCreate)
        {
            return new LibraryPageModel(
                State: LibraryPageState.ShortcutCapReached,
                StatusLine: FormatCapStatus(totalLibrary, input.ShortcutCap),
                PrimaryAction: LibraryPrimaryAction.UpgradePlan,
                ShowClearSearch: false,
                ShowRecentlyDeleted: showRecentlyDeleted,
                RecentlyDeletedLabel: recentlyDeletedLabel,
                ShowUpgradeButton: true,
                UpgradeButtonLabel: upgradeLabel,
                UpgradeButtonTooltip: upgradeTooltip,
                CanCreateShortcut: false,
                CreateDisabledTooltip: createDisabledTooltip,
                ShowTileList: true,
                ShowNewShortcutTile: false,
                ShowStartHere: false,
                ShowEmptyState: false);
        }

        var readyStatus = shown == 1
            ? Strings.Get("LibraryPage_State_ReadyOne")
            : Strings.Format("LibraryPage_State_ReadyMany", shown);

        return new LibraryPageModel(
            State: LibraryPageState.Ready,
            StatusLine: readyStatus,
            PrimaryAction: LibraryPrimaryAction.NewShortcut,
            ShowClearSearch: false,
            ShowRecentlyDeleted: showRecentlyDeleted,
            RecentlyDeletedLabel: recentlyDeletedLabel,
            ShowUpgradeButton: false,
            UpgradeButtonLabel: upgradeLabel,
            UpgradeButtonTooltip: upgradeTooltip,
            CanCreateShortcut: true,
            CreateDisabledTooltip: null,
            ShowTileList: true,
            ShowNewShortcutTile: input.Page != AppPage.Pinned,
            ShowStartHere: input.Page == AppPage.Library && !input.HideStartHere && shown < 12,
            ShowEmptyState: false);
    }

    private static string FormatCapStatus(int totalLibrary, int? shortcutCap)
        => shortcutCap is { } cap && cap > 0
            ? Strings.Format("LibraryPage_State_CapReached", totalLibrary, cap)
            : Strings.Get("LibraryPage_State_CapReachedGeneric");
}
