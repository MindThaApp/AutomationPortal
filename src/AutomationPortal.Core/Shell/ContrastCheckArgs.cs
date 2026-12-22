namespace AutomationPortal.Core.Shell;

/// <summary>
/// Validates contrast-check command-line switches: they require an isolated <c>--data-root</c> and are ignored on protocol-link launches.
/// </summary>
public static class ContrastCheckArgs
{
    public static bool IsAllowed(IReadOnlyList<string> args, string? dataRoot) =>
        !LaunchArguments.IsLinkLaunch(args) && !string.IsNullOrWhiteSpace(dataRoot);

    public static bool HasContrastCheck(IReadOnlyList<string> args, string? dataRoot) =>
        IsAllowed(args, dataRoot) && args.Any(a => a.Equals("--contrast-check", StringComparison.OrdinalIgnoreCase));

    public static string? WindowsTheme(IReadOnlyList<string> args, string? dataRoot)
    {
        if (!IsAllowed(args, dataRoot)) return null;
        foreach (var a in args)
        {
            if (a.StartsWith("--windows-theme=", StringComparison.OrdinalIgnoreCase))
                return a[16..].Equals("dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
        }
        return null;
    }
}
