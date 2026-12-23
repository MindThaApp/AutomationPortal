using System.IO;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class RenderHealthPolicyTests
{
    private static readonly RenderCheckEnvironment HealthyEnv = new(
        HasWindowHandle: true,
        SessionConnected: true,
        SessionUnlocked: true,
        WindowVisible: true,
        WindowMinimized: false,
        WindowCloaked: false);

    [Fact]
    public void HealthyEnvironmentAllowsCapture()
    {
        Assert.True(HealthyEnv.CanTrustCapture);
    }

    [Theory]
    [InlineData(false, true, true, true, false, false)]
    [InlineData(true, false, true, true, false, false)]
    [InlineData(true, true, false, true, false, false)]
    [InlineData(true, true, true, false, false, false)]
    [InlineData(true, true, true, true, true, false)]
    [InlineData(true, true, true, true, false, true)]
    public void PreCheckGuardSkipsWhenAnyPreconditionFails(
        bool hasHandle,
        bool sessionConnected,
        bool sessionUnlocked,
        bool windowVisible,
        bool windowMinimized,
        bool windowCloaked)
    {
        var env = new RenderCheckEnvironment(
            HasWindowHandle: hasHandle,
            SessionConnected: sessionConnected,
            SessionUnlocked: sessionUnlocked,
            WindowVisible: windowVisible,
            WindowMinimized: windowMinimized,
            WindowCloaked: windowCloaked);

        Assert.False(env.CanTrustCapture);
        Assert.Equal(FirstCaptureAction.SkipInconclusive, RenderHealthPolicy.DecideAfterFirstCapture(env, firstCaptureBlank: true));
        Assert.Equal(FirstCaptureAction.SkipInconclusive, RenderHealthPolicy.DecideAfterFirstCapture(env, firstCaptureBlank: false));

        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: env,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.Inconclusive, decision.Outcome);
        Assert.Equal(1, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void SecondCapturePreconditionFailureIsInconclusive()
    {
        var lockedEnv = HealthyEnv with { SessionUnlocked = false };

        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: lockedEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.Inconclusive, decision.Outcome);
        Assert.Equal(1, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void MissingSecondCaptureAfterBlankFirstIsInconclusive()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.Inconclusive, decision.Outcome);
        Assert.Equal(1, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void FirstCapturePaintedDoesNotRepeatAndIsGoodStart()
    {
        Assert.Equal(FirstCaptureAction.GoodStart, RenderHealthPolicy.DecideAfterFirstCapture(HealthyEnv, firstCaptureBlank: false));

        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, decision.Outcome);
        Assert.Equal(0, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void FirstCaptureBlankRequestsRepeatAfterPause()
    {
        Assert.Equal(FirstCaptureAction.RepeatAfterPause, RenderHealthPolicy.DecideAfterFirstCapture(HealthyEnv, firstCaptureBlank: true));
    }

    [Fact]
    public void FirstCaptureBlankThenSecondCaptureOkIsGoodStart()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: false,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, decision.Outcome);
        Assert.Equal(0, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void BothCapturesBlankOnFirstStartIncrementsPendingWithoutMarker()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 0,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.FailedStart, decision.Outcome);
        Assert.Equal(1, decision.NextPendingFailures);
        Assert.True(decision.SwitchToSoftwareInSession);
        Assert.True(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void BothCapturesBlankOnSecondConsecutiveStartWritesAppMarker()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.FailedStart, decision.Outcome);
        Assert.Equal(0, decision.NextPendingFailures);
        Assert.True(decision.SwitchToSoftwareInSession);
        Assert.True(decision.RecreateWindow);
        Assert.True(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void BothCapturesBlankInSoftwareModeDoesNotWriteMarkerOrRecreate()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 1,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.External,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.FailedStart, decision.Outcome);
        Assert.Equal(1, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void GoodStartClearsPendingCountAndRemovesAppWrittenMarker()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.AppOwned,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, decision.Outcome);
        Assert.Equal(0, decision.NextPendingFailures);
        Assert.False(decision.SwitchToSoftwareInSession);
        Assert.False(decision.RecreateWindow);
        Assert.False(decision.WriteAppMarker);
        Assert.True(decision.RemoveAppMarker);
    }

    [Fact]
    public void GoodStartPreservesUserOrExternalMarker()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.External,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, decision.Outcome);
        Assert.Equal(0, decision.NextPendingFailures);
        Assert.False(decision.RemoveAppMarker);
        Assert.False(decision.WriteAppMarker);
    }

    [Fact]
    public void PostFallbackRecreatedWindowDoesNotClearPendingOrRemoveNewMarker()
    {
        var afterFirstFailure = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.None,
            isPostFallbackRecreatedWindow: true);

        Assert.Equal(RenderCheckOutcome.GoodStart, afterFirstFailure.Outcome);
        Assert.Equal(1, afterFirstFailure.NextPendingFailures);
        Assert.False(afterFirstFailure.RemoveAppMarker);

        var afterSecondFailure = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 0,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.AppOwned,
            isPostFallbackRecreatedWindow: true);

        Assert.Equal(RenderCheckOutcome.GoodStart, afterSecondFailure.Outcome);
        Assert.Equal(0, afterSecondFailure.NextPendingFailures);
        Assert.False(afterSecondFailure.RemoveAppMarker);
    }

    [Fact]
    public void NeverOverwritesExternalMarkerEvenIfFallbackAllowed()
    {
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: true,
            secondEnv: HealthyEnv,
            secondCaptureBlank: true,
            currentPendingFailures: 1,
            fallbackAllowed: true,
            markerKind: RenderMarkerKind.External,
            isPostFallbackRecreatedWindow: false);

        Assert.False(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
    }

    [Fact]
    public void ClassifyMarkerDistinguishesAppOwnedFromExternal()
    {
        Assert.Equal(RenderMarkerKind.None, RenderHealthPolicy.ClassifyMarker(exists: false, content: null));
        Assert.Equal(RenderMarkerKind.AppOwned, RenderHealthPolicy.ClassifyMarker(exists: true, content: RenderHealthPolicy.AppMarkerContent));
        Assert.Equal(
            RenderMarkerKind.AppOwned,
            RenderHealthPolicy.ClassifyMarker(exists: true, content: "Hardware rendering gave a blank window; delete this file to retry."));
        Assert.Equal(RenderMarkerKind.External, RenderHealthPolicy.ClassifyMarker(exists: true, content: "visual-qa"));
        Assert.Equal(RenderMarkerKind.External, RenderHealthPolicy.ClassifyMarker(exists: true, content: ""));
        Assert.Equal(RenderMarkerKind.External, RenderHealthPolicy.ClassifyMarker(exists: true, content: "user-override"));
        Assert.Equal(RenderMarkerKind.External, RenderHealthPolicy.ClassifyMarker(exists: true, content: null));
    }

    [Fact]
    public void PendingFailuresJsonRoundTripsAndHandlesMalformedInput()
    {
        Assert.Equal(0, RenderHealthPolicy.ParsePendingFailures(null));
        Assert.Equal(0, RenderHealthPolicy.ParsePendingFailures(""));
        Assert.Equal(0, RenderHealthPolicy.ParsePendingFailures("not-json"));
        Assert.Equal(0, RenderHealthPolicy.ParsePendingFailures("""{"consecutiveBlankStarts":-3}"""));

        var json = RenderHealthPolicy.SerializePendingFailures(1);
        Assert.Equal(1, RenderHealthPolicy.ParsePendingFailures(json));
    }

    [Fact]
    public void PersistenceFlowHandlesTwoConsecutiveFailuresAndSelfHealsOnlyAppMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-health-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);

            // 1st failed start: pending=1, no marker written.
            var firstFail = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: true,
                HealthyEnv,
                secondCaptureBlank: true,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: true,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            RenderHealth.ApplyPersistence(paths, firstFail);

            Assert.Equal(1, RenderHealth.ReadPendingFailures(paths));
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));

            // 2nd consecutive failed start: writes app-owned marker, clears pending count.
            var secondFail = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: true,
                HealthyEnv,
                secondCaptureBlank: true,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: true,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            RenderHealth.ApplyPersistence(paths, secondFail);

            Assert.Equal(0, RenderHealth.ReadPendingFailures(paths));
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal(RenderMarkerKind.AppOwned, RenderHealth.InspectMarker(paths));

            // Subsequent good start: removes app-owned marker.
            var goodStart = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: false,
                null,
                null,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: false,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            RenderHealth.ApplyPersistence(paths, goodStart);

            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));

            // User/external marker is never deleted on good start.
            File.WriteAllText(RenderHealth.MarkerFile(paths), "visual-qa");
            Assert.Equal(RenderMarkerKind.External, RenderHealth.InspectMarker(paths));

            var goodWithExternal = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: false,
                null,
                null,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: false,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            RenderHealth.ApplyPersistence(paths, goodWithExternal);

            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal("visual-qa", File.ReadAllText(RenderHealth.MarkerFile(paths)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
