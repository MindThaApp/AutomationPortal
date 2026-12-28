using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>
/// Deterministic crash-recovery coverage across Core stores:
/// mid-write interruption, disk full, locked files, corrupt JSON, and empty/whitespace files.
/// </summary>
public sealed class CrashRecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "crash-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public CrashRecoveryTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static FileStream LockExclusive(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    private sealed class SmallData
    {
        public string? Name { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)' ', (byte)'\t', (byte)'\r', (byte)'\n' })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })] // UTF-8 BOM only
    public void Empty_or_whitespace_settings_without_backup_are_quarantined_and_disable_crash_reports(byte[] raw)
    {
        File.WriteAllBytes(Paths.SettingsFile, raw);
        var store = new JsonSettingsStore(Paths);

        Assert.Equal(SettingsLoadProblem.Damaged, store.LoadProblem);
        Assert.Equal(SettingsFileNotice.Defaults, store.Current.FileNotice);
        Assert.False(store.Current.SendCrashReports);
        var copy = Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*"));
        Assert.Equal(raw, File.ReadAllBytes(copy));

        store.Update(s => s.Theme = ThemeSetting.Dark);
        var next = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, next.LoadProblem);
        Assert.Equal(ThemeSetting.Dark, next.Current.Theme);
        Assert.False(next.Current.SendCrashReports);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)' ', (byte)'\n', (byte)' ' })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
    public void Empty_or_whitespace_settings_with_backup_restore_backup_and_keep_both_copies(byte[] raw)
    {
        const string good = "{\"settingsVersion\":1,\"homeCity\":\"SampleCity\",\"crashReportsChoice\":true}";
        File.WriteAllText(Paths.SettingsFile + ".bak", good);
        File.WriteAllBytes(Paths.SettingsFile, raw);

        var store = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, store.LoadProblem);
        Assert.Equal(SettingsFileNotice.DamagedFromBackup, store.Current.FileNotice);
        Assert.Equal("SampleCity", store.Current.HomeCity);
        Assert.False(store.Current.SendCrashReports);
        Assert.Equal(raw, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.corrupt-*"))));
        Assert.Equal(good, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "settings.json.before-damage-*"))));
        Assert.Equal(good, File.ReadAllText(Paths.SettingsFile + ".bak"));
    }

    [Fact]
    public void Settings_mid_write_failure_leaves_previous_file_and_no_temp_file_and_recovers_later()
    {
        const string original = "{\"settingsVersion\":1,\"homeCity\":\"Before\",\"theme\":\"Light\"}";
        File.WriteAllText(Paths.SettingsFile, original);

        var failWrite = true;
        var store = new JsonSettingsStore(Paths, null, null, null, (path, text, backup) =>
        {
            if (failWrite)
                AtomicFile.Write(path, s =>
                {
                    s.Write("{\"partial\":"u8);
                    throw new IOException("Simulated disk full mid-write");
                });
            else StoreFile.WriteText(path, text, backup);
        });

        var failed = 0;
        store.SaveFailed += () => failed++;
        Assert.Throws<IOException>(() => store.Update(s => s.HomeCity = "After"));
        Assert.Equal(1, failed);
        Assert.Equal(original, File.ReadAllText(Paths.SettingsFile));
        Assert.Empty(Directory.GetFiles(Paths.RoamingRoot, "settings.json.*.tmp"));

        failWrite = false;
        Assert.True(store.SaveWaiting());
        var reloaded = new JsonSettingsStore(Paths).Current;
        Assert.Equal("After", reloaded.HomeCity);
        Assert.Equal(ThemeSetting.Light, reloaded.Theme);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("{ \"name\": \"\\uD800\" }")]
    public void GuardedJsonFile_quarantines_empty_or_corrupt_file_and_preserves_backup(string damaged)
    {
        var path = Path.Combine(_root, "small.json");
        var file = new GuardedJsonFile<SmallData>(path);
        file.Update(d => d.Name = "good");
        var goodBytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path + ".bak", goodBytes);
        File.WriteAllText(path, damaged);

        file.Update(d => d.Name = "fresh");

        Assert.Equal(damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "small.json.corrupt-*"))));
        Assert.Equal(goodBytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_root, "small.json.before-damage-*"))));
        Assert.Equal(goodBytes, File.ReadAllBytes(path + ".bak"));
        Assert.Equal("fresh", new GuardedJsonFile<SmallData>(path).Read().Name);
    }

    [Fact]
    public void GuardedJsonFile_refuses_update_when_locked_and_leaves_original_bytes()
    {
        var path = Path.Combine(_root, "small.json");
        var file = new GuardedJsonFile<SmallData>(path);
        file.Update(d => d.Name = "kept");
        var original = File.ReadAllBytes(path);

        using (LockExclusive(path))
        {
            var called = false;
            Assert.Throws<LibraryException>(() => file.Update(d => { called = true; d.Name = "lost"; }));
            Assert.False(called);
            Assert.NotNull(file.LoadError);
        }

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal("kept", new GuardedJsonFile<SmallData>(path).Read().Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Empty_or_whitespace_key_value_store_is_quarantined_without_clobbering_backup(string empty)
    {
        var initial = new JsonKeyValueStore(Paths);
        initial.Set("counter", ContentValue.Number(42));
        var good = File.ReadAllBytes(Paths.SavedValuesFile);
        File.WriteAllBytes(Paths.SavedValuesFile + ".bak", good);
        File.WriteAllText(Paths.SavedValuesFile, empty);

        var store = new JsonKeyValueStore(Paths);
        Assert.Null(store.Get("counter"));
        Assert.Equal(empty, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "saved-values.json.corrupt-*"))));
        Assert.Equal(good, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "saved-values.json.before-damage-*"))));
        Assert.Equal(good, File.ReadAllBytes(Paths.SavedValuesFile + ".bak"));

        store.Set("counter", ContentValue.Number(1));
        Assert.Equal(good, File.ReadAllBytes(Paths.SavedValuesFile + ".bak"));
        Assert.Equal(1, new JsonKeyValueStore(Paths).Get("counter")?.AsNumber());
    }

    [Fact]
    public void Locked_key_value_store_throws_and_recovers_once_unlocked()
    {
        var store = new JsonKeyValueStore(Paths);
        store.Set("k", ContentValue.Text("v"));
        var original = File.ReadAllBytes(Paths.SavedValuesFile);

        using (LockExclusive(Paths.SavedValuesFile))
        {
            Assert.Throws<LibraryException>(() => store.Get("k"));
            Assert.Throws<LibraryException>(() => store.Set("k", ContentValue.Text("other")));
        }

        Assert.Equal(original, File.ReadAllBytes(Paths.SavedValuesFile));
        Assert.Equal("v", store.Get("k")?.AsText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n ")]
    public void Empty_or_whitespace_reminders_file_is_quarantined_without_clobbering_backup(string empty)
    {
        using (var first = new ReminderStore(Paths))
            first.Schedule(new Reminder { Title = "Saved", When = DateTimeOffset.Now.AddDays(2) });
        var good = File.ReadAllBytes(Paths.RemindersFile);
        File.WriteAllBytes(Paths.RemindersFile + ".bak", good);
        File.WriteAllText(Paths.RemindersFile, empty);

        using var store = new ReminderStore(Paths);
        Assert.Empty(store.List());
        Assert.Equal(empty, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "reminders.json.corrupt-*"))));
        Assert.Equal(good, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.RoamingRoot, "reminders.json.before-damage-*"))));

        store.Schedule(new Reminder { Title = "New", When = DateTimeOffset.Now.AddDays(3) });
        Assert.Equal(good, File.ReadAllBytes(Paths.RemindersFile + ".bak"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    public void Empty_or_whitespace_library_list_file_is_quarantined_and_backup_preserved(string empty)
    {
        using (var first = new JsonShortcutLibrary(Paths, null, watch: false))
            first.SaveFolder(new ShortcutFolder { Name = "Work" });
        var good = File.ReadAllBytes(Paths.FoldersFile);
        File.WriteAllBytes(Paths.FoldersFile + ".bak", good);
        File.WriteAllText(Paths.FoldersFile, empty);

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        Assert.Empty(lib.Folders);
        Assert.Equal(empty, File.ReadAllText(Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "folders.json.corrupt-*"))));
        Assert.Equal(good, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "folders.json.before-damage-*"))));

        lib.SaveFolder(new ShortcutFolder { Name = "Fresh" });
        Assert.Equal(good, File.ReadAllBytes(Paths.FoldersFile + ".bak"));
    }

    [Fact]
    public void Empty_shortcut_file_is_reported_and_kept_aside_on_save()
    {
        var id = Guid.NewGuid();
        var file = Paths.ShortcutFile(id);
        Directory.CreateDirectory(Paths.ShortcutsFolder);
        File.WriteAllBytes(file, Array.Empty<byte>());

        using var lib = new JsonShortcutLibrary(Paths, null, watch: false);
        Assert.Empty(lib.All);
        Assert.Contains(lib.LoadErrors, e => e.Contains(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(file));
        Assert.Empty(File.ReadAllBytes(file));
    }

    [Fact]
    public void Run_history_survives_truncated_mid_write_line_and_appends_cleanly()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        Directory.CreateDirectory(Paths.HistoryFolder);
        var file = Paths.HistoryFile(now);
        // Simulate crash mid-write: partial JSON line without trailing newline.
        File.WriteAllText(file, "{\"runId\":\"half-written\",\"shortcutName\":\"CutOff", new UTF8Encoding(false));

        var history = new JsonlRunHistory(Paths);
        history.Add(new RunRecord
        {
            RunId = "good-1",
            ShortcutId = Guid.NewGuid(),
            ShortcutName = "Complete",
            Started = now,
            DurationMs = 15,
            Status = RunStatus.Succeeded,
        });

        var read = history.Read();
        Assert.Equal(1, read.DamagedLines);
        Assert.Equal("good-1", Assert.Single(read.Runs).RunId);
        // Half-written line is kept on its own line rather than discarded or corrupting the next entry.
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"runId\":\"half-written\"", lines[0]);
    }
}
