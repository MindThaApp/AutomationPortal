using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class PlainCauseTests
{
    [Theory]
    [InlineData(0x80070070, true)]
    [InlineData(0x80070027, true)]
    [InlineData(0x80070020, false)]
    public void Only_a_full_disk_is_called_a_full_disk(uint code, bool full)
    {
        var text = PlainCause.SampleFiles(new IOException("reason", unchecked((int)code)));
        Assert.Equal(full, text == Strings.Get("AutomationsPage_CouldntMakeSampleFiles"));
        Assert.Equal(!full, text.Contains("reason"));
    }

    [Fact]
    public void A_refused_folder_is_about_permissions() =>
        Assert.Equal(Strings.Get("AutomationsPage_SampleFilesDenied"), PlainCause.SampleFiles(new UnauthorizedAccessException()));

    [Fact]
    public void Each_location_problem_has_its_own_text()
    {
        Assert.Equal(Strings.Get("SettingsPage_WindowsIsntLettingAutomation"), PlainCause.Location(new UnauthorizedAccessException()));
        Assert.Equal(Strings.Get("SettingsPage_LocationTimeout"), PlainCause.Location(new TimeoutException()));
        Assert.Equal(Strings.Get("SettingsPage_LocationTimeout"), PlainCause.Location(new IOException("x", unchecked((int)0x800705B4))));
        Assert.Contains("no sensor", PlainCause.Location(new InvalidOperationException("no sensor")));
    }

    [Fact]
    public void Dropped_files_names_cause_without_raw_exception_text()
    {
        Assert.Equal(Strings.Get("DropRun_FailedDiskFull"), PlainCause.DroppedFiles(new IOException("raw disk", unchecked((int)0x80070070))));
        Assert.Equal(Strings.Get("DropRun_FailedDiskFull"), PlainCause.DroppedFiles(new IOException("raw disk", unchecked((int)0x80070027))));
        Assert.Equal(Strings.Get("DropRun_FailedDenied"), PlainCause.DroppedFiles(new UnauthorizedAccessException("raw denied")));
        Assert.Equal(Strings.Get("DropRun_FailedInUse"), PlainCause.DroppedFiles(new IOException("raw lock", unchecked((int)0x80070020))));
        Assert.Equal(Strings.Get("DropRun_FailedInUse"), PlainCause.DroppedFiles(new IOException("raw lock", unchecked((int)0x80070021))));
        Assert.Equal(Strings.Get("DropRun_FailedMissing"), PlainCause.DroppedFiles(new FileNotFoundException("raw missing")));
        Assert.Equal(Strings.Get("DropRun_FailedMissing"), PlainCause.DroppedFiles(new DirectoryNotFoundException("raw missing")));
        var unexpected = PlainCause.DroppedFiles(new InvalidOperationException("secret-stack-detail"));
        Assert.Equal(Strings.Get("DropRun_FailedUnexpected"), unexpected);
        Assert.DoesNotContain("secret-stack-detail", unexpected);
    }

    [Fact]
    public void Desktop_shortcut_names_cause_without_raw_exception_text()
    {
        Assert.Equal(Strings.Get("LibraryPage_AddToDesktopDiskFull"), PlainCause.DesktopShortcut(new IOException("raw disk", unchecked((int)0x80070070))));
        Assert.Equal(Strings.Get("LibraryPage_AddToDesktopDenied"), PlainCause.DesktopShortcut(new UnauthorizedAccessException("raw denied")));
        Assert.Equal(Strings.Get("LibraryPage_AddToDesktopInUse"), PlainCause.DesktopShortcut(new IOException("raw lock", unchecked((int)0x80070020))));
        var unexpected = PlainCause.DesktopShortcut(new InvalidOperationException("raw-com-error"));
        Assert.Equal(Strings.Get("LibraryPage_AddToDesktopUnexpected"), unexpected);
        Assert.DoesNotContain("raw-com-error", unexpected);
    }

    [Fact]
    public void Delete_shortcut_unwraps_library_exception_without_raw_text()
    {
        Assert.Equal(Strings.Get("LibraryPage_DeleteDiskFull"), PlainCause.DeleteShortcut(new LibraryException("raw", new IOException("raw", unchecked((int)0x80070070)))));
        Assert.Equal(Strings.Get("LibraryPage_DeleteDenied"), PlainCause.DeleteShortcut(new LibraryException("raw", new UnauthorizedAccessException("raw"))));
        Assert.Equal(Strings.Get("LibraryPage_DeleteInUse"), PlainCause.DeleteShortcut(new LibraryException("raw", new IOException("raw", unchecked((int)0x80070020)))));
        var unexpected = PlainCause.DeleteShortcut(new LibraryException("raw-internal-path"));
        Assert.Equal(Strings.Get("LibraryPage_DeleteUnexpected"), unexpected);
        Assert.DoesNotContain("raw-internal-path", unexpected);
    }
}
