using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Triggers.Tests;

/// <summary>An automation that was deleted or turned off never runs and never comes back, whatever was under way.</summary>
public sealed class DeletedAutomationTests
{
    private sealed class AskNotifications(Func<bool> answer) : INotificationService
    {
        public void Show(string title, string body, string? imagePath = null, Action? openOnClick = null, bool silent = false) { }
        public Task<bool> AskToRunAsync(string shortcutName, string reason, CancellationToken ct = default) => Task.FromResult(answer());
        public Task<NotificationResponse> ShowInteractiveAsync(string title, string body, IReadOnlyList<string> buttons, bool allowReply, string? imagePath = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
            Task.FromResult(new NotificationResponse(null, null, true));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("off")]
    [InlineData("paused")]
    [InlineData("shortcut")]
    public async Task Yes_to_a_question_that_is_out_of_date_runs_nothing(string what)
    {
        using var f = new EngineFixture();
        var a = f.Add(x => x.RunMode = RunMode.AskFirst);
        f.Engine.Reload();
        f.Host.Services.Notifications = new AskNotifications(() =>
        {
            switch (what)
            {
                case "deleted": f.Host.Library.DeleteAutomation(a.Id); break;
                case "off": var off = f.Latest(a).Clone(); off.Enabled = false; f.Host.Library.SaveAutomation(off); break;
                case "paused": f.Host.Settings.Update(s => s.AutomationsPaused = true); break;
                default: f.Host.Library.Delete(f.Shortcut.Id); break;
            }
            return true;
        });
        Assert.False((await f.FireAsync(a)).Ran);
        Assert.Empty(f.Host.History.Records);
        if (what == "deleted") Assert.Empty(f.Host.Library.Automations);
        else
        {
            Assert.Equal(what != "off", f.Latest(a).Enabled);
            Assert.Null(f.Latest(a).LastRun);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Automation_deleted_or_turned_off_on_another_pc_does_not_run_here_before_the_reload(bool deleted)
    {
        using var f = new EngineFixture();
        var paths = f.Host.Services.Paths;
        using var here = new JsonShortcutLibrary(paths, null, watch: false);
        f.Host.Services.Library = here;
        here.Save(f.Shortcut);
        var a = new Automation { ShortcutId = f.Shortcut.Id, Trigger = new TriggerInstance { TriggerId = "test.fake" } };
        here.SaveAutomation(a);
        f.Engine.Reload();
        using (var there = new JsonShortcutLibrary(paths, null, watch: false))
        {
            if (deleted) there.DeleteAutomation(a.Id);
            else { var off = there.Automations[0].Clone(); off.Enabled = false; there.SaveAutomation(off); }
        }
        Assert.False((await f.FireAsync(a)).Ran);
        Assert.Empty(f.Host.History.Records);
        using var fresh = new JsonShortcutLibrary(paths, null, watch: false);
        if (deleted) Assert.Empty(fresh.Automations); else Assert.False(Assert.Single(fresh.Automations).Enabled);
    }

    [Fact]
    public async Task Another_pcs_other_change_is_kept_and_the_run_goes_on()
    {
        using var f = new EngineFixture();
        var paths = f.Host.Services.Paths;
        using var here = new JsonShortcutLibrary(paths, null, watch: false);
        f.Host.Services.Library = here;
        here.Save(f.Shortcut);
        var a = new Automation { ShortcutId = f.Shortcut.Id, Trigger = new TriggerInstance { TriggerId = "test.fake" } };
        here.SaveAutomation(a);
        f.Engine.Reload();
        using (var there = new JsonShortcutLibrary(paths, null, watch: false)) { var c = there.Automations[0].Clone(); c.CooldownSeconds = 60; there.SaveAutomation(c); }
        Assert.True((await f.FireAsync(a)).Ran);
        var saved = Assert.Single(here.Automations);
        Assert.Equal(60, saved.CooldownSeconds);
        Assert.NotNull(saved.LastRun);
        Assert.Empty(Directory.GetFiles(paths.LibraryFolder).Where(x => Path.GetFileName(x) is var n && n.StartsWith("automations.json.") && n != "automations.json.bak"));   // no copies for ordinary runs
    }

    [Fact]
    public async Task Pause_all_that_is_pressed_while_the_conditions_are_checked_stops_the_run()
    {
        using var f = new EngineFixture();
        var a = f.Add(x => x.Conditions.Add(new ConditionInstance { ConditionId = "test.pausing" }));
        f.Conditions.Register(new PausingCondition(() => f.Host.Settings.Update(s => s.AutomationsPaused = true)));
        f.Engine.Reload();
        Assert.False((await f.FireAsync(a)).Ran);
        Assert.Empty(f.Host.History.Records);
        Assert.Null(f.Latest(a).LastRun);
    }

    private sealed class PausingCondition(Action pause) : ConditionProvider
    {
        public override ConditionDescriptor Descriptor { get; } = new() { Id = "test.pausing", Title = "Pausing" };
        public override Task<bool> IsMetAsync(TriggerConfig config, CancellationToken ct) { pause(); return Task.FromResult(true); }
    }

    private sealed class HeardNotifications : INotificationService
    {
        public List<string> Shown { get; } = new();
        public void Show(string title, string body, string? imagePath = null, Action? openOnClick = null, bool silent = false) { lock (Shown) Shown.Add(title + "\n" + body); }
        public Task<bool> AskToRunAsync(string shortcutName, string reason, CancellationToken ct = default) => Task.FromResult(true);
        public Task<NotificationResponse> ShowInteractiveAsync(string title, string body, IReadOnlyList<string> buttons, bool allowReply, string? imagePath = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
            Task.FromResult(new NotificationResponse(null, null, true));
    }

    [Fact]
    public async Task Loop_that_cant_be_saved_as_paused_is_paused_all_the_same_and_the_message_says_so()
    {
        using var f = new EngineFixture();
        var paths = f.Host.Services.Paths;
        using var lib = new JsonShortcutLibrary(paths, null, watch: false);
        f.Host.Services.Library = lib;
        var heard = new HeardNotifications();
        f.Host.Services.Notifications = heard;
        lib.Save(f.Shortcut);
        var a = new Automation { ShortcutId = f.Shortcut.Id, Trigger = new TriggerInstance { TriggerId = "test.fake" } };
        lib.SaveAutomation(a);
        f.Engine.Reload();
        File.SetAttributes(paths.AutomationsFile, FileAttributes.ReadOnly);
        try
        {
            var ran = 0;
            for (var i = 0; i < AutomationEngine.RunawayRuns + 20; i++) if ((await f.FireAsync(a)).Ran) ran++;
            Assert.Equal(AutomationEngine.RunawayRuns, ran);
            Assert.True(Assert.Single(lib.Automations).Enabled);
            Assert.Contains("couldn't be saved", Assert.Single(heard.Shown));
            Assert.NotNull(f.Engine.GetStatus(a.Id).Error);
        }
        finally { File.SetAttributes(paths.AutomationsFile, FileAttributes.Normal); }

        // As soon as it can be saved, it is.
        Assert.False((await f.FireAsync(a)).Ran);
        var saved = Assert.Single(lib.Automations);
        Assert.False(saved.Enabled);
        Assert.Equal(AutomationEngine.RanTooOften, saved.PausedReason);

        var on = saved.Clone(); on.Enabled = true; on.PausedReason = null;
        lib.SaveAutomation(on);
        f.Engine.Reload();
        Assert.True((await f.FireAsync(a)).Ran);
    }
}
