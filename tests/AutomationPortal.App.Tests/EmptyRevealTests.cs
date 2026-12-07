using AutomationPortal.App.Infrastructure;
using Xunit;

namespace AutomationPortal.App.Tests;

public class EmptyRevealTests
{
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public void The_entrance_plays_only_when_the_panel_goes_from_hidden_to_shown(bool wasVisible, bool show, bool expected) =>
        Assert.Equal(expected, EmptyReveal.ShouldPlay(wasVisible, show));

    [Fact]
    public void The_rise_is_small() => Assert.InRange(EmptyReveal.Rise, 4, 16);
}
