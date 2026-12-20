using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Pages;

namespace AutomationPortal.App.Logic;

/// <summary>The pages that have an icon button in the title bar strip (the shelves and folders live on the launchpad).</summary>
public enum NavDestination { Automations, History, Settings }

/// <summary>How the title bar strip fits the window: icon and label, icon only, or only Settings plus a "More" flyout.</summary>
public enum NavStripLayout { Labels, IconsOnly, Overflow }

/// <summary>Whether the user has any folders. Each state has one honest hint and one primary action (New folder).</summary>
public enum NavFoldersState { Empty, Populated }

public sealed record NavFolder(Guid Id, string Name, string Icon);

public sealed record NavInput(
    AppPage Current,
    Guid? CurrentFolderId,
    IReadOnlyList<NavFolder> Folders,
    double WindowWidth,
    int? TrialDaysLeft);

/// <summary>One icon button of the title bar strip. <see cref="InOverflow"/> means it lives in the "More" flyout instead of the strip.</summary>
public sealed record NavButton(
    NavDestination Destination,
    AppPage Page,
    string Name,
    string Tip,
    string Accelerator,
    string Icon,
    bool Shown,
    bool InOverflow,
    bool ShowLabel,
    bool Current);

public sealed record NavFolderChip(Guid Id, string Name, string Icon, bool Current);

public sealed record NavigationModel(
    NavStripLayout Layout,
    IReadOnlyList<NavButton> Buttons,
    bool MoreShown,
    bool MoreCurrent,
    bool TrialShown,
    bool TrialShowLabel,
    string TrialText,
    NavFoldersState FoldersState,
    IReadOnlyList<NavFolderChip> Chips,
    bool NewFolderShowLabel,
    string NewFolderTip,
    LaunchpadShelf? HighlightedShelf,
    double SearchWidth,
    bool SearchShown);

/// <summary>
/// The navigation state model that replaces the left pane: which title bar buttons show and where, which one marks the current page, what the
/// folder chip row on the launchpad holds when there are no folders and when there are, and which shelf is lit. The model decides; the window
/// and the launchpad only draw it.
/// </summary>
public static class NavigationStateModel
{
    /// <summary>Below this width the strip shows icons only; the labels are in the tooltips.</summary>
    public const double LabelsBelow = 1100;
    /// <summary>Below this width only Settings stays in the strip; Automations and Run History move into the "More" flyout.</summary>
    public const double OverflowBelow = 600;
    /// <summary>Below this width the ask bar gives way to Ctrl+K and Ctrl+F opening the command palette.</summary>
    public const double SearchHiddenBelow = 520;

    public static NavigationModel Evaluate(NavInput i)
    {
        var width = i.WindowWidth;
        var layout = width <= 0 || width >= LabelsBelow ? NavStripLayout.Labels
            : width >= OverflowBelow ? NavStripLayout.IconsOnly
            : NavStripLayout.Overflow;
        var overflow = layout == NavStripLayout.Overflow;
        var labels = layout == NavStripLayout.Labels;

        NavButton Button(NavDestination d, AppPage page, string name, string tipKey, string accel, string icon, bool canOverflow) =>
            new(d, page, Strings.Get(name), Strings.Get(tipKey), accel, icon, Shown: !(overflow && canOverflow), InOverflow: overflow && canOverflow, ShowLabel: labels, Current: i.Current == page);

        var buttons = new List<NavButton>
        {
            Button(NavDestination.Automations, AppPage.Automations, "AutomationsPage_Automations", "MainWindow_Automations_Tip", "Ctrl+5", "FlashAuto24", canOverflow: true),
            Button(NavDestination.History, AppPage.History, "MainWindow_RunHistory", "MainWindow_RunHistory_Tip", "Ctrl+6", "History24", canOverflow: true),
            Button(NavDestination.Settings, AppPage.Settings, "SettingsPage_Settings", "MainWindow_Settings_Tip", "Ctrl+,", "Settings24", canOverflow: false),
        };

        var trialShown = i.TrialDaysLeft is not null;
        var trialText = trialShown ? PlanText.TrialLine(i.TrialDaysLeft!.Value) : "";

        var folders = i.Folders;
        var inFolder = i.Current == AppPage.Folder;
        var chips = folders.Select(f => new NavFolderChip(f.Id, f.Name, f.Icon, inFolder && f.Id == i.CurrentFolderId)).ToList();
        var foldersState = folders.Count == 0 ? NavFoldersState.Empty : NavFoldersState.Populated;

        // The shelf that is lit: none while a folder is open (the folder chip is lit instead).
        LaunchpadShelf? shelf = i.Current switch
        {
            AppPage.Folder => null,
            AppPage.Library or AppPage.Pinned or AppPage.Snippets or AppPage.Gallery => Pages.LaunchpadPage.ShelfOf(i.Current),
            _ => null,
        };

        return new NavigationModel(
            layout,
            buttons,
            MoreShown: overflow,
            MoreCurrent: overflow && buttons.Any(b => b.InOverflow && b.Current),
            TrialShown: trialShown,
            TrialShowLabel: trialShown && labels,
            TrialText: trialText,
            foldersState,
            chips,
            NewFolderShowLabel: foldersState == NavFoldersState.Empty,
            NewFolderTip: Strings.Get(foldersState == NavFoldersState.Empty ? "Nav_NoFolders_Tip" : "MainWindow_NewFolder_Tip"),
            shelf,
            SearchWidth(width, layout, trialShown),
            SearchShown: width <= 0 || width >= SearchHiddenBelow);
    }

    /// <summary>The ask bar's width: what is left of the title bar after the app icon and title, the Actions button, the strip and the caption buttons.</summary>
    public static double SearchWidth(double windowWidth, NavStripLayout layout, bool trialShown)
    {
        if (windowWidth <= 0) return 380;
        var strip = layout switch { NavStripLayout.Labels => 360, NavStripLayout.IconsOnly => 150, _ => 90 };
        if (trialShown && layout == NavStripLayout.Labels) strip += 170;
        else if (trialShown) strip += 40;
        return Math.Clamp(windowWidth - 330 - strip, 120, 380);
    }
}
