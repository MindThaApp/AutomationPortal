using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>A settings.json saved by a newer build is never written back by this one: the class here would drop the fields it doesn't know.</summary>
public sealed class SettingsNewerVersionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-newer-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    private static string NewerJson(int version) =>
        "{\n  \"settingsVersion\": " + version + ",\n  \"theme\": \"Dark\",\n  \"quickRunHotkey\": \"Ctrl+Alt+Q\",\n  \"someFutureFeature\": { \"kept\": true }\n}";

    private byte[] Write(string json)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, json);
        return File.ReadAllBytes(Paths.SettingsFile);
    }

    private string[] Backups() => Directory.GetFiles(Paths.RoamingRoot, "settings.json.newer-*").OrderBy(f => f, StringComparer.Ordinal).ToArray();

    [Fact]
    public void A_newer_version_file_is_never_written_back_and_defaults_are_used()
    {
        var original = Write(NewerJson(AppSettings.CurrentVersion + 1));
        var store = new JsonSettingsStore(Paths);

        Assert.Equal(SettingsLoadProblem.NewerVersion, store.LoadProblem);
        Assert.NotNull(store.LoadError);
        Assert.Contains("newer version", store.LoadError);
        Assert.Equal(ThemeSetting.System, store.Current.Theme);   // defaults, not the file's Dark

        // Several saves in a row: the change lives in memory for the session, the file stays byte for byte.
        store.Update(s => s.QuickRunHotkey = "Ctrl+Shift+K");
        store.Update(s => s.Theme = ThemeSetting.Light);
        Assert.Equal("Ctrl+Shift+K", store.Current.QuickRunHotkey);
        Assert.Equal(ThemeSetting.Light, store.Current.Theme);
        Assert.Equal(original, File.ReadAllBytes(Paths.SettingsFile));
    }

    [Fact]
    public void A_copy_with_a_unique_name_is_made_once_per_session_and_never_over_an_older_copy()
    {
        var original = Write(NewerJson(AppSettings.CurrentVersion + 3));
        var first = new JsonSettingsStore(Paths);
        first.Update(s => s.Density = Density.Compact);
        first.Update(s => s.Density = Density.Comfortable);
        var afterFirst = Backups();
        Assert.Single(afterFirst);
        Assert.Equal(original, File.ReadAllBytes(afterFirst[0]));
        Assert.Equal(afterFirst[0], first.NewerVersionBackup);

        // A second start (even within the same second) keeps the first copy and adds its own under another name.
        var second = new JsonSettingsStore(Paths);
        var all = Backups();
        Assert.Equal(2, all.Length);
        Assert.Equal(2, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, f => Assert.Equal(original, File.ReadAllBytes(f)));
        Assert.Equal(original, File.ReadAllBytes(Paths.SettingsFile));
        Assert.NotNull(second.NewerVersionBackup);
    }

    [Fact]
    public void An_equal_version_file_loads_and_saves_as_before()
    {
        Write(NewerJson(AppSettings.CurrentVersion));
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, store.LoadProblem);
        Assert.Null(store.LoadError);
        Assert.Equal(ThemeSetting.Dark, store.Current.Theme);
        store.Update(s => s.Density = Density.Compact);
        Assert.Contains("\"density\": \"compact\"", File.ReadAllText(Paths.SettingsFile));
        Assert.Empty(Backups());
    }

    [Fact]
    public void An_older_version_file_is_migrated_and_saved_as_before()
    {
        Write("{ \"settingsVersion\": 0, \"quickRunHotkey\": \"Ctrl+Alt+Space\" }");
        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, store.LoadProblem);
        Assert.Equal(AppSettings.DefaultQuickRunHotkey, store.Current.QuickRunHotkey);
        Assert.Contains("\"settingsVersion\": " + AppSettings.CurrentVersion, File.ReadAllText(Paths.SettingsFile));
        Assert.Empty(Backups());
    }
}
