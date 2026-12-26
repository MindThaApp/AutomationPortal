using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Triggers.Tests;

/// <summary>A reminder that can't do all it was made for still shows, says why, and leaves a line in Run History.</summary>
public sealed class NewerReminderTests
{
    private static readonly DateTimeOffset Due = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reminder_from_a_newer_version_shows_but_does_not_run_its_shortcut(bool shortcutExists)
    {
        using var host = new TestHost();
        var b = new ShortcutBuilder("Send report"); b.Add("flow.nothing");
        var s = b.Build();
        if (shortcutExists) host.Library.Save(s);
        host.Services.Runner = host.Runner;
        var store = new FakeReminderService();
        using var service = new ReminderService(host.Services, store, () => Due);
        service.Start();
        store.RaiseDue(new Reminder { When = Due, Title = "Report", Body = "Weekly", ShortcutIdToRun = s.Id, SchemaVersion = shortcutExists ? 2 : 1 });
        await Task.Delay(200);

        var shown = Assert.Single(host.Notifications.Shown);
        Assert.Equal("Report", shown.Title);
        Assert.StartsWith("Weekly", shown.Body);
        Assert.Contains("didn't run", shown.Body);
        var line = Assert.Single(host.History.Query());
        Assert.Equal(RunStatus.Failed, line.Status);
        Assert.Equal(RunSource.Reminder, line.Source);
        Assert.Contains("didn't run", line.ErrorMessage);
        Assert.Equal(shortcutExists ? "Send report" : "Report", line.ShortcutName);
    }
}
