using System.IO;
using System.Net.Http;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Startup;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Switching crash reports on and off with the real SDK and a stand-in for the network. The address is made up and nothing is ever sent.</summary>
[Collection(SentrySdkCollection.Name)]
public sealed class CrashReportingSwitchTests
{
    private static CrashReporting Reporter(HttpMessageHandler network, Action? whileStarting = null) => new(blocked: false, options =>
    {
        options.CreateHttpMessageHandler = () => network;
        options.Dsn = "https://0123456789abcdef0123456789abcdef@example.invalid/1";
        options.DisableFileWrite = true;
        whileStarting?.Invoke();
    });

    private static void Capture(CrashReporting reporter, int count)
    {
        for (var i = 0; i < count; i++) reporter.CaptureCrash(new InvalidOperationException("test " + i), "test", handled: true);
    }

    private static Task Ready(CrashReporting reporter) => reporter.WhenReadyAsync().WaitAsync(TimeSpan.FromSeconds(20));

    [Fact]
    public async Task Switching_off_drops_what_waits_and_cancels_what_is_running()
    {
        var network = new FakeSender { Hold = true };
        using var reporter = Reporter(network);
        reporter.Update(true);
        await Ready(reporter);
        Capture(reporter, 5);
        await network.WaitForStarted(1);

        reporter.Update(false);
        await Ready(reporter);

        Assert.False(reporter.IsRunning);
        Assert.Equal(1, network.Started);
        Assert.Equal(1, network.Cancelled);
    }

    [Fact]
    public async Task The_choice_alone_stops_sending_before_the_sdk_is_stopped()
    {
        var network = new FakeSender { Hold = true };
        using var reporter = Reporter(network);
        reporter.Update(true);
        await Ready(reporter);
        Capture(reporter, 3);
        await network.WaitForStarted(1);

        reporter.SetWanted(false);
        for (var i = 0; i < 100 && network.Cancelled == 0; i++) await Task.Delay(20);
        Assert.Equal(1, network.Cancelled);
        reporter.Apply();
        Assert.Equal(1, network.Started);
    }

    [Fact]
    public void Switching_off_while_the_sdk_starts_stops_it_again()
    {
        var network = new FakeSender();
        CrashReporting? reporter = null;
        reporter = Reporter(network, () => reporter!.SetWanted(false));
        using (reporter)
        {
            reporter.SetWanted(true);
            reporter.Apply();
            Assert.False(reporter.IsRunning);
            Capture(reporter, 1);
            Assert.Equal(0, network.Started);
        }
    }

    [Fact]
    public async Task Off_and_on_while_the_sdk_starts_ends_with_one_that_can_send()
    {
        var first = new FakeSender();
        var second = new FakeSender();
        var starts = 0;
        CrashReporting? reporter = null;
        reporter = new CrashReporting(blocked: false, options =>
        {
            var network = starts == 0 ? first : second;
            options.CreateHttpMessageHandler = () => network;
            options.Dsn = "https://0123456789abcdef0123456789abcdef@example.invalid/1";
            options.DisableFileWrite = true;
            if (starts++ > 0) return;
            reporter!.SetWanted(false);
            reporter.SetWanted(true);
        });
        using (reporter)
        {
            reporter.SetWanted(true);
            reporter.Apply();
            reporter.Apply();   // the one that every switch starts
            Capture(reporter, 1);
            await second.WaitForStarted(1);
            Assert.Equal(0, first.Started);
        }
    }

    [Fact]
    public async Task Off_and_quickly_on_again_sends_new_reports()
    {
        using var reporter = new CrashReporting(blocked: false, options =>
        {
            options.Dsn = "https://0123456789abcdef0123456789abcdef@example.invalid/1";
            options.DisableFileWrite = true;
            options.CreateHttpMessageHandler = () => _latest = new FakeSender();
        });
        reporter.Update(true);
        await Ready(reporter);
        reporter.Update(false);
        reporter.Update(true);
        await Ready(reporter);
        Assert.True(reporter.IsRunning);
        Capture(reporter, 1);
        await _latest!.WaitForStarted(1);
    }

    private FakeSender? _latest;

