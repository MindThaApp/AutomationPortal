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
    private const string OptOutFileName = "opt-out";

    public static string Folder(string dataRoot) => Path.Combine(dataRoot, Parent, NameOf(CrashReportRedactor.Version));

    internal static string OptOutFile(string dataRoot) => Path.Combine(dataRoot, Parent, OptOutFileName);

    internal static bool IsOptedOut(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return false;
        try
        {
            var parent = new DirectoryInfo(Path.Combine(dataRoot, Parent));
            var file = new FileInfo(Path.Combine(parent.FullName, OptOutFileName));
            return parent.Exists && file.Exists && !IsLink(parent) && !IsLink(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Updates the local opt-out marker and returns whether the marker is written on disk.</summary>
    public static bool SetOptedOut(string dataRoot, bool optedOut)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return false;
        try
        {
            var parent = new DirectoryInfo(Path.Combine(dataRoot, Parent));
            var file = new FileInfo(Path.Combine(parent.FullName, OptOutFileName));
            if (optedOut)
            {
                if (parent.Exists && IsLink(parent)) return false;
                if (!parent.Exists) parent.Create();
                if (IsLink(parent) || (file.Exists && IsLink(file))) return false;
                if (!file.Exists) File.WriteAllText(file.FullName, "off\n");
                return true;
            }
            if (parent.Exists && file.Exists && !IsLink(parent) && !IsLink(file))
            {
                file.Delete();
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

    private static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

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
    }
}
