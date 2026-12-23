using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>An app-ui.json that can't be opened or is damaged never stops the start and is never lost.</summary>
public sealed class LocalUiSettingsFileTests : IDisposable
{
    private const string Good = "{\"lastPage\":\"History\",\"playRunSounds\":true}";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string UiFile => Path.Combine(Paths.RoamingRoot, "app-ui.json");

    public LocalUiSettingsFileTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private void AssertKeptAndUsedAgain(LocalUiSettings ui)
    {
        Assert.Equal(Good, File.ReadAllText(UiFile));
        ui.Update(d => d.FirstRunOfferShown = true);
        var next = new LocalUiSettings(Paths).Current;
        Assert.Equal("History", next.LastPage);
        Assert.True(next.PlayRunSounds);
        Assert.True(next.FirstRunOfferShown);
    }

    [Fact]
    public void A_locked_file_is_not_written_until_it_can_be_read()
    {
        File.WriteAllText(UiFile, Good);
        LocalUiSettings ui;
        // Replacing the file would be possible, reading it is not.
        using (new FileStream(UiFile, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            ui = new LocalUiSettings(Paths);
            ui.Update(d => d.LastPage = "Gallery");
            Assert.Equal("Gallery", ui.Current.LastPage);
        }
        AssertKeptAndUsedAgain(ui);
    }

    [Fact]
    public void A_file_without_read_access_does_not_stop_the_start_and_is_not_written()
    {
        File.WriteAllText(UiFile, Good);
        var file = new FileInfo(UiFile);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        var access = file.GetAccessControl();
        access.AddAccessRule(deny);
        file.SetAccessControl(access);
        LocalUiSettings ui;
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(UiFile));
            ui = new LocalUiSettings(Paths);
            ui.Update(d => d.LastPage = "Gallery");
        }
        finally
        {
            access.RemoveAccessRule(deny);
            file.SetAccessControl(access);
        }
        AssertKeptAndUsedAgain(ui);
    }

    [Fact]
    public void A_damaged_file_is_copied_before_the_first_write()
    {
        const string damaged = "{\"lastPage\":\"Hist";
        File.WriteAllText(UiFile, damaged);
        var ui = new LocalUiSettings(Paths);
        ui.Update(d => d.LastPage = "Gallery");
        ui.Update(d => d.PlayRunSounds = true);
        Assert.Equal(damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "app-ui.json.corrupt-*"))));
        var next = new LocalUiSettings(Paths).Current;
        Assert.Equal("Gallery", next.LastPage);
        Assert.True(next.PlayRunSounds);
    }
}
