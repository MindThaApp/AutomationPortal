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
        now = Due.AddHours(2); store.Cancel(kept.Id); store.RaiseDue(kept);
        for (var i = 0; i < 50 && host.History.Query().Count == 0; i++) await Task.Delay(100);
        var line = Assert.Single(host.History.Query());
        Assert.Equal(shortcutThere ? RunStatus.Succeeded : RunStatus.Failed, line.Status);
        Assert.Empty(store.List());
        Assert.Equal(2, host.Notifications.Shown.Count);
        Assert.EndsWith("(missed)", host.Notifications.Shown[1].Title);
        Assert.Contains($"{Due.LocalDateTime:f}", host.Notifications.Shown[1].Body);   // when it was due, not when it was looked at again
    }
}
