using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Turns an error into the sentence that names its cause. A cause is named only when the error says so for certain.</summary>
public static class PlainCause
{
    private static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 0x70 or 0x27;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    public static string SampleFiles(Exception ex) =>
        IsDiskFull(ex) ? Strings.Get("AutomationsPage_CouldntMakeSampleFiles")
        : ex is UnauthorizedAccessException ? Strings.Get("AutomationsPage_SampleFilesDenied")
        : Strings.Format("AutomationsPage_SampleFilesFailed", ex.Message);

    public static string Location(Exception ex) =>
        ex is UnauthorizedAccessException ? Strings.Get("SettingsPage_WindowsIsntLettingAutomation")
        : ex is TimeoutException or OperationCanceledException || (uint)ex.HResult is 0x800705B4 or 0x80070102 ? Strings.Get("SettingsPage_LocationTimeout")
        : Strings.Format("SettingsPage_LocationFailed", ex.Message);
}
