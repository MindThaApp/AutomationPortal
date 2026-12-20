namespace AutomationPortal.Core;

/// <summary>
/// Where the app keeps its data, as chosen at start-up.
/// <see cref="ExplicitRoot"/> is a throwaway root given with <c>--data-root</c> or AUTOMATIONPORTAL_DATA_ROOT (tests, demos: a developer run).
/// <see cref="PortableRoot"/> is <c>&lt;exe folder&gt;\Data</c> when the portable marker file sits beside the exe (a normal, real session
/// that keeps all of its own data next to the exe). At most one of the two is set; an explicit root always wins.
/// </summary>
public sealed record DataLocation(string? ExplicitRoot, string? PortableRoot)
{
    public bool IsCustomDataRoot => ExplicitRoot is not null;
    public bool IsPortable => PortableRoot is not null;
}

/// <summary>
/// Portable layout: an empty file named <see cref="MarkerFileName"/> next to the exe makes the app keep everything in
/// <c>Data</c> beside it (<c>Data\Roaming</c>, <c>Data\Local</c>), and never read, copy from or write to the profile's
/// %APPDATA% / %LOCALAPPDATA% folders. The Microsoft Store package ignores the marker.
/// </summary>
public static class PortableMode
{
    public const string MarkerFileName = "AutomationPortal.portable";
    public const string DataFolderName = "Data";

    /// <summary>Pure decision. <paramref name="fileExists"/> is injected so tests need no disk.</summary>
    public static DataLocation Resolve(string? explicitRoot, string baseDirectory, bool isPackaged, Func<string, bool>? fileExists = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot)) return new DataLocation(explicitRoot, null);
        if (isPackaged || string.IsNullOrWhiteSpace(baseDirectory)) return new DataLocation(null, null);
        fileExists ??= File.Exists;
        try
        {
            var dir = Path.GetFullPath(baseDirectory);
            return fileExists(Path.Combine(dir, MarkerFileName))
                ? new DataLocation(null, Path.Combine(dir, DataFolderName))
                : new DataLocation(null, null);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return new DataLocation(null, null);
        }
    }

    /// <summary>The decision for this process: the real base directory and package state. A portable root is created when missing.</summary>
    public static DataLocation Current(string? explicitRoot)
    {
        var location = Resolve(explicitRoot, AppContext.BaseDirectory, PackageIdentity.IsPackaged);
        if (location.PortableRoot is { } root)
        {
            try { Directory.CreateDirectory(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return location;
    }

    private static DataLocation? _marker;

    /// <summary>The marker-only decision for this process (no explicit root), computed once.</summary>
    internal static DataLocation MarkerOnly => _marker ??= Current(null);
}
