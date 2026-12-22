using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Triggers.Tests;

/// <summary>A reminder that comes due while the library can't be used keeps its shortcut for later.</summary>
public sealed class ReminderWaitsTests
{
    private static readonly DateTimeOffset Due = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reminder_whose_library_is_away_is_kept_and_runs_or_says_why_once_it_is_back(bool shortcutThere)
    {
        using var host = new TestHost();
        var root = Path.Combine(host.Services.Paths.RoamingRoot, "elsewhere");
        var chosen = AutomationPortalPaths.ForRoot(root);
        var b = new ShortcutBuilder("Send report"); b.Add("flow.nothing");
        var s = b.Build();
        using (var before = new JsonShortcutLibrary(chosen, null, watch: false)) if (shortcutThere) before.Save(s);
        var away = chosen.LibraryFolder + "-away";
        Directory.Move(chosen.LibraryFolder, away);
        using var lib = new JsonShortcutLibrary(chosen.WithLibrary(chosen.LibraryFolder), null, watch: false);
        Assert.True(lib.IsLibraryMissing);
        host.Services.Library = lib;
        host.Services.Runner = host.Runner;
        var now = Due;
        var store = new FakeReminderService();
        using var service = new ReminderService(host.Services, store, () => now);
        service.Start();

        store.RaiseDue(new Reminder { When = Due, Title = "Report", Body = "Weekly", ShortcutIdToRun = s.Id });
        var kept = Assert.Single(store.List());
        Assert.True(kept.When > Due);
        var told = Assert.Single(host.Notifications.Shown);
        Assert.StartsWith("Weekly", told.Body);
        Assert.Contains("library", told.Body);
        Assert.Empty(host.History.Query());

        // Still away: it waits on, without saying the same again.
        now = kept.When; store.Cancel(kept.Id); store.RaiseDue(kept);
        kept = Assert.Single(store.List());
        Assert.Single(host.Notifications.Shown);

        Directory.Move(away, chosen.LibraryFolder);
        lib.Reload();
        now = Due.AddMinutes(30); store.Cancel(kept.Id); store.RaiseDue(kept);
        for (var i = 0; i < 50 && host.History.Query().Count == 0; i++) await Task.Delay(100);
        var line = Assert.Single(host.History.Query());
        Assert.Equal(shortcutThere ? RunStatus.Succeeded : RunStatus.Failed, line.Status);
        Assert.Empty(store.List());
        Assert.Equal(2, host.Notifications.Shown.Count);
        Assert.EndsWith("(missed)", host.Notifications.Shown[1].Title);
        Assert.Contains($"{Due.LocalDateTime:f}", host.Notifications.Shown[1].Body);   // when it was due, not when it was looked at again
    }

    // ---- more than an hour late: shown, but its shortcut doesn't run ---------------------------------

    private static readonly TimeSpan JustUnder = TimeSpan.FromMinutes(60), JustOver = TimeSpan.FromMinutes(60) + TimeSpan.FromSeconds(1);

    private static Shortcut Build() { var b = new ShortcutBuilder("Shut down"); b.Add("flow.nothing"); return b.Build(); }

    private static async Task<RunRecord> LineAsync(TestHost host)
    {
        for (var i = 0; i < 50 && host.History.Query().Count == 0; i++) await Task.Delay(100);
        await Task.Delay(100);   // a second run would be here by now
        return Assert.Single(host.History.Query());
    }

    /// <summary>One look at the reminder, with the library there and the clock this much past the time it was due.</summary>
    private static async Task AssertLookAsync(TestHost host, Reminder reminder, TimeSpan late, bool runs)
    {
        var now = Due + late;
        var store = new FakeReminderService();
        using var service = new ReminderService(host.Services, store, () => now);
        service.Start();
        store.RaiseDue(reminder);
        var line = await LineAsync(host);
        Assert.Equal(runs ? RunStatus.Succeeded : RunStatus.Failed, line.Status);
        Assert.Equal("Shut down", line.ShortcutName);
        Assert.Equal(!runs, line.ErrorMessage?.Contains("more than an hour") == true);
        var shown = host.Notifications.Shown[^1];   // the reminder itself is always shown
        Assert.EndsWith("(missed)", shown.Title);
        Assert.Contains($"{Due.LocalDateTime:f}", shown.Body);
        Assert.Equal(!runs, shown.Body.Contains("more than an hour"));
        Assert.Empty(store.List());
    }

