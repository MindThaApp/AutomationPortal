using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The automation drop route is developer and test mode only: it needs a throwaway data root and <c>--show</c> together.</summary>
public sealed class AutomationRouteTests
{
    [Fact]
    public void A_normal_launch_has_no_route() => Assert.False(AutomationRoute.IsEnabled(false, null));

    [Fact]
    public void Only_show_is_not_enough() => Assert.False(AutomationRoute.IsEnabled(false, "peek"));

    [Fact]
    public void Only_a_data_root_is_not_enough() => Assert.False(AutomationRoute.IsEnabled(true, null));

    [Fact]
    public void A_data_root_with_show_enables_it() => Assert.True(AutomationRoute.IsEnabled(true, "peek"));

    [Fact]
    public void An_empty_show_value_still_counts_as_given() => Assert.True(AutomationRoute.IsEnabled(true, ""));
}
