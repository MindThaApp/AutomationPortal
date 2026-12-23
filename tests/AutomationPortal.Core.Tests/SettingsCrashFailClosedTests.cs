using System.Text.Json;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class SettingsCrashFailClosedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-settings-lock-" + Guid.NewGuid().ToString("N"));
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static AppSettings SavedNonDefaults() => new()
    {
        StartWithWindows = true,
        ShellLinksOff = true,
        CopilotKeyOpensQuickRun = false,
        StartWithWindowsNoticeShown = true,
        DismissedUpdateVersion = "1.0.12.0",
        WelcomeShown = true,
        WhatsNewSeenVersion = "1.0.12.0",
        KeepRunningInTray = false,
        CrashReportsChoice = false,
        ShareWithPortalApps = true,
        Theme = ThemeSetting.Dark,
        TileStyle = TileStyleSetting.Gradients,
        AccentMode = AccentMode.Windows,
        AccentPreset = "Blue",
        Material = MaterialSetting.Acrylic,
        CornerStyle = CornerStyle.Square,
        Density = Density.Compact,
        TextScale = 125,
        MotionMode = MotionSetting.Off,
        TileLook = TileLook.Compact,
        TileSize = TileSize.Large,
        TileColouring = TileColouring.MyColours,
        HideStartHere = true,
        SettingsVersion = AppSettings.CurrentVersion,
        QuickRunHotkey = "Ctrl+Shift+Q",
        RunOnSelectionHotkey = "Ctrl+Shift+R",
        QuickPanelHotkey = "Ctrl+Shift+P",
        HomeLatitude = 52.52,
        HomeLongitude = 13.405,
        HomeCity = "Berlin",
        LibraryFolder = @"D:\UserShortcuts\Library",
        ShowAdvancedActions = true,
        AiModel = AiModelTier.Fast,
        FavoriteActionIds = ["text.case", "files.copy"],
        RecentActionIds = ["files.copy"],
        NotifyOnHotkeyRuns = false,
        AskBeforeFileChangingRuns = false,
        FileChangeCheckedShortcutIds = [Guid.Parse("11111111-1111-1111-1111-111111111111")],
        AllowAutomationPortalLinks = true,
        LinksMode = LinkMode.Ask,
        LinkTrustedShortcutIds = [Guid.Parse("22222222-2222-2222-2222-222222222222")],
        ShortcutLinkModes = new Dictionary<string, LinkMode> { ["33333333-3333-3333-3333-333333333333"] = LinkMode.Never },
        AllowedCallers = ["filesportal"],
        AllowedCallerShortcuts = ["filesportal/11111111-1111-1111-1111-111111111111"],
        TrustedStepHashes = new Dictionary<string, string> { ["11111111-1111-1111-1111-111111111111"] = "abc123" },
        AutomationsPaused = true,
        AutomationsPausedUntil = new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.Zero),
        NtfyTopic = "custom-topic-42",
    };

    private static void AssertEverySettingMatches(AppSettings expected, AppSettings actual)
    {
        var expectedJson = AutomationPortalJson.Serialize(expected, indented: false);
        var actualJson = AutomationPortalJson.Serialize(actual, indented: false);
        using var expectedDoc = JsonDocument.Parse(expectedJson);
        using var actualDoc = JsonDocument.Parse(actualJson);

        var expectedProps = expectedDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);
        var actualProps = actualDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);

        Assert.Equal(expectedProps.Keys.OrderBy(k => k), actualProps.Keys.OrderBy(k => k));
        foreach (var (key, expectedValue) in expectedProps)
        {
            Assert.True(actualProps.TryGetValue(key, out var actualValue), $"Missing property on disk: {key}");
            Assert.Equal(expectedValue, actualValue);
        }
    }

    [Fact]
    public void Saved_settings_differ_from_defaults_for_every_serialized_field()
    {
        var saved = SavedNonDefaults();
        var defaults = new AppSettings { SettingsVersion = AppSettings.CurrentVersion };
        using var savedDoc = JsonDocument.Parse(AutomationPortalJson.Serialize(saved, indented: false));
        using var defaultsDoc = JsonDocument.Parse(AutomationPortalJson.Serialize(defaults, indented: false));
        var defaultProps = defaultsDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);
        foreach (var prop in savedDoc.RootElement.EnumerateObject())
        {
            if (prop.Name is "settingsVersion" or "libraryUnknown") continue;
            if (defaultProps.TryGetValue(prop.Name, out var defaultRaw))
            {
                Assert.True(defaultRaw != prop.Value.GetRawText(), $"{prop.Name} still equals default {defaultRaw}");
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Locked_at_start_then_unlocked_and_two_settings_changed_never_saves_defaults_over_file(bool callTryAgainFirst)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var initial = SavedNonDefaults();
        File.WriteAllText(Paths.SettingsFile, AutomationPortalJson.Serialize(initial, indented: true));
        var initialBytes = File.ReadAllBytes(Paths.SettingsFile);

        JsonSettingsStore store;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new JsonSettingsStore(Paths);
            Assert.Equal(SettingsLoadProblem.CantRead, store.LoadProblem);
            Assert.Equal(SettingsLoadProblem.CantRead, store.Current.LibraryUnknown);
            Assert.Equal(ThemeSetting.System, store.Current.Theme);
            Assert.Null(store.Current.LibraryFolder);
        }

        Assert.Equal(initialBytes, File.ReadAllBytes(Paths.SettingsFile));

        if (callTryAgainFirst)
        {
            Assert.True(store.TryAgain());
            Assert.Equal(SettingsLoadProblem.None, store.LoadProblem);
        }

        store.Update(s => s.Theme = ThemeSetting.Light);
        store.Update(s => s.Density = Density.Comfortable);

        var disk = AutomationPortalJson.Deserialize<AppSettings>(File.ReadAllText(Paths.SettingsFile))!;
        var expected = SavedNonDefaults();
        expected.Theme = ThemeSetting.Light;
        expected.Density = Density.Comfortable;

        AssertEverySettingMatches(expected, disk);
        AssertEverySettingMatches(expected, store.Current);
    }

    [Fact]
    public void Crash_reports_opt_out_survives_a_damaged_settings_file_without_a_backup()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.SendCrashReports = false);
        Assert.False(File.Exists(Paths.SettingsFile + ".bak"));

        File.WriteAllText(Paths.SettingsFile, "{ not json");

        var afterDamage = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, afterDamage.LoadProblem);
        Assert.False(afterDamage.Current.SendCrashReports);
        Assert.Equal(false, afterDamage.Current.CrashReportsChoice);

        afterDamage.Update(s => s.Theme = ThemeSetting.Dark);

        var afterSave = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, afterSave.LoadProblem);
        Assert.False(afterSave.Current.SendCrashReports);
        Assert.Equal(false, afterSave.Current.CrashReportsChoice);
    }

    [Fact]
    public void Crash_reports_opt_out_in_backup_survives_a_damaged_settings_file()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var backup = SavedNonDefaults();
        File.WriteAllText(Paths.SettingsFile + ".bak", AutomationPortalJson.Serialize(backup, indented: true));
        File.WriteAllText(Paths.SettingsFile, "{ not json");

        var afterDamage = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, afterDamage.LoadProblem);
        Assert.False(afterDamage.Current.SendCrashReports);

        afterDamage.Update(s => s.Theme = ThemeSetting.Light);

        var afterSave = new JsonSettingsStore(Paths);
        Assert.False(afterSave.Current.SendCrashReports);
        Assert.Equal(false, afterSave.Current.CrashReportsChoice);
    }

    [Fact]
    public void Crash_reports_opt_out_under_real_lock_survives_next_load_and_clears_when_re_enabled()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.SendCrashReports = true);

        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.Update(s => s.SendCrashReports = false));
        }

        var nextRun = new JsonSettingsStore(Paths);
        Assert.False(nextRun.Current.SendCrashReports);

        nextRun.Update(s => s.SendCrashReports = true);
        Assert.True(new JsonSettingsStore(Paths).Current.SendCrashReports);
    }

    [Fact]
    public void Unknown_crash_reports_choice_after_damaged_settings_file_counts_as_off()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, "{ not json");

        var afterDamage = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, afterDamage.LoadProblem);
        Assert.False(afterDamage.Current.SendCrashReports);
        Assert.Equal(false, afterDamage.Current.CrashReportsChoice);

        afterDamage.Update(s => s.Theme = ThemeSetting.Dark);

        var afterSave = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, afterSave.LoadProblem);
        Assert.False(afterSave.Current.SendCrashReports);
        Assert.Equal(false, afterSave.Current.CrashReportsChoice);

        // Missing settings.json with a .bak that had no explicit choice also counts as OFF.
        File.Delete(Paths.SettingsFile);
        File.WriteAllText(Paths.SettingsFile + ".bak", AutomationPortalJson.Serialize(new AppSettings { SettingsVersion = AppSettings.CurrentVersion, CrashReportsChoice = null }));
        CrashReportCache.SetOptedOut(Paths.LocalRoot, false);

        var fromBak = new JsonSettingsStore(Paths);
        Assert.False(fromBak.Current.SendCrashReports);
        Assert.Equal(false, fromBak.Current.CrashReportsChoice);
    }

    [Fact]
    public void Turning_reports_on_under_lock_then_later_successful_save_removes_opt_out_marker()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.SendCrashReports = false);
        Assert.True(CrashReportCache.IsOptedOut(Paths.LocalRoot));

        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.Update(s => s.SendCrashReports = true));
            Assert.True(CrashReportCache.IsOptedOut(Paths.LocalRoot));
        }

        // A later successful save writes the in-memory ON choice and clears the opt-out marker.
        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.False(CrashReportCache.IsOptedOut(Paths.LocalRoot));

        var nextRun = new JsonSettingsStore(Paths);
        Assert.True(nextRun.Current.SendCrashReports);
        Assert.Equal(true, nextRun.Current.CrashReportsChoice);
    }

    [Fact]
    public void Reports_on_only_in_backup_of_damaged_settings_counts_as_off_and_can_be_turned_on_again()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var backup = new AppSettings
        {
            SettingsVersion = AppSettings.CurrentVersion,
            LibraryFolder = @"D:\UserShortcuts\Library",
            CrashReportsChoice = true,
        };
        File.WriteAllText(Paths.SettingsFile + ".bak", AutomationPortalJson.Serialize(backup, indented: true));
        File.WriteAllText(Paths.SettingsFile, "{ not json");

        var afterDamage = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.Damaged, afterDamage.LoadProblem);
        Assert.False(afterDamage.Current.SendCrashReports);
        Assert.Equal(false, afterDamage.Current.CrashReportsChoice);
        Assert.True(CrashReportCache.IsOptedOut(Paths.LocalRoot));

        // After recovery, switching crash reports back on works in the normal way and clears the opt-out marker.
        afterDamage.Update(s =>
        {
            s.LibraryUnknown = SettingsLoadProblem.None;
            s.SendCrashReports = true;
        });

        Assert.False(CrashReportCache.IsOptedOut(Paths.LocalRoot));
        var nextRun = new JsonSettingsStore(Paths);
        Assert.Equal(SettingsLoadProblem.None, nextRun.LoadProblem);
        Assert.True(nextRun.Current.SendCrashReports);
        Assert.Equal(true, nextRun.Current.CrashReportsChoice);
    }
}
