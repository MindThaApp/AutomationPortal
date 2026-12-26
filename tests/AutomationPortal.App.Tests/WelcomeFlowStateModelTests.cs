using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class WelcomeFlowStateModelTests
{
    [Fact]
    public void Describe_AllStatesHaveDistinctHonestStatusLinesAndControls()
    {
        var hello = WelcomeFlow.Describe(WelcomeFlow.HelloStep);
        var starters = WelcomeFlow.Describe(WelcomeFlow.StartersStep);
        var tryIt = WelcomeFlow.Describe(WelcomeFlow.TryItStep);
        var running = WelcomeFlow.Describe(WelcomeFlow.TryItStep, isRunningSample: true);
        var error = WelcomeFlow.Describe(WelcomeFlow.TryItStep, sampleError: "Timeout");

        Assert.Equal(WelcomeUiState.Hello, hello.State);
        Assert.False(hello.CanGoBack);
        Assert.True(hello.ShowRecommended);

        Assert.Equal(WelcomeUiState.Starters, starters.State);
        Assert.True(starters.CanGoBack);

        Assert.Equal(WelcomeUiState.TryIt, tryIt.State);
        Assert.Equal("Finish", tryIt.PrimaryActionLabel);

        Assert.Equal(WelcomeUiState.RunningSample, running.State);
        Assert.False(running.PrimaryEnabled);
        Assert.NotNull(running.PrimaryDisabledReason);

        Assert.Equal(WelcomeUiState.SampleError, error.State);
        Assert.Equal("Try again", error.PrimaryActionLabel);
        Assert.Contains("Timeout", error.StatusLine);

        var statuses = new[] { hello.StatusLine, starters.StatusLine, tryIt.StatusLine, running.StatusLine, error.StatusLine };
        Assert.Equal(5, statuses.Distinct().Count());
    }
}