    private static TestHost HostWith(Shortcut s)
    {
        var host = new TestHost();
        host.Library.Save(s);
        host.Services.Runner = host.Runner;
        return host;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shortcut_runs_up_to_an_hour_late_and_not_after(bool inTime)
    {
        var s = Build();
        using var host = HostWith(s);
        await AssertLookAsync(host, new Reminder { When = Due, Title = "PC", ShortcutIdToRun = s.Id }, inTime ? JustUnder : JustOver, runs: inTime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Limit_counts_from_when_it_was_first_due_also_after_a_restart(bool inTime)
    {
        var s = Build();
        using var host = HostWith(s);
        var paths = host.Services.Paths;
        var there = host.Services.Library;
        using (var away = new JsonShortcutLibrary(paths.WithLibrary(Path.Combine(paths.RoamingRoot, "gone")), null, watch: false))
        using (var store = new ReminderStore(paths))
        {
            host.Services.Library = away;
            var looks = new FakeReminderService();   // only hands over; the reminder is kept in the file
            using var service = new ReminderService(host.Services, new Forwarding(store, looks), () => Due.AddMinutes(1));
            service.Start();
            looks.RaiseDue(new Reminder { When = Due, Title = "PC", ShortcutIdToRun = s.Id });
        }
        Assert.Empty(host.History.Query());

        // The app starts again, and the library is back.
        host.Services.Library = there;
        using var again = new ReminderStore(paths);
        await AssertLookAsync(host, Assert.Single(again.List()), inTime ? JustUnder : JustOver, runs: inTime);
    }

    private sealed class Forwarding(ReminderStore store, FakeReminderService looks) : IReminderService
    {
        public event EventHandler<Reminder>? Due { add => looks.Due += value; remove => looks.Due -= value; }
        public Reminder Schedule(Reminder reminder) => store.Schedule(reminder);
        public bool Cancel(Guid id) => store.Cancel(id);
        public IReadOnlyList<Reminder> List() => store.List();
    }

    [Theory]
    [InlineData(-59, true)]
    [InlineData(-61, false)]
    public async Task Reminder_that_came_due_while_the_app_was_closed_has_the_same_limit(int minutes, bool runs)
    {
        var s = Build();
        using var host = HostWith(s);
        var paths = host.Services.Paths;
        using (var before = new ReminderStore(paths)) before.Schedule(new Reminder { When = DateTimeOffset.Now.AddMinutes(minutes), Title = "PC", ShortcutIdToRun = s.Id });
        using var service = new ReminderService(host.Services, new ReminderStore(paths));
        service.Start();
        var line = await LineAsync(host);
        Assert.Equal(runs ? RunStatus.Succeeded : RunStatus.Failed, line.Status);
        Assert.Single(host.Notifications.Shown);
        Assert.Empty(service.List());
    }

    [Fact]
    public async Task Waiting_ends_after_an_hour_even_while_the_library_is_still_away()
    {
        using var host = new TestHost();
        var paths = host.Services.Paths;
        using var away = new JsonShortcutLibrary(paths.WithLibrary(Path.Combine(paths.RoamingRoot, "gone")), null, watch: false);
        host.Services.Library = away;
        host.Services.Runner = host.Runner;
        var now = Due;
        var store = new FakeReminderService();
        using var service = new ReminderService(host.Services, store, () => now);
        service.Start();
        store.RaiseDue(new Reminder { When = Due, Title = "PC", ShortcutIdToRun = Guid.NewGuid() });
        var kept = Assert.Single(store.List());
        now = Due + JustUnder; store.Cancel(kept.Id); store.RaiseDue(kept);
        kept = Assert.Single(store.List());
        Assert.Single(host.Notifications.Shown);
        now = Due + JustOver; store.Cancel(kept.Id); store.RaiseDue(kept);
        Assert.Empty(store.List());
        Assert.Contains("more than an hour", host.Notifications.Shown[1].Body);
        Assert.Contains("more than an hour", (await LineAsync(host)).ErrorMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clock_that_is_put_back_while_it_waits_neither_runs_it_early_nor_resets_the_hour(bool inTime)
    {
        var s = Build();
        using var host = HostWith(s);
        var there = host.Services.Library;
        var paths = host.Services.Paths;
        Reminder kept;
        using (var away = new JsonShortcutLibrary(paths.WithLibrary(Path.Combine(paths.RoamingRoot, "gone")), null, watch: false))
        {
            host.Services.Library = away;
            var now = Due.AddMinutes(20);
            var store = new FakeReminderService();
            using var service = new ReminderService(host.Services, store, () => now);
            service.Start();
            store.RaiseDue(new Reminder { When = Due, Title = "PC", ShortcutIdToRun = s.Id });
            kept = Assert.Single(store.List());
            now = Due.AddHours(-3); store.Cancel(kept.Id); store.RaiseDue(kept);
            kept = Assert.Single(store.List());
            Assert.True(kept.When > Due, $"{kept.When}");   // not looked at, and so not run, before it is due
            Assert.Equal(Due, kept.FirstDue);
        }
        host.Services.Library = there;
        await AssertLookAsync(host, kept, inTime ? JustUnder : JustOver, runs: inTime);
    }
}
