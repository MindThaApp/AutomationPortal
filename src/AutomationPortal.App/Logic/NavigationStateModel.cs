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
    int? TrialDaysLeft,
    double LabelsWidth = 0);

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
    /// <summary>What the title bar holds besides the ask bar and the strip: app icon and title, the Actions button and the caption buttons.</summary>
    public const double TitleChrome = 330;
    /// <summary>The ask bar must keep at least this width for the strip to show labels; otherwise the strip shows icons only.</summary>
    public const double MinSearchWithLabels = 300;
    /// <summary>The ask bar's widest size.</summary>
    public const double MaxSearch = 380;
    /// <summary>The labelled strip's width when the caller did not measure it (the English labels, with rounding).</summary>
    public const double DefaultLabelsWidth = 360;
    /// <summary>The labelled "Pro trial" chip beside the strip; its icon-only form needs about 40.</summary>
    public const double TrialLabelWidth = 170;

    public static NavigationModel Evaluate(NavInput i)
    {
        var width = i.WindowWidth;
        var trialUp = i.TrialDaysLeft is not null;
        // Labels need the room the real labels take in this language (measured by the caller): German, Spanish and others need 430 to 480 px, not 360.
        var layout = width <= 0 ? NavStripLayout.Labels
            : width >= LabelsBelow && LabelsFit(width, i.LabelsWidth, trialUp) ? NavStripLayout.Labels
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
            SearchWidth(width, layout, trialShown, i.LabelsWidth),
            SearchShown: width <= 0 || width >= SearchHiddenBelow);
    }

    private static double LabelledStrip(double labelsWidth) => labelsWidth > 0 ? Math.Ceiling(labelsWidth) + 4 : DefaultLabelsWidth;   // 4 px of rounding

    /// <summary>True when the labelled strip (and the labelled trial chip, when it shows) leaves the ask bar at least <see cref="MinSearchWithLabels"/>.</summary>
    public static bool LabelsFit(double windowWidth, double labelsWidth, bool trialShown) =>
        windowWidth - TitleChrome - LabelledStrip(labelsWidth) - (trialShown ? TrialLabelWidth : 0) >= MinSearchWithLabels;

    /// <summary>The ask bar's width: what is left of the title bar after the app icon and title, the Actions button, the strip and the caption buttons.</summary>
    public static double SearchWidth(double windowWidth, NavStripLayout layout, bool trialShown, double labelsWidth = 0)
    {
        if (windowWidth <= 0) return MaxSearch;
        var strip = layout switch { NavStripLayout.Labels => LabelledStrip(labelsWidth), NavStripLayout.IconsOnly => 150, _ => 90 };
        if (trialShown && layout == NavStripLayout.Labels) strip += TrialLabelWidth;
        else if (trialShown) strip += 40;
        return Math.Clamp(windowWidth - TitleChrome - strip, 120, MaxSearch);
    }
}
