using System.IO;
using AutomationPortal.App.Logic;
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
}
