using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ReminderStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-rem-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AutomationPortalPaths _paths;

    public ReminderStoreTests()
    {
        Directory.CreateDirectory(_root);
        _paths = new AutomationPortalPaths(_root, _root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void Schedule_RaisesChanged_AndPersistsAcrossReload()
    {
        using var store = new ReminderStore(_paths);
        var changedCount = 0;
        store.Changed += (_, _) => changedCount++;

        var when = DateTimeOffset.Now.AddHours(2);
        var saved = store.Schedule(new Reminder
        {
            Title = "Stretch break",
            Body = "Stand up for 2 minutes",
            When = when,
            Sound = false,
        });

        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Equal(1, changedCount);
        Assert.Single(store.List());

        using var reloaded = new ReminderStore(_paths);
        var items = reloaded.List();
        Assert.Single(items);
        Assert.Equal(saved.Id, items[0].Id);
        Assert.Equal("Stretch break", items[0].Title);
        Assert.Equal("Stand up for 2 minutes", items[0].Body);
        Assert.False(items[0].Sound);
    }

    [Fact]
    public void Schedule_SameId_ReplacesExistingAndRaisesChanged()
    {
        using var store = new ReminderStore(_paths);
        var id = Guid.NewGuid();
        store.Schedule(new Reminder { Id = id, Title = "First", When = DateTimeOffset.Now.AddHours(1) });
        store.Schedule(new Reminder { Id = id, Title = "Updated", When = DateTimeOffset.Now.AddHours(2) });

        var items = store.List();
        Assert.Single(items);
        Assert.Equal("Updated", items[0].Title);
    }

    [Fact]
    public void Cancel_ExistingRaisesChanged_MissingDoesNot()
    {
        using var store = new ReminderStore(_paths);
        var saved = store.Schedule(new Reminder { Title = "Tea timer", When = DateTimeOffset.Now.AddMinutes(5) });

        var changedCount = 0;
        store.Changed += (_, _) => changedCount++;

        Assert.False(store.Cancel(Guid.NewGuid()));
        Assert.Equal(0, changedCount);

        Assert.True(store.Cancel(saved.Id));
        Assert.Equal(1, changedCount);
        Assert.Empty(store.List());

        Assert.False(store.Cancel(saved.Id));
        Assert.Equal(1, changedCount);
    }

    [Fact]
    public void List_OrdersSoonestFirst()
    {
        using var store = new ReminderStore(_paths);
        var now = DateTimeOffset.Now;
        store.Schedule(new Reminder { Title = "Later", When = now.AddHours(3) });
        store.Schedule(new Reminder { Title = "Soon", When = now.AddMinutes(10) });
        store.Schedule(new Reminder { Title = "Middle", When = now.AddHours(1) });

        var titles = store.List().Select(r => r.Title).ToList();
        Assert.Equal(new[] { "Soon", "Middle", "Later" }, titles);
    }

    [Fact]
    public async Task Start_PastDueReminder_FiresDueAndChanged_AndRemovesFromStore()
    {
        using var store = new ReminderStore(_paths);
        var dueTcs = new TaskCompletionSource<Reminder>(TaskCreationOptions.RunContinuationsAsynchronously);
        var changedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        store.Schedule(new Reminder { Title = "Already due", When = DateTimeOffset.Now.AddSeconds(-5) });
        store.Due += (_, r) => dueTcs.TrySetResult(r);
        store.Changed += (_, _) => changedTcs.TrySetResult(true);

        store.Start();

        var fired = await dueTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Already due", fired.Title);
        Assert.True(await changedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(store.List());
    }
}
