using AutomationPortal.App.Pages;
using AutomationPortal.Core;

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
    UseThisLibrary,
    ChooseFolder,
    UpdateApp,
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
    string? ReadOnlyReason = null,
    LibraryFolderState FolderState = LibraryFolderState.NotFound,
    SettingsLoadProblem SettingsProblem = SettingsLoadProblem.None,
    string LibraryFolder = "",
    bool FolderHoldsLibrary = false,
    bool FolderHoldsOnlyLists = false,
    bool SettingsStuck = false);

/// <summary>What the page says and offers while there is no library to show: only what can help in that state.</summary>
public sealed record LibraryMissingModel(string Title, string Text, bool ShowRetry, string RetryTooltip, bool ShowUseThis, bool ShowChoose, bool ShowNew,
    bool ShowUseAnyway = false, bool ShowUpdate = false, bool ShowOpenSettings = false);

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
    bool ShowEmptyState)
{
    public LibraryMissingModel? Missing { get; init; }
}

/// <summary>
/// Explicit state model for <see cref="Pages.LibraryPage"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class LibraryPageStateModel
{
    public static LibraryPageModel Evaluate(LibraryPageInput input)
    {
        var model = EvaluateWritable(input);
        var why = AwayReason(input.ReadOnlyReason, true, input.FolderState)!;
        if (input.LibraryMissing && input.TotalLibraryCount <= 0)
        {
            var missing = EvaluateMissing(input, why);
            return model with
            {
                State = LibraryPageState.LibraryMissing, StatusLine = missing.Title, Missing = missing,
                PrimaryAction = missing.ShowUpdate ? LibraryPrimaryAction.UpdateApp : missing.ShowRetry ? LibraryPrimaryAction.LookAgain : missing.ShowUseThis ? LibraryPrimaryAction.UseThisLibrary : LibraryPrimaryAction.ChooseFolder,
                ShowClearSearch = false, ShowRecentlyDeleted = false, ShowUpgradeButton = false, CanCreateShortcut = false, CreateDisabledTooltip = why,
                ShowTileList = false, ShowNewShortcutTile = false, ShowStartHere = false, ShowEmptyState = true,
            };
        }
        if (input.ReadOnlyReason is null) return model;
        return model with
        {
            State = model.ShowEmptyState ? model.State : LibraryPageState.CantSave, StatusLine = why, CanCreateShortcut = false, CreateDisabledTooltip = why,
            PrimaryAction = model.PrimaryAction == LibraryPrimaryAction.NewShortcut ? LibraryPrimaryAction.None : model.PrimaryAction, ShowNewShortcutTile = false, ShowStartHere = false,
        };
    }

    /// <summary>
    /// Why a part of the library can't be shown or changed right now, or null when it can: what the library says about that part
    /// (<c>WhyReadOnly</c>), else, while the library folder is away, what is wrong with the folder. Every surface takes its line from here,
    /// so none of them says "nothing yet" when the app can't know.
    /// </summary>
    public static string? AwayReason(string? readOnlyReason, bool libraryMissing, LibraryFolderState folderState) =>
        readOnlyReason ?? (libraryMissing ? MissingTitle(folderState) : null);

    public static string MissingTitle(LibraryFolderState state) => Strings.Get(state == LibraryFolderState.NotFound ? "LibraryPage_Missing_Title" : "LibraryPage_NotReady_Title");

    private static LibraryMissingModel EvaluateMissing(LibraryPageInput input, string why)
    {
        var settings = input.FolderState == LibraryFolderState.SettingsUnreadable;
        // A damaged settings file was replaced, so a choice can be saved, and looking again can't help. In the other cases it is the other way round.
        var damaged = settings && input.SettingsProblem == SettingsLoadProblem.Damaged;
        var useThis = damaged && (input.FolderHoldsLibrary || input.FolderHoldsOnlyLists);
        // Settings of a newer version don't change by looking again.
        var newer = settings && input.SettingsProblem == SettingsLoadProblem.NewerVersion;
        var stuck = settings && !damaged && (newer || input.SettingsStuck);
        var text = input.FolderState == LibraryFolderState.NotFound ? Strings.Format("LibraryPage_Missing_Text", input.LibraryFolder)
            : useThis || !settings ? why + "\n\n" + input.LibraryFolder
            : stuck ? why + "\n\n" + Strings.Get("LibraryPage_NotReady_SettingsHelp") : why;
        return new(MissingTitle(input.FolderState), text, ShowRetry: !damaged && !newer, Strings.Get(settings ? "LibraryPage_NotReady_RetrySettings_Tip" : "LibraryPage_Missing_Retry_Tip"),
            ShowUseThis: useThis, ShowChoose: !settings || damaged, ShowNew: !settings || damaged,
            ShowUseAnyway: input.FolderState == LibraryFolderState.NotInFolder && input.FolderHoldsOnlyLists, ShowUpdate: newer, ShowOpenSettings: stuck);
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
