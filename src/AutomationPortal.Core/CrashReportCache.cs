using System.Globalization;
using CrashPrivacy;

namespace AutomationPortal.Core;

/// <summary>
/// The folder in which the crash-report library keeps reports it could not send yet. Its name carries the version of the cleaning
/// rules: a report from an older build was cleaned with older rules, so its folder is removed instead of sent.
/// </summary>
public static class CrashReportCache
{
    private const string Parent = "CrashReports";
    // The name up to version 1 of the rules.
    private const string FirstName = "Outbox";

    public static string Folder(string dataRoot) => Path.Combine(dataRoot, Parent, NameOf(CrashReportRedactor.Version));

    /// <summary>Removes the cache folders of older rules. Only their exact names, inside this app's own data folder.</summary>
    public static void RemoveOlder(string dataRoot)
    {
        for (var version = 1; version < CrashReportRedactor.Version; version++) Remove(dataRoot, NameOf(version));
    }

    /// <summary>For when reporting is off: nothing that waits to be sent is kept.</summary>
    public static void RemoveAll(string dataRoot)
    {
        RemoveOlder(dataRoot);
        Remove(dataRoot, NameOf(CrashReportRedactor.Version));
    }

    private static string NameOf(int version) => version == 1 ? FirstName : $"{FirstName}-{version.ToString(CultureInfo.InvariantCulture)}";

    private static void Remove(string dataRoot, string name)
    {
        try
        {
            var parent = new DirectoryInfo(Path.Combine(dataRoot, Parent));
            var folder = new DirectoryInfo(Path.Combine(parent.FullName, name));
            // A link leads out of the data folder: what is behind it is not this app's.
            if (!parent.Exists || !folder.Exists || IsLink(parent) || IsLink(folder)) return;
            folder.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        static bool IsLink(DirectoryInfo d) => (d.Attributes & FileAttributes.ReparsePoint) != 0;
    }
}
