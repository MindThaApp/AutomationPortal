using System;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ShortcutStepThroughTests
{
    [Fact]
    public void StepThroughSession_WalksAllStepsAndResets()
    {
        var registry = new ActionRegistry();
        var shortcut = new Shortcut
        {
            Name = "Sample",
            Actions =
            [
                new ActionInstance { Uid = "s1", ActionId = "text.constant" },
                new ActionInstance { Uid = "s2", ActionId = "text.uppercase" }
            ]
        };

        var session = new ShortcutStepThroughSession(shortcut, registry);
        Assert.Equal(2, session.TotalSteps);
        Assert.False(session.IsComplete);

        var first = session.StepNext();
        Assert.NotNull(first);
        Assert.Equal("s1", first!.Uid);

        var second = session.StepNext();
        Assert.NotNull(second);
        Assert.Equal("s2", second!.Uid);

        Assert.True(session.IsComplete);
        Assert.Null(session.StepNext());

        session.Reset();
        Assert.Equal(0, session.CurrentIndex);
        Assert.False(session.IsComplete);
    }
}
