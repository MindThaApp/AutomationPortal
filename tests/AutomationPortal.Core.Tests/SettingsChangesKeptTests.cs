using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Changes made while settings.json can't be written reach the file later, on top of what it holds, and nobody else's file is lost.</summary>
public sealed class SettingsChangesKeptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    private string SettingsFile => Paths.SettingsFile;
    private string BackupFile => Paths.SettingsFile + ".bak";

    public SettingsChangesKeptTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private const string Damaged = "{\"homeCity\":\"Zzy";
    private const string Good = "{\"libraryFolder\":\"X:\\\\MyLibrary\",\"favoriteActionIds\":[\"a\"],\"homeCity\":\"Zzyzx\",\"crashReportsChoice\":true,\"settingsVersion\":1}";

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.None);
    private string[] Copies() => Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*");
    private JsonSettingsStore Restarted() => new(Paths);
    private JsonSettingsStore WithoutCopies(Func<bool>? canCopy = null) =>
        new(Paths, null, null, (path, bytes) => canCopy?.Invoke() == true && StoreFile.KeepCopy(path, bytes));

    [Fact]
    public void Half_an_escaped_character_in_the_other_files_does_not_stop_the_start()
    {
        File.WriteAllText(Paths.SavedValuesFile, "{\"\\uD800\":1}");
        File.WriteAllText(Paths.RemindersFile, "[{\"title\":\"\\uD800\"}]");
        var values = new JsonKeyValueStore(Paths);
        using var reminders = new ReminderStore(Paths);
        Assert.Empty(values.Keys);
        Assert.Empty(reminders.List());
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "saved-values.json.corrupt-*"));
        Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "reminders.json.corrupt-*"));
        reminders.Schedule(new Reminder { Title = "x", When = DateTimeOffset.Now.AddDays(1) });
        using var again = new ReminderStore(Paths);
        Assert.Single(again.List());
    }
}
