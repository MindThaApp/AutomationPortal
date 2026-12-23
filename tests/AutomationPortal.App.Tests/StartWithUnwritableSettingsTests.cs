using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The first start after an update while settings.json can be read but not written.</summary>
public sealed class StartWithUnwritableSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static readonly Version Updated = new(1, 0, 15, 0);
    private const string DiskFull = "There is not enough space on the disk.";

    private AutomationPortalPaths BeforeTheUpdate()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RoamingRoot);
        File.WriteAllText(paths.SettingsFile, "{\"homeCity\":\"Zzyzx\",\"welcomeShown\":true,\"whatsNewSeenVersion\":\"1.0.14.0\",\"settingsVersion\":" + AppSettings.CurrentVersion + "}");
        return paths;
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("disk full")]
    [InlineData("in use")]
    public void The_start_goes_on_the_change_waits_and_the_user_is_told_once(string why)
    {
        var paths = BeforeTheUpdate();
        var before = File.ReadAllText(paths.SettingsFile);
        var full = why == "disk full";
        var store = new JsonSettingsStore(paths, null, null, null, (path, text, backup) =>
        {
            if (full) throw new IOException(DiskFull, unchecked((int)0x80070070));
            StoreFile.WriteText(path, text, backup);
        });
        var told = new List<string>();
        var notes = new StartNotes(store, told.Add);
        if (why == "read-only") File.SetAttributes(paths.SettingsFile, FileAttributes.ReadOnly);
        var inUse = why == "in use" ? new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        try
        {
            var plan = notes.AfterUpdate(Updated, welcomeShowing: false, background: false, customDataRoot: false, _ => true);
            Assert.True(plan.Show);
            Assert.Equal("1.0.15.0", store.Current.WhatsNewSeenVersion);

            notes.Note(s => s.HideStartHere = true);   // a second one that can't be saved
            for (var i = 0; i < 3; i++) Assert.NotNull(WaitingSettings.TryAgain(store, dataRemoved: false, WaitingSettings.FirstWait));
            Assert.Equal(before, File.ReadAllText(paths.SettingsFile));
            Assert.Equal(Strings.Get("SettingsPage_File_CantSave"), Assert.Single(told));
        }
        finally
        {
            inUse?.Dispose();
            File.SetAttributes(paths.SettingsFile, FileAttributes.Normal);
        }

        full = false;
        Assert.Null(WaitingSettings.TryAgain(store, dataRemoved: false, WaitingSettings.FirstWait));
        Assert.Single(told);
        var next = new JsonSettingsStore(paths).Current;
        Assert.Equal("1.0.15.0", next.WhatsNewSeenVersion);
        Assert.True(next.HideStartHere);
        Assert.Equal("Zzyzx", next.HomeCity);
    }

    [Fact]
    public void Nothing_is_said_when_the_version_could_be_saved()
    {
        var paths = BeforeTheUpdate();
        var told = new List<string>();
        var plan = new StartNotes(new JsonSettingsStore(paths), told.Add).AfterUpdate(Updated, false, false, false, _ => true);
        Assert.True(plan.Show);
        Assert.Empty(told);
        Assert.Equal("1.0.15.0", new JsonSettingsStore(paths).Current.WhatsNewSeenVersion);
    }
}
