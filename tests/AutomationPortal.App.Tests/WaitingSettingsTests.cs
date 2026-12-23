using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class WaitingSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_waiting_change_writes_no_new_file_after_the_data_was_removed_and_is_saved_again_once_that_is_undone()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RoamingRoot);
        File.WriteAllText(paths.SettingsFile, "{\"settingsVersion\":1}");
        JsonSettingsStore store;
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store = new JsonSettingsStore(paths);
            store.Update(s => s.HideStartHere = true);
            Assert.False(WaitingSettings.Save(store, dataRemoved: false));
        }
        File.Delete(paths.SettingsFile);   // what the removal does with it

        Assert.True(WaitingSettings.Save(store, dataRemoved: true));
        Assert.Empty(Directory.GetFiles(paths.RoamingRoot));

        Assert.True(WaitingSettings.Save(store, dataRemoved: false));
        Assert.True(new JsonSettingsStore(paths).Current.HideStartHere);
    }
}
