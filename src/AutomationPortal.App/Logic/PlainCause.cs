using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Turns an error into the sentence that names its cause. A cause is named only when the error says so for certain.</summary>
public static class PlainCause
{
    private static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 0x70 or 0x27;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    private static bool IsFileInUse(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 0x20 or 0x21;   // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION

    private static Exception RootCause(Exception ex) => ex is LibraryException && ex.InnerException is not null ? ex.InnerException : ex;

    public static string SampleFiles(Exception ex) =>
        IsDiskFull(ex) ? Strings.Get("AutomationsPage_CouldntMakeSampleFiles")
        : ex is UnauthorizedAccessException ? Strings.Get("AutomationsPage_SampleFilesDenied")
        : Strings.Format("AutomationsPage_SampleFilesFailed", ex.Message);

    public static string Location(Exception ex) =>
        ex is UnauthorizedAccessException ? Strings.Get("SettingsPage_WindowsIsntLettingAutomation")
        : ex is TimeoutException or OperationCanceledException || (uint)ex.HResult is 0x800705B4 or 0x80070102 ? Strings.Get("SettingsPage_LocationTimeout")
        : Strings.Format("SettingsPage_LocationFailed", ex.Message);

    public static string DroppedFiles(Exception ex)
    {
        var root = RootCause(ex);
        return IsDiskFull(root) ? Strings.Get("DropRun_FailedDiskFull")
            : root is UnauthorizedAccessException ? Strings.Get("DropRun_FailedDenied")
            : IsFileInUse(root) ? Strings.Get("DropRun_FailedInUse")
            : root is FileNotFoundException or DirectoryNotFoundException ? Strings.Get("DropRun_FailedMissing")
            : Strings.Get("DropRun_FailedUnexpected");
    }

    public static string DesktopShortcut(Exception ex)
    {
        var root = RootCause(ex);
        return IsDiskFull(root) ? Strings.Get("LibraryPage_AddToDesktopDiskFull")
            : root is UnauthorizedAccessException ? Strings.Get("LibraryPage_AddToDesktopDenied")
            : IsFileInUse(root) ? Strings.Get("LibraryPage_AddToDesktopInUse")
            : Strings.Get("LibraryPage_AddToDesktopUnexpected");
    }

    public static string DeleteShortcut(Exception ex)
    {
        var root = RootCause(ex);
        return IsDiskFull(root) ? Strings.Get("LibraryPage_DeleteDiskFull")
            : root is UnauthorizedAccessException ? Strings.Get("LibraryPage_DeleteDenied")
            : IsFileInUse(root) ? Strings.Get("LibraryPage_DeleteInUse")
            : Strings.Get("LibraryPage_DeleteUnexpected");
    }
}
