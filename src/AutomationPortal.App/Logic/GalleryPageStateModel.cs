namespace AutomationPortal.App.Logic;

public enum GalleryPageState
{
    NoTemplatesAvailable,
    ShortcutCapReached,
    AllAdded,
    Ready,
    /// <summary>The library can't be changed or isn't there, so nothing can be added.</summary>
    CantAdd,
    /// <summary>The files are there but none of them could be read.</summary>
    Unreadable
}

public enum GalleryPrimaryAction
{
    None,
    CreateShortcut,
    UpgradePlan,
    OpenShortcuts,
    TryAgain
}

public sealed record GalleryPageInput(
    int TotalItems,
    int AddedCount,
    bool CanAddMoreShortcuts,
    int LibraryCount,
    int? ShortcutCap,
    string? ReadOnlyReason = null,
    IReadOnlyList<string>? ReadProblems = null);

public sealed record GalleryPageModel(
    GalleryPageState State,
    string StatusLine,
    GalleryPrimaryAction PrimaryAction,
    string PrimaryActionLabel,
    string PrimaryActionTooltip,
    bool ShowHeaderPrimaryAction,
    bool ShowSections,
    bool ShowEmptyState,
    bool CanAddFromGallery,
    string? AddDisabledTooltip,
    string ComingSoonTooltip,
    string? ReadProblemDetails = null);

/// <summary>
/// Explicit state model for <see cref="Pages.GalleryPage"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class GalleryPageStateModel
{
    /// <remarks><see cref="GalleryPageModel.AddDisabledTooltip"/> is null when adding works, also for a file the person opened while the Gallery itself is empty.</remarks>
    public static GalleryPageModel Evaluate(GalleryPageInput input)
    {
        var model = EvaluateReadable(input);
        var problems = input.ReadProblems ?? [];
        if (problems.Count > 0)
        {
            model = model with { ReadProblemDetails = string.Join("\n", problems) };
            model = model.ShowEmptyState
                ? model with
                {
                    State = GalleryPageState.Unreadable, StatusLine = Strings.Get("GalleryPage_State_Unread"), PrimaryAction = GalleryPrimaryAction.TryAgain,
                    PrimaryActionLabel = Strings.Get("LibraryPage_Missing_Retry"), PrimaryActionTooltip = Strings.Get("GalleryPage_TryAgain_Tip"),
                }
                : model with { StatusLine = model.StatusLine + " " + Strings.Get("GalleryPage_State_SomeUnread") };
        }
        if (input.ReadOnlyReason is not { } why) return model;
        model = model with { CanAddFromGallery = false, AddDisabledTooltip = why };
        return model.ShowEmptyState ? model
            : model with { State = GalleryPageState.CantAdd, StatusLine = why, PrimaryAction = GalleryPrimaryAction.None, PrimaryActionLabel = "", PrimaryActionTooltip = "", ShowHeaderPrimaryAction = false };
    }

    private static GalleryPageModel EvaluateReadable(GalleryPageInput input)
    {
        var total = Math.Max(0, input.TotalItems);
        var added = Math.Clamp(input.AddedCount, 0, total);
        var libraryCount = Math.Max(0, input.LibraryCount);
        var comingSoonTooltip = Strings.Get("GalleryPage_ComingSoon_Tip");

        if (total == 0)
        {
            return new GalleryPageModel(
                State: GalleryPageState.NoTemplatesAvailable,
                StatusLine: Strings.Get("GalleryPage_State_Empty"),
                PrimaryAction: GalleryPrimaryAction.CreateShortcut,
                PrimaryActionLabel: Strings.Get("GalleryPage_CreateAShortcut_Name"),
                PrimaryActionTooltip: Strings.Get("GalleryPage_CreateAShortcut_Tip"),
                ShowHeaderPrimaryAction: false,
                ShowSections: false,
                ShowEmptyState: true,
                CanAddFromGallery: false,
                AddDisabledTooltip: null,
                ComingSoonTooltip: comingSoonTooltip);
        }

        if (!input.CanAddMoreShortcuts)
        {
            var statusLine = input.ShortcutCap is { } cap && cap > 0
                ? Strings.Format("GalleryPage_State_CapReached", libraryCount, cap)
                : Strings.Get("GalleryPage_State_CapReachedGeneric");

            return new GalleryPageModel(
                State: GalleryPageState.ShortcutCapReached,
                StatusLine: statusLine,
                PrimaryAction: GalleryPrimaryAction.UpgradePlan,
                PrimaryActionLabel: Strings.Get("GalleryPage_UpgradePlan"),
                PrimaryActionTooltip: Strings.Get("GalleryPage_UpgradePlan_Tip"),
                ShowHeaderPrimaryAction: true,
                ShowSections: true,
                ShowEmptyState: false,
                CanAddFromGallery: false,
                AddDisabledTooltip: Strings.Get("GalleryPage_AddDisabledCap_Tip"),
                ComingSoonTooltip: comingSoonTooltip);
        }

        if (added >= total)
        {
            var statusLine = total == 1
                ? Strings.Get("GalleryPage_State_AllAddedOne")
                : Strings.Format("GalleryPage_State_AllAddedMany", total);

            return new GalleryPageModel(
                State: GalleryPageState.AllAdded,
                StatusLine: statusLine,
                PrimaryAction: GalleryPrimaryAction.OpenShortcuts,
                PrimaryActionLabel: Strings.Get("GalleryPage_OpenShortcuts"),
                PrimaryActionTooltip: Strings.Get("GalleryPage_OpenShortcuts_Tip"),
                ShowHeaderPrimaryAction: true,
                ShowSections: true,
                ShowEmptyState: false,
                CanAddFromGallery: true,
                AddDisabledTooltip: null,
                ComingSoonTooltip: comingSoonTooltip);
        }

        var readyStatus = added > 0
            ? Strings.Format("GalleryPage_State_ReadyWithAdded", total, added)
            : total == 1
                ? Strings.Get("GalleryPage_State_ReadyOne")
                : Strings.Format("GalleryPage_State_ReadyMany", total);

        return new GalleryPageModel(
            State: GalleryPageState.Ready,
            StatusLine: readyStatus,
            PrimaryAction: GalleryPrimaryAction.None,
            PrimaryActionLabel: "",
            PrimaryActionTooltip: "",
            ShowHeaderPrimaryAction: false,
            ShowSections: true,
            ShowEmptyState: false,
            CanAddFromGallery: true,
            AddDisabledTooltip: null,
            ComingSoonTooltip: comingSoonTooltip);
    }
}
