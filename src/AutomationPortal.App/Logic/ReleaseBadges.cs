namespace AutomationPortal.App.Logic;

/// <summary>
/// Decides whether a "New" tag is still shown on a feature. A tag shows in the release that introduced the feature
/// and in the one after it, then goes away on its own. Pass the version string the feature shipped in.
/// </summary>
public static class ReleaseBadges
{
    public static bool IsNew(Version current, string introduced)
    {
        if (!Version.TryParse(introduced, out var from)) return false;
        var until = new Version(from.Major, from.Minor, Math.Max(0, from.Build) + 2);   // exclusive
        var cur = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        return cur >= from && cur < until;
    }

    /// <summary>The running app's version, as Major.Minor.Build.</summary>
    public static Version Running()
    {
        var v = typeof(ReleaseBadges).Assembly.GetName().Version ?? new Version(1, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }
}
