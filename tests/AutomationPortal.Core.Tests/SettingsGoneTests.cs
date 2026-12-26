using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>settings.json that couldn't be opened, or was fine, and then is gone, damaged or from a newer version while the app runs.</summary>
public sealed class SettingsGoneTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string SettingsFile => Paths.SettingsFile;
    private const string Good = "{\"libraryFolder\":\"X:\\\\MyLibrary\",\"crashReportsChoice\":true,\"settingsVersion\":1}";
    private const string Damaged = "{\"homeCity\":\"Zzy";

    public SettingsGoneTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private JsonSettingsStore StartedLocked(Action<string, string, bool>? write = null, Func<string, byte[], bool>? keepCopy = null, Action<AppSettings>? whileLocked = null)
    {
        File.WriteAllText(SettingsFile, Good);
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var store = new JsonSettingsStore(Paths, _ => { }, null, keepCopy, write);
            if (whileLocked is not null) store.Update(whileLocked);
            return store;
        }
    }

    [Fact]
    public void Settings_that_were_locked_and_then_gone_do_not_make_the_next_start_a_first_one()
    {
        var store = StartedLocked();
        File.Delete(SettingsFile);

        Assert.True(store.SaveWaiting());   // the try every ten seconds, without any change by the person
        Assert.True(store.NextStartFindsSettings());

        var next = new JsonSettingsStore(Paths).Current;
        Assert.NotEqual(SettingsLoadProblem.None, next.LibraryUnknown);   // the library is asked about
        Assert.True(next.CrashChoiceLost);
        Assert.False(next.SendCrashReports);
    }

    [Fact]
    public void While_that_cannot_be_saved_the_app_does_not_restart_by_itself()
    {
        var full = true;
        var store = StartedLocked((path, text, _) => { if (full) throw new IOException("disk full"); File.WriteAllText(path, text); });
        File.Delete(SettingsFile);
        Assert.False(store.SaveWaiting());
        Assert.False(store.NextStartFindsSettings());
        full = false;
        Assert.True(store.NextStartFindsSettings());
        Assert.NotEqual(SettingsLoadProblem.None, new JsonSettingsStore(Paths).Current.LibraryUnknown);
    }

    [Fact]
    public void The_line_in_settings_is_true_once_the_settings_in_use_stay()
    {
        var store = StartedLocked(whileLocked: s => { s.LibraryFolder = _root; s.LibraryUnknown = SettingsLoadProblem.None; });   // the person's choice
        Assert.Equal(SettingsFileNotice.CantOpen, store.Current.FileNotice);
        File.WriteAllText(SettingsFile, Damaged);

        Assert.True(store.SaveWaiting());
        Assert.Equal(_root, store.Current.LibraryFolder);
        Assert.Equal(SettingsFileNotice.Defaults, store.Current.FileNotice);   // it can be opened, and is saved again
        Assert.Equal(_root, new JsonSettingsStore(Paths).Current.LibraryFolder);
    }

    [Fact]
    public void The_line_in_settings_says_that_nothing_is_saved_when_the_damaged_file_could_not_be_copied()
    {
        var store = StartedLocked(keepCopy: (_, _) => false, whileLocked: s => { s.LibraryFolder = _root; s.LibraryUnknown = SettingsLoadProblem.None; });
        File.WriteAllText(SettingsFile, Damaged);

        Assert.False(store.SaveWaiting());
        Assert.Equal(SettingsFileNotice.NotSaved, store.Current.FileNotice);
        Assert.Equal(Damaged, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void A_newer_versions_file_that_comes_while_the_app_runs_has_a_message()
    {
        File.WriteAllText(SettingsFile, Good);
        var store = new JsonSettingsStore(Paths);
        string? told = null;
        store.Changed += (_, _) => told = store.NewerVersionMessage;
        Assert.Null(store.NewerVersionMessage);

        File.WriteAllText(SettingsFile, "{\"settingsVersion\":999}");
        store.Update(s => s.HideStartHere = true);

        Assert.Contains("settings.json", told);
        Assert.Contains("newer version", told);
        Assert.Equal(@"X:\MyLibrary", store.Current.LibraryFolder);   // what was in use stays
        Assert.Equal("{\"settingsVersion\":999}", File.ReadAllText(SettingsFile));
    }
}
