using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Choosing a library, in Settings or because the old one isn't where it was.</summary>
public sealed class LibraryChoiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private readonly AutomationPortalPaths _paths;
    private readonly JsonSettingsStore _store;

    public LibraryChoiceTests()
    {
        _paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(_paths.RoamingRoot);
        File.WriteAllText(_paths.SettingsFile, "{\"settingsVersion\":" + AppSettings.CurrentVersion + "}");
        _store = new JsonSettingsStore(_paths);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_pause_for_an_hour_does_not_start_the_automations_of_a_library_that_is_taken_over()
    {
        _store.Update(s => { s.AutomationsPaused = true; s.AutomationsPausedUntil = DateTimeOffset.Now.AddHours(1); s.LibraryUnknown = SettingsLoadProblem.Damaged; });
        Assert.Null(LibraryChoice.TakeOver(_store, Path.Combine(_root, "Old")));
        foreach (var s in new[] { _store.Current, new JsonSettingsStore(_paths).Current })
        {
            Assert.True(s.AutomationsPaused);
            Assert.Null(s.AutomationsPausedUntil);   // nothing resumes it by itself
            Assert.Equal(Path.Combine(_root, "Old"), s.LibraryFolder);
            Assert.Equal(SettingsLoadProblem.None, s.LibraryUnknown);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_choice_that_could_not_be_saved_does_not_come_true_later(bool takeOver)
    {
        var full = true;
        var store = new JsonSettingsStore(_paths, _ => { }, null, null, (path, text, _) => { if (full) throw new IOException("disk full"); File.WriteAllText(path, text); });
        var why = takeOver ? LibraryChoice.TakeOver(store, _root) : LibraryChoice.Use(store, _root);
        Assert.Contains("disk full", why);
        Assert.Null(store.Current.LibraryFolder);
        full = false;
        Assert.True(WaitingSettings.Save(store, dataRemoved: false));
        store.Update(s => s.HideStartHere = true);
        var next = new JsonSettingsStore(_paths).Current;
        Assert.Null(next.LibraryFolder);
        Assert.False(next.AutomationsPaused);
    }
}