    /// <summary>A stop that lasts until it is released, and then really stops.</summary>
    private sealed class SlowStop(IDisposable sdk) : IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        public void Dispose()
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(60));
            sdk.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Switching_while_the_old_stop_still_runs_ends_with_the_last_choice(bool endsOff)
    {
        var networks = new List<FakeSender>();   // one for each start
        using var reporter = new CrashReporting(blocked: false, options =>
        {
            var network = new FakeSender();
            networks.Add(network);
            options.CreateHttpMessageHandler = () => network;
            options.Dsn = "https://0123456789abcdef0123456789abcdef@example.invalid/1";
            options.DisableFileWrite = true;
        });
        reporter.Update(true);
        await Ready(reporter);
        var sdk = typeof(CrashReporting).GetField("_sdk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var stop = new SlowStop((IDisposable)sdk.GetValue(reporter)!);
        sdk.SetValue(reporter, stop);

        var applied = new List<Task>();
        void Switch(bool on)
        {
            reporter.Update(on);   // returns at once, stop or no stop
            applied.Add(reporter.WhenReadyAsync());
        }
        try
        {
            Switch(false);
            Assert.True(stop.Entered.Wait(TimeSpan.FromSeconds(20)));
            Switch(true);
            if (endsOff) Switch(false);
        }
        finally { stop.Release.Set(); }
        await Task.WhenAll(applied).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(!endsOff, reporter.IsRunning);
        Assert.Equal(endsOff ? 1 : 2, networks.Count);
        Capture(reporter, 1);
        if (!endsOff) await networks[1].WaitForStarted(1);   // the old stop left the newer start alone
        Assert.Equal(0, networks[0].Started);
    }

    private sealed class FailsToStop : IDisposable { public void Dispose() => throw new InvalidOperationException("can't stop"); }

    private static void PretendRunning(CrashReporting reporter) =>
        typeof(CrashReporting).GetField("_sdk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(reporter, new FailsToStop());

    [Fact]
    public async Task On_again_works_even_when_the_old_sdk_fails_to_stop()
    {
        var network = new FakeSender();
        using var reporter = Reporter(network);
        PretendRunning(reporter);
        reporter.Update(true);
        await Ready(reporter);
        Assert.True(reporter.IsRunning);
        Capture(reporter, 1);
        await network.WaitForStarted(1);
    }

    [Fact]
    public async Task Off_counts_even_when_the_sdk_fails_to_stop()
    {
        using var reporter = Reporter(new FakeSender());
        PretendRunning(reporter);
        reporter.Update(false);
        await Ready(reporter);
        Assert.False(reporter.IsRunning);
    }

    [Fact]
    public async Task Leaving_the_app_with_reports_on_still_sends_what_waits()
    {
        var network = new FakeSender { Delay = TimeSpan.FromMilliseconds(100) };
        var reporter = Reporter(network);
        reporter.Update(true);
        await Ready(reporter);
        Capture(reporter, 3);
        reporter.Dispose();
        Assert.Equal(3, network.Started);
        Assert.Equal(0, network.Cancelled);
    }

    [Fact]
    public async Task Off_with_a_save_that_fails_stays_off_and_says_so_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            var settings = new JsonSettingsStore(paths);
            settings.Update(s => s.SendCrashReports = true);
            var network = new FakeSender { Hold = true };
            using var reporter = Reporter(network);
            reporter.Update(settings.Current.SendCrashReports);
            await Ready(reporter);
            Capture(reporter, 3);
            await network.WaitForStarted(1);

            var said = new List<string>();
            using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))   // can be read, not replaced
                WelcomeFlow.SaveCrashChoice(settings, false, reporter.Update, ex => said.Add(ex.Message));
            await Ready(reporter);

            Assert.Single(said);
            Assert.False(reporter.IsRunning);
            Assert.Equal(1, network.Started);
            Assert.False(settings.Current.SendCrashReports);                       // the switch shows what is in force
            Assert.True(new JsonSettingsStore(paths).Current.SendCrashReports);    // and the file still has the old choice

            settings.Update(s => s.Theme = ThemeSetting.Dark);                     // the next save takes the choice along
            Assert.False(new JsonSettingsStore(paths).Current.SendCrashReports);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void A_file_that_could_not_be_opened_is_neither_changed_nor_overruled()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.RoamingRoot);
            File.WriteAllText(paths.SettingsFile, "{\"crashReportsChoice\":false}");
            JsonSettingsStore settings;
            using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) settings = new JsonSettingsStore(paths);
            var told = false;
            WelcomeFlow.SaveCrashChoice(settings, true, _ => told = true, null);
            Assert.False(told);
            Assert.Equal("{\"crashReportsChoice\":false}", File.ReadAllText(paths.SettingsFile));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(true, "false")]
    [InlineData(false, "true")]
    [InlineData(null, "true")]
    [InlineData(null, "false")]
    [InlineData(null, "null")]
    public async Task After_a_damaged_file_was_repaired_reporter_switch_and_settings_agree(bool? user, string stored)
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.RoamingRoot);
            File.WriteAllText(paths.SettingsFile, "{\"cut");
            Func<string, byte[], bool> noCopy = (_, _) => false;
            var settings = (JsonSettingsStore)Activator.CreateInstance(typeof(JsonSettingsStore),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [paths, null, null, noCopy], null)!;
            using var reporter = Reporter(new FakeSender());
            reporter.Follow(settings);
            var told = 0;
            if (user is { } on) WelcomeFlow.SaveCrashChoice(settings, on, reporter.Update, _ => told++);
            await Ready(reporter);
            Assert.Equal(user == true, reporter.IsRunning);
            Assert.Equal(user is null ? 0 : 1, told);   // it couldn't be saved then

            File.WriteAllText(paths.SettingsFile, "{\"crashReportsChoice\":" + stored + ",\"settingsVersion\":1}");
            settings.Update(s => s.Theme = ThemeSetting.Dark);
            await Ready(reporter);

            var expected = user ?? false;   // a stored "on" counts from the next start
            Assert.Equal(expected, settings.Current.SendCrashReports);
            Assert.Equal(expected, reporter.IsRunning);
            var state = CrashReportsState.For(settings.Current);
            Assert.Equal(expected, state.IsOn);
            Assert.True(state.IsEnabled);
            Assert.Equal(user ?? (stored == "null" ? (bool?)null : stored == "true"), new JsonSettingsStore(paths).Current.CrashReportsChoice);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void Every_state_of_the_settings_file_has_its_own_line()
    {
        Assert.Null(SettingsFileLine.For(SettingsFileNotice.None));
        var lines = Enum.GetValues<SettingsFileNotice>().Where(n => n != SettingsFileNotice.None).Select(SettingsFileLine.For).ToList();
        Assert.All(lines, l => Assert.False(string.IsNullOrEmpty(l) || l.StartsWith("SettingsPage_", StringComparison.Ordinal)));
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    [Fact]
    public void The_message_texts_exist_and_take_the_reason()
    {
        Assert.NotEqual("SettingsPage_CrashReports_SaveFailedTitle", Strings.Get("SettingsPage_CrashReports_SaveFailedTitle"));
        Assert.Contains("disk full", Strings.Format("SettingsPage_CrashReports_SaveFailed", "disk full"));
    }
}
