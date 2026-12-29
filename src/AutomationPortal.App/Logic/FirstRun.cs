using AutomationPortal.Actions.Windows.Apps;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>When the welcome appears, and which gallery shortcuts it offers.</summary>
public static class FirstRun
{
    /// <summary>
    /// Only on a normal first start: not started in the background, not with a throwaway data root (tests, demos),
    /// not when a developer window was asked for, and not for someone who already has shortcuts (an upgrade) or whose settings couldn't be read.
    /// </summary>
    public static bool ShouldShowWelcome(AppSettings settings, bool background, bool customDataRoot, bool showRequested, int shortcutCount) =>
        !settings.WelcomeShown && settings.LibraryUnknown == SettingsLoadProblem.None && !background && !customDataRoot && !showRequested && shortcutCount == 0;

    private static readonly string[] Preferred = { "weather-now", "quick-note", "good-morning", "unit-converter", "end-of-day", "copy-as-plain-text" };

    /// <summary>File names (without extension) that start ticked. Each one runs with no input.</summary>
    public static readonly IReadOnlyList<string> TickedByDefault = new[] { "weather-now", "quick-note", "good-morning" };

    public static bool IsTickedByDefault(string filePath) =>
        TickedByDefault.Contains(Path.GetFileNameWithoutExtension(filePath), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Which of the shown starters are recommended: the ticked-by-default ones that are in the list, topped up with the first ones shown
    /// when fewer than <paramref name="want"/> of them are.
    /// </summary>
    public static IReadOnlySet<int> RecommendedIndexes(IReadOnlyList<string> filePaths, int want = 3)
    {
        var picked = new SortedSet<int>();
        for (var i = 0; i < filePaths.Count; i++)
            if (IsTickedByDefault(filePaths[i])) picked.Add(i);
        for (var i = 0; i < filePaths.Count && picked.Count < want; i++) picked.Add(i);
        return picked;
    }

    /// <summary>Up to six starters from the gallery: the preferred ones first, then whatever else opens the first section.</summary>
    public static IReadOnlyList<T> PickStarters<T>(IReadOnlyList<(string FileName, T Item)> available, int max = 6)
    {
        var picked = new List<T>();
        foreach (var name in Preferred)
            foreach (var a in available)
                if (picked.Count < max && string.Equals(Path.GetFileNameWithoutExtension(a.FileName), name, StringComparison.OrdinalIgnoreCase)) picked.Add(a.Item);
        foreach (var a in available)
            if (picked.Count < max && !picked.Contains(a.Item)) picked.Add(a.Item);
        return picked;
    }
}

public enum SiblingStatus { NotInstalled, Installed, Running, ControlOff, ComingSoon, NotAnswering }

/// <summary>Status text and button rules for the "Connected apps" card.</summary>
public static class ConnectedApps
{
    public static SiblingStatus Map(bool released, bool installed, PpmLinkState? ppm)
    {
        if (!released) return SiblingStatus.ComingSoon;
        if (!installed) return SiblingStatus.NotInstalled;
        return ppm switch
        {
            PpmLinkState.Running => SiblingStatus.Running,
            PpmLinkState.LinksOff => SiblingStatus.ControlOff,
            PpmLinkState.NoAnswer => SiblingStatus.NotAnswering,
            _ => SiblingStatus.Installed,
        };
    }

    /// <summary>
    /// Desk Pal isn't in the Store yet and doesn't always register its link, so an answer on its control pipe counts most: running
    /// (or running with control off). Without one, a registered <c>deskpal:</c> link means installed; otherwise it shows as coming soon.
    /// </summary>
    public static SiblingStatus MapDeskPal(bool registered, DeskPalLinkState probe) => probe switch
    {
        DeskPalLinkState.Running => SiblingStatus.Running,
        DeskPalLinkState.ControlOff => SiblingStatus.ControlOff,
        DeskPalLinkState.NoAnswer => SiblingStatus.NotAnswering,
        _ => registered ? SiblingStatus.Installed : SiblingStatus.ComingSoon,
    };

    public static string StatusText(SiblingStatus s) => s switch
    {
        SiblingStatus.NotInstalled => "Not installed",
        SiblingStatus.Installed => "Installed",
        SiblingStatus.Running => "Running",
        SiblingStatus.ControlOff => "Control off",
        SiblingStatus.NotAnswering => Strings.Get("ConnectedApps_NotAnswering"),
        _ => "Coming soon",
    };

    public static string? FixText(SiblingStatus s, string app = "Power Plan Manager") => s != SiblingStatus.ControlOff ? null : app switch
    {
        "Desk Pal" => "Turn on \"Allow Automation Portal and other apps to control Desk Pal\" in Desk Pal Settings.",
        _ => "Turn on \"Allow links from other apps\" in Power Plan Manager.",
    };

    /// <summary>Evaluates a connected app row into one honest status line and one next-step action.</summary>
    public static PrerequisiteEvaluation Evaluate(SiblingStatus status, string appName, string blurb, bool hasStoreLink, bool hasOpen)
    {
        var prereq = status switch
        {
            SiblingStatus.NotInstalled => PrerequisiteStatus.NotInstalled,
            SiblingStatus.Installed or SiblingStatus.Running => PrerequisiteStatus.Ready,
            SiblingStatus.ControlOff => PrerequisiteStatus.ControlOff,
            SiblingStatus.NotAnswering => PrerequisiteStatus.NotAnswering,
            _ => PrerequisiteStatus.ComingSoon,
        };

        bool canOpen = hasOpen && !(status == SiblingStatus.ControlOff && string.Equals(appName, "Power Plan Manager", StringComparison.OrdinalIgnoreCase));
        var eval = PrerequisiteState.Evaluate(
            prereq,
            detail: blurb,
            fixDetail: FixText(status, appName),
            canInstall: hasStoreLink,
            canOpen: canOpen,
            canOpenSettings: canOpen,
            canRetry: status == SiblingStatus.NotAnswering && !hasOpen);

        var statusLine = PrerequisiteState.BuildStatusLine(prereq, StatusText(status), blurb, FixText(status, appName));
        return eval with { StatusLine = statusLine };
    }

    /// <summary>The Store page link, or null when the product id isn't known yet.</summary>
    public static string? StoreUri(string? productId) =>
        string.IsNullOrWhiteSpace(productId) ? null : "ms-windows-store://pdp/?productid=" + Uri.EscapeDataString(productId);
}
