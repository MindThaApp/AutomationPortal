using System.IO;
using System.Threading;
using System.Xml.Linq;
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
        Assert.Equal(RenderHealthPolicy.FailuresBeforeMarker, decision.NextPendingFailures);
        Assert.Equal(0, RenderHealthPolicy.ResolvePendingFailuresForStateWrite(decision, markerWritten: true, markerSkippedExternal: false));
        Assert.Equal(RenderHealthPolicy.FailuresBeforeMarker, RenderHealthPolicy.ResolvePendingFailuresForStateWrite(decision, markerWritten: false, markerSkippedExternal: false));
        Assert.True(decision.SwitchToSoftwareInSession);
        Assert.True(decision.RecreateWindow);
        Assert.True(decision.WriteAppMarker);
        Assert.False(decision.RemoveAppMarker);
        Assert.True(decision.ShouldPersistState);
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
    public void GoodStartInSoftwareModePreservesAppAndExternalMarkers()
    {
        var withAppMarker = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 0,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.AppOwned,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, withAppMarker.Outcome);
        Assert.Equal(0, withAppMarker.NextPendingFailures);
        Assert.False(withAppMarker.SwitchToSoftwareInSession);
        Assert.False(withAppMarker.RecreateWindow);
        Assert.False(withAppMarker.WriteAppMarker);
        Assert.False(withAppMarker.RemoveAppMarker);

        var withExternalMarker = RenderHealthPolicy.Evaluate(
            firstEnv: HealthyEnv,
            firstCaptureBlank: false,
            secondEnv: null,
            secondCaptureBlank: null,
            currentPendingFailures: 1,
            fallbackAllowed: false,
            markerKind: RenderMarkerKind.External,
            isPostFallbackRecreatedWindow: false);

        Assert.Equal(RenderCheckOutcome.GoodStart, withExternalMarker.Outcome);
        Assert.Equal(1, withExternalMarker.NextPendingFailures);
        Assert.False(withExternalMarker.RemoveAppMarker);
        Assert.False(withExternalMarker.WriteAppMarker);
    }

    [Fact]
    public void GoodStartInHardwareModeClearsPendingCountWithoutRemovingExternalMarker()
    {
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
    public void PersistenceFlowKeepsAppMarkerAcrossSoftwareLaunchesAndRetriesOnlyOnVersionDriverOrSettingsReset()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-health-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);
            const string appV1 = "1.0.13.0";
            const string appV2 = "1.0.14.0";
            const string drvV1 = "32.0.21045.35002";
            const string drvV2 = "32.0.21050.1000";

            // 1st failed start: pending=1, no marker written, versions stored.
            var firstFail = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: true,
                HealthyEnv,
                secondCaptureBlank: true,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: true,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            var r1 = RenderHealth.ApplyPersistence(paths, firstFail, appV1, drvV1);
            Assert.True(r1.StateWriteSucceeded);

            var s1 = RenderHealth.ReadState(paths).State;
            Assert.Equal(1, s1.ConsecutiveBlankStarts);
            Assert.Equal(appV1, s1.AppVersion);
            Assert.Equal(drvV1, s1.GraphicsDriverVersion);
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));

            // 2nd consecutive failed start: writes app-owned marker, clears pending count, stores both versions.
            var secondFail = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: true,
                HealthyEnv,
                secondCaptureBlank: true,
                RenderHealth.ReadPendingFailures(paths),
                fallbackAllowed: true,
                RenderHealth.InspectMarker(paths),
                isPostFallbackRecreatedWindow: false);
            var r2 = RenderHealth.ApplyPersistence(paths, secondFail, appV1, drvV1);
            Assert.True(r2.StateWriteSucceeded);
            Assert.Equal(RenderMarkerWriteResult.Written, r2.MarkerWrite);

            var s2 = RenderHealth.ReadState(paths).State;
            Assert.Equal(0, s2.ConsecutiveBlankStarts);
            Assert.Equal(appV1, s2.AppVersion);
            Assert.Equal(drvV1, s2.GraphicsDriverVersion);
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal(RenderMarkerKind.AppOwned, RenderHealth.InspectMarker(paths));

            // Subsequent launches with same app + driver version stay in software mode even after good starts.
            for (var launch = 3; launch <= 6; launch++)
            {
                var logs = new List<string>();
                var sw = false;
                RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvV1, () => sw = true, logs.Add);
                Assert.True(sw, $"Launch {launch} should stay on software mode");
                Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));

                var goodStart = RenderHealthPolicy.Evaluate(
                    HealthyEnv,
                    firstCaptureBlank: false,
                    null,
                    null,
                    RenderHealth.ReadPendingFailures(paths),
                    fallbackAllowed: false,
                    RenderHealth.InspectMarker(paths),
                    isPostFallbackRecreatedWindow: false);
                RenderHealth.ApplyPersistence(paths, goodStart, appV1, drvV1, logs.Add);

                Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
            }

            // App version change clears app marker and retries hardware.
            {
                var logs = new List<string>();
                var sw = false;
                RenderHealth.ApplyRememberedMode(paths, () => appV2, () => drvV1, () => sw = true, logs.Add);
                Assert.False(sw);
                Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
                Assert.Contains(logs, l => l.Contains("app version", StringComparison.OrdinalIgnoreCase));
            }

            // Fail twice again under appV2 + drvV1, then verify graphics driver change retries hardware.
            for (var i = 0; i < 2; i++)
            {
                var fail = RenderHealthPolicy.Evaluate(
                    HealthyEnv, true, HealthyEnv, true,
                    RenderHealth.ReadPendingFailures(paths), true, RenderHealth.InspectMarker(paths), false);
                RenderHealth.ApplyPersistence(paths, fail, appV2, drvV1);
            }
            Assert.Equal(RenderMarkerKind.AppOwned, RenderHealth.InspectMarker(paths));

            {
                var logs = new List<string>();
                var sw = false;
                RenderHealth.ApplyRememberedMode(paths, () => appV2, () => drvV2, () => sw = true, logs.Add);
                Assert.False(sw);
                Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
                Assert.Contains(logs, l => l.Contains("driver", StringComparison.OrdinalIgnoreCase));
            }

            // Fail twice again, then user picks "Try hardware drawing again" in Settings.
            for (var i = 0; i < 2; i++)
            {
                var fail = RenderHealthPolicy.Evaluate(
                    HealthyEnv, true, HealthyEnv, true,
                    RenderHealth.ReadPendingFailures(paths), true, RenderHealth.InspectMarker(paths), false);
                RenderHealth.ApplyPersistence(paths, fail, appV2, drvV2);
            }
            Assert.Equal(RenderMarkerKind.AppOwned, RenderHealth.InspectMarker(paths));

            var resetLogs = new List<string>();
            var resetResult = RenderHealth.TryResetToHardware(paths, () => appV2, () => drvV2, resetLogs.Add);
            Assert.True(resetResult.Succeeded);
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal(0, RenderHealth.ReadPendingFailures(paths));

            // User/external marker is never deleted by startup version/driver changes or Settings reset.
            File.WriteAllText(RenderHealth.MarkerFile(paths), "visual-qa");
            Assert.Equal(RenderMarkerKind.External, RenderHealth.InspectMarker(paths));

            var extSw = false;
            RenderHealth.ApplyRememberedMode(paths, () => "9.9.9.0", () => "99.0.0.0", () => extSw = true, _ => { });
            Assert.True(extSw);
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal("visual-qa", File.ReadAllText(RenderHealth.MarkerFile(paths)));

            var extReset = RenderHealth.TryResetToHardware(paths, () => "9.9.9.0", () => "99.0.0.0", _ => { });
            Assert.False(extReset.Succeeded);
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void StateJsonRoundTripsAppAndGraphicsDriverVersionsAndResetsEffectivePendingOnChange()
    {
        var json = RenderHealthPolicy.SerializeState(new RenderHealthState(1, "1.0.13.0", "32.0.21045.35002"));
        Assert.True(RenderHealthPolicy.TryParseState(json, out var parsed));
        Assert.Equal(1, parsed.ConsecutiveBlankStarts);
        Assert.Equal("1.0.13.0", parsed.AppVersion);
        Assert.Equal("32.0.21045.35002", parsed.GraphicsDriverVersion);

        Assert.False(RenderHealthPolicy.TryParseState("not-json", out var damaged));
        Assert.Equal(0, damaged.ConsecutiveBlankStarts);

        Assert.Equal(1, RenderHealthPolicy.EffectivePendingFailures(parsed, "1.0.13.0", "32.0.21045.35002"));
        Assert.Equal(0, RenderHealthPolicy.EffectivePendingFailures(parsed, "1.0.14.0", "32.0.21045.35002"));
        Assert.Equal(0, RenderHealthPolicy.EffectivePendingFailures(parsed, "1.0.13.0", "32.0.21050.1000"));
    }

    [Fact]
    public void StartupDecisionHandlesUnreadableStateAndLegacyMarkersSafely()
    {
        var state = new RenderHealthState(0, "1.0.13.0", "32.0.21045.35002");

        var unreadable = RenderHealthPolicy.DecideStartupMode(
            RenderMarkerKind.AppOwned,
            RenderHealthPolicy.AppMarkerContent,
            stateUnreadable: true,
            state: new RenderHealthState(0),
            currentAppVersion: "1.0.14.0",
            currentGraphicsDriverVersion: "33.0.0.0");
        Assert.True(unreadable.UseSoftwareMode);
        Assert.Equal(StartupMarkerAction.KeepSoftwareMode, unreadable.MarkerAction);

        var legacy = RenderHealthPolicy.DecideStartupMode(
            RenderMarkerKind.AppOwned,
            "Hardware rendering gave a blank window; delete this file to retry.",
            stateUnreadable: false,
            state: new RenderHealthState(0),
            currentAppVersion: "1.0.13.0",
            currentGraphicsDriverVersion: "32.0.21045.35002");
        Assert.False(legacy.UseSoftwareMode);
        Assert.Equal(StartupMarkerAction.ClearAppMarkerAndTryHardware, legacy.MarkerAction);
    }

    [Fact]
    public void OrchestrationRearmsAfterSkippedOrInconclusiveChecksUntilJudged()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-rearm-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);

            var timers = new FakeTimerScheduler();
            var logs = new List<string>();
            var env = HealthyEnv with { SessionUnlocked = false };
            var isBlank = false;
            var tryCaptureOk = true;
            var readyForCheck = true;
            var recreateCount = 0;

            var watcher = new RenderHealthWatcher(
                paths,
                isWindowReadyForCheck: () => readyForCheck,
                captureEnvironment: () => env,
                tryIsBlank: (out bool b) => { b = isBlank; return tryCaptureOk; },
                startTimer: timers.Start,
                isFallbackAllowed: () => true,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => recreateCount++,
                getAppVersion: () => "1.0.13.0",
                getGraphicsDriverVersion: () => "32.0",
                log: logs.Add);

            // Start while locked -> skipped at 3s, remains unjudged.
            watcher.Start();
            Assert.Equal(1, timers.ActiveCount);
            timers.FireNext();
            Assert.Equal(0, timers.ActiveCount);
            Assert.False(watcher.IsJudged);
            Assert.Equal(0, recreateCount);

            // Trigger while still not visible -> ignored.
            readyForCheck = false;
            watcher.NotifyMaybeReady();
            Assert.Equal(0, timers.ActiveCount);

            // Window becomes visible & session unlocks -> re-arms!
            readyForCheck = true;
            env = HealthyEnv;
            isBlank = true;
            tryCaptureOk = false; // Capture unavailable on first try -> inconclusive!
            watcher.NotifyMaybeReady();
            Assert.Equal(1, timers.ActiveCount);
            // Calling NotifyMaybeReady again while in-flight must not schedule a duplicate timer.
            watcher.NotifyMaybeReady();
            Assert.Equal(1, timers.ActiveCount);

            timers.FireNext();
            Assert.False(watcher.IsJudged);
            Assert.Equal(0, timers.ActiveCount);

            // Re-arms again: first capture blank, then pause, then second capture inconclusive (minimized).
            tryCaptureOk = true;
            isBlank = true;
            watcher.NotifyMaybeReady();
            Assert.Equal(1, timers.ActiveCount);
            timers.FireNext(); // 1st capture blank -> schedules repeat pause
            Assert.Equal(1, timers.ActiveCount);
            Assert.False(watcher.IsJudged);

            env = HealthyEnv with { WindowMinimized = true };
            timers.FireNext(); // 2nd capture skipped -> remains unjudged
            Assert.False(watcher.IsJudged);
            Assert.Equal(0, timers.ActiveCount);

            // Window restored -> re-arms, paints OK -> judged GoodStart!
            env = HealthyEnv;
            isBlank = false;
            watcher.NotifyMaybeReady();
            Assert.Equal(1, timers.ActiveCount);
            timers.FireNext();
            Assert.True(watcher.IsJudged);
            Assert.Equal(0, timers.ActiveCount);

            // Subsequent NotifyMaybeReady calls after judged do nothing.
            watcher.NotifyMaybeReady();
            Assert.Equal(0, timers.ActiveCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OrchestrationRereadsStateAfterPauseCancelsOnCloseAndRecreatesOnlyOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-orch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);

            // 1) State changed during the 1s pause is re-read before deciding.
            var timers = new FakeTimerScheduler();
            var logs = new List<string>();
            var fallbackCalls = 0;
            var watcher1 = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = true; return true; },
                timers.Start,
                () => true,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => fallbackCalls++,
                () => "1.0.13.0",
                () => "32.0",
                logs.Add);

            watcher1.Start();
            timers.FireNext(); // 1st capture blank -> pause starts.

            // Simulate state file now holding 1 failure from an earlier/concurrent update before pause ends.
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(1, "1.0.13.0", "32.0")));

            timers.FireNext(); // 2nd capture blank -> reads 1, hits 2/2, writes marker, recreates once!
            Assert.True(watcher1.IsJudged);
            Assert.Equal(1, fallbackCalls);
            Assert.Equal(RenderMarkerKind.AppOwned, RenderHealth.InspectMarker(paths));

            // 2) Post-fallback recreated window: good start does not remove marker; blank start never recreates again.
            var timers2 = new FakeTimerScheduler();
            var logs2 = new List<string>();
            var fallbackCalls2 = 0;
            var watcher2 = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = true; return true; },
                timers2.Start,
                () => false,
                isPostFallbackRecreatedWindow: true,
                onFallbackToSoftware: () => fallbackCalls2++,
                () => "1.0.13.0",
                () => "32.0",
                logs2.Add);

            watcher2.Start();
            timers2.FireNext();
            timers2.FireNext();
            Assert.True(watcher2.IsJudged);
            Assert.Equal(0, fallbackCalls2);
            Assert.Contains(logs2, l => l.Contains("still blank with software rendering", StringComparison.OrdinalIgnoreCase));

            // 3) Close during the repeat pause cancels cleanly and does not recreate or write state.
            File.Delete(RenderHealth.MarkerFile(paths));
            File.Delete(RenderHealth.StateFile(paths));
            var timers3 = new FakeTimerScheduler();
            var fallbackCalls3 = 0;
            var watcher3 = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = true; return true; },
                timers3.Start,
                () => true,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => fallbackCalls3++,
                () => "1.0.13.0",
                () => "32.0",
                _ => { });

            watcher3.Start();
            timers3.FireNext(); // 1st capture blank -> pause starts
            watcher3.Close();
            timers3.FireAllEvenIfDisposed();
            Assert.False(watcher3.IsJudged);
            Assert.Equal(0, fallbackCalls3);
            Assert.False(File.Exists(RenderHealth.StateFile(paths)));
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LockedStateAndMarkerFilesLogRealFailureWithoutFalseSuccessMessages()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);

            // Lock render-health.json exclusively so writing pending=1 fails.
            File.WriteAllText(RenderHealth.StateFile(paths), "{}");
            using (var lockState = new FileStream(RenderHealth.StateFile(paths), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var timers = new FakeTimerScheduler();
                var logs = new List<string>();
                var watcher = new RenderHealthWatcher(
                    paths,
                    () => true,
                    () => HealthyEnv,
                    (out bool b) => { b = true; return true; },
                    timers.Start,
                    () => true,
                    isPostFallbackRecreatedWindow: false,
                    onFallbackToSoftware: () => { },
                    () => "1.0.13.0",
                    () => "32.0",
                    logs.Add);

                watcher.Start();
                timers.FireNext();
                timers.FireNext();

                Assert.DoesNotContain(logs, l => l.Contains("Recorded failed start (1/2", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(logs, l => l.Contains("Failed", StringComparison.OrdinalIgnoreCase) || l.Contains("could not", StringComparison.OrdinalIgnoreCase));
            }

            // Lock software-render marker with FileShare.None (unreadable) -> must stay in software mode and log read error honestly.
            File.WriteAllText(RenderHealth.MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(0, "1.0.13.0", "32.0")));
            using (var lockMarker = new FileStream(RenderHealth.MarkerFile(paths), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var startupLogs = new List<string>();
                var sw = false;
                RenderHealth.ApplyRememberedMode(paths, () => "1.0.14.0", () => "32.0", () => sw = true, startupLogs.Add);

                Assert.True(sw);
                Assert.Contains(startupLogs, l => l.Contains("could not be read", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(startupLogs, l => l.Contains("custom software-render", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(startupLogs, l => l.Contains("Cleared automatic software-rendering marker", StringComparison.OrdinalIgnoreCase));

                var resetLogs = new List<string>();
                var reset = RenderHealth.TryResetToHardware(paths, () => "1.0.14.0", () => "32.0", resetLogs.Add);
                Assert.False(reset.Succeeded);
                Assert.Contains(resetLogs, l => l.Contains("could not be read", StringComparison.OrdinalIgnoreCase));
            }

            // Lock software-render marker with FileShare.Read (readable, delete fails) -> must stay in software mode and log delete failure.
            using (var lockMarkerDelete = new FileStream(RenderHealth.MarkerFile(paths), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var startupLogs = new List<string>();
                var sw = false;
                RenderHealth.ApplyRememberedMode(paths, () => "1.0.14.0", () => "32.0", () => sw = true, startupLogs.Add);

                Assert.True(sw);
                Assert.Contains(startupLogs, l => l.Contains("Failed to remove software-rendering marker", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(startupLogs, l => l.Contains("Cleared automatic software-rendering marker", StringComparison.OrdinalIgnoreCase));

                var resetLogs = new List<string>();
                var reset = RenderHealth.TryResetToHardware(paths, () => "1.0.14.0", () => "32.0", resetLogs.Add);
                Assert.False(reset.Succeeded);
                Assert.Contains(resetLogs, l => l.Contains("Failed to remove software-rendering marker", StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SettingsHardwareDrawingUiModelHasHonestDistinctStatesAndButtonState()
    {
        var hardware = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: false, isSoftwareModeActive: false);
        var appMarker = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.AppOwned, fellBackThisSession: false, isSoftwareModeActive: true);
        var sessionFallback = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: true, isSoftwareModeActive: true);
        var externalMarker = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.External, fellBackThisSession: false, isSoftwareModeActive: true);

        Assert.Equal(HardwareDrawingStatusKind.HardwareActive, hardware.Kind);
        Assert.False(hardware.CanRetryHardware);
        Assert.False(string.IsNullOrWhiteSpace(hardware.ButtonTooltip));

        Assert.Equal(HardwareDrawingStatusKind.SoftwareFromAppMarker, appMarker.Kind);
        Assert.True(appMarker.CanRetryHardware);
        Assert.False(string.IsNullOrWhiteSpace(appMarker.ButtonTooltip));

        Assert.Equal(HardwareDrawingStatusKind.SoftwareThisSession, sessionFallback.Kind);
        Assert.True(sessionFallback.CanRetryHardware);
        Assert.False(string.IsNullOrWhiteSpace(sessionFallback.ButtonTooltip));

        Assert.Equal(HardwareDrawingStatusKind.SoftwareFromExternalMarker, externalMarker.Kind);
        Assert.False(externalMarker.CanRetryHardware);
        Assert.False(string.IsNullOrWhiteSpace(externalMarker.ButtonTooltip));

        var statuses = new[] { hardware.StatusText, appMarker.StatusText, sessionFallback.StatusText, externalMarker.StatusText };
        Assert.All(statuses, s => Assert.False(string.IsNullOrWhiteSpace(s)));
        Assert.Equal(4, statuses.Distinct().Count());
    }

    [Fact]
    public void SettingsPageExposesTryHardwareDrawingAgainAndDriverProbeIsSafe()
    {
        Assert.Equal("Try hardware drawing again", Strings.Get("SettingsPage_TryHardwareDrawingAgain"));
        Assert.Equal(SettingsSection.Advanced, SettingsLayout.SectionOf(Strings.Get("SettingsPage_HardwareDrawingTitle")));

        string? xaml = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml");
            if (File.Exists(path)) { xaml = File.ReadAllText(path); break; }
        }
        Assert.NotNull(xaml);
        Assert.Contains("x:Name=\"TryHardwareDrawingButton\"", xaml);
        Assert.Contains("{local:Str SettingsPage_TryHardwareDrawingAgain}", xaml);
        Assert.Contains("x:Name=\"HardwareDrawingStatusText\"", xaml);
        Assert.Contains("AutomationProperties.Name=\"{local:Str SettingsPage_HardwareDrawingTitle}\"", xaml);

        var appVersion = RenderHealth.GetAppVersion();
        Assert.False(string.IsNullOrWhiteSpace(appVersion));
        _ = RenderHealth.GetGraphicsDriverVersion();
    }

    [Fact]
    public void HardwareRetryPromptMentionsRestartRunningShortcutsAndUnkeptDrafts()
    {
        var plain = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 0, hasUnkeptDraft: false, offerAtNextStart: true);
        Assert.Equal("Try hardware drawing again", plain.Title);
        Assert.Equal("Restart now", plain.RestartNowText);
        Assert.Equal("At the next start", plain.AtNextStartText);
        Assert.Equal("Cancel", plain.CancelText);
        Assert.False(plain.CancelIsDefault);
        Assert.Contains("restart", plain.Message, StringComparison.OrdinalIgnoreCase);

        var oneRunning = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 1, hasUnkeptDraft: false, offerAtNextStart: true);
        Assert.True(oneRunning.CancelIsDefault);
        Assert.Contains("1 shortcut is running", oneRunning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stop it", oneRunning.Message, StringComparison.OrdinalIgnoreCase);

        var manyRunning = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 3, hasUnkeptDraft: false, offerAtNextStart: true);
        Assert.True(manyRunning.CancelIsDefault);
        Assert.Contains("3 shortcuts are running", manyRunning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stop them", manyRunning.Message, StringComparison.OrdinalIgnoreCase);

        var draftOnly = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 0, hasUnkeptDraft: true, offerAtNextStart: true);
        Assert.True(draftOnly.CancelIsDefault);
        Assert.Contains("unkept draft", draftOnly.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("save it", draftOnly.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("At the next start", draftOnly.AtNextStartText);

        var both = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 2, hasUnkeptDraft: true, offerAtNextStart: true);
        Assert.True(both.CancelIsDefault);
        Assert.Contains("2 shortcuts", both.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unkept draft", both.Message, StringComparison.OrdinalIgnoreCase);

        var restartOnly = RenderHealthPolicy.BuildHardwareRetryPrompt(runningCount: 0, hasUnkeptDraft: true, offerAtNextStart: false);
        Assert.Null(restartOnly.AtNextStartText);
        Assert.True(restartOnly.CancelIsDefault);
        Assert.Contains("save it", restartOnly.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SettingsPageAsksBeforeResettingAndGermanExternalTipUsesFormalSie()
    {
        var repoRoot = FindRepoRoot();
        var cs = File.ReadAllText(Path.Combine(repoRoot, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml.cs"));
        var askIdx = cs.IndexOf("Prompts.AskHardwareRetryAsync", StringComparison.Ordinal);
        var cancelIdx = cs.IndexOf("choice == HardwareRetryChoice.Cancel", StringComparison.Ordinal);
        var resetIdx = cs.IndexOf("RenderHealth.TryResetToHardware", StringComparison.Ordinal);
        Assert.True(askIdx > 0 && cancelIdx > askIdx && resetIdx > cancelIdx, "SettingsPage must ask and honor Cancel before resetting marker/state.");

        var deDoc = XDocument.Load(Path.Combine(repoRoot, "src", "AutomationPortal.App", "Strings.de.resx"));
        var deTip = deDoc.Root!.Elements("data")
            .First(e => (string?)e.Attribute("name") == "SettingsPage_SoftwareDrawingExternalMarker_Tip")
            .Element("value")!.Value;
        Assert.StartsWith("Entfernen Sie", deTip, StringComparison.Ordinal);
    }

    [Fact]
    public void SoftwareGoodStartDoesNotOverwriteStoredDriverVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-should1-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);
            const string appV1 = "1.0.13.0";
            const string drvD1 = "10DE:2684=32.0.1.0";
            const string drvD2 = "10DE:2684=32.0.2.0";

            File.WriteAllText(RenderHealth.MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(0, appV1, drvD1)));

            // Software good start while driver updated to D2 in the background must keep D1 on disk.
            var swGood = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: false,
                secondEnv: null,
                secondCaptureBlank: null,
                currentPendingFailures: 0,
                fallbackAllowed: false,
                markerKind: RenderMarkerKind.AppOwned,
                isPostFallbackRecreatedWindow: false);
            Assert.False(swGood.ShouldPersistState);
            RenderHealth.ApplyPersistence(paths, swGood, appV1, drvD2);

            var storedAfterSwGood = RenderHealth.ReadState(paths).State;
            Assert.Equal(drvD1, storedAfterSwGood.GraphicsDriverVersion);

            // Post-fallback recreated window good start also leaves stored versions untouched.
            var recreatedGood = RenderHealthPolicy.Evaluate(
                HealthyEnv,
                firstCaptureBlank: false,
                secondEnv: null,
                secondCaptureBlank: null,
                currentPendingFailures: 0,
                fallbackAllowed: false,
                markerKind: RenderMarkerKind.AppOwned,
                isPostFallbackRecreatedWindow: true);
            Assert.False(recreatedGood.ShouldPersistState);
            RenderHealth.ApplyPersistence(paths, recreatedGood, appV1, drvD2);
            Assert.Equal(drvD1, RenderHealth.ReadState(paths).State.GraphicsDriverVersion);

            // Next start sees D1 -> D2 change, removes marker, and tries hardware!
            var sw = false;
            RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvD2, () => sw = true, _ => { });
            Assert.False(sw);
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AppMarkerWithMissingVersionsRepairsBaselineOnceAndRetriesOnNextUpdate()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-should2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);
            const string appV1 = "1.0.13.0";
            const string drvV1 = "10DE:2684=32.0.1.0";
            const string drvV2 = "10DE:2684=32.0.2.0";

            // 1) App marker present, state file missing -> stores current baseline once, stays in software mode, retries on next update.
            File.WriteAllText(RenderHealth.MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            var sw1 = false;
            RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvV1, () => sw1 = true, _ => { });
            Assert.True(sw1);
            var repaired1 = RenderHealth.ReadState(paths).State;
            Assert.Equal(appV1, repaired1.AppVersion);
            Assert.Equal(drvV1, repaired1.GraphicsDriverVersion);

            var swAfterUpdate = false;
            RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvV2, () => swAfterUpdate = true, _ => { });
            Assert.False(swAfterUpdate);
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));

            // 2) App marker present, state has app version only (driver null) -> fills only missing driver version.
            File.WriteAllText(RenderHealth.MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(0, "1.0.12.0", null)));
            var sw2 = false;
            // Note: keep currentAppVersion equal to stored "1.0.12.0" so only missing driver is repaired.
            RenderHealth.ApplyRememberedMode(paths, () => "1.0.12.0", () => drvV1, () => sw2 = true, _ => { });
            Assert.True(sw2);
            var repaired2 = RenderHealth.ReadState(paths).State;
            Assert.Equal("1.0.12.0", repaired2.AppVersion);
            Assert.Equal(drvV1, repaired2.GraphicsDriverVersion);

            // 3) Locked state file remains untouched and keeps software mode.
            const string lockedOriginal = """{"consecutiveBlankStarts":0,"appVersion":"1.0.12.0"}""";
            File.WriteAllText(RenderHealth.StateFile(paths), lockedOriginal);
            using (var lockStream = new FileStream(RenderHealth.StateFile(paths), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var swLocked = false;
                RenderHealth.ApplyRememberedMode(paths, () => "1.0.99.0", () => drvV2, () => swLocked = true, _ => { });
                Assert.True(swLocked);
            }
            Assert.Equal(lockedOriginal, File.ReadAllText(RenderHealth.StateFile(paths)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BlockedMarkerKeepsPendingCountAtTwoAndEnablesSoftwareModeOnNextStart()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-render-should3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);
            // Block the software-render marker path with a directory so writing the marker file fails while state remains writable.
            Directory.CreateDirectory(RenderHealth.MarkerFile(paths));

            const string appV1 = "1.0.13.0";
            const string drvV1 = "10DE:2684=32.0.1.0";
            const string drvV2 = "10DE:2684=32.0.2.0";

            var fail1 = RenderHealthPolicy.Evaluate(HealthyEnv, true, HealthyEnv, true, 0, true, RenderMarkerKind.None, false);
            var p1 = RenderHealth.ApplyPersistence(paths, fail1, appV1, drvV1);
            Assert.True(p1.StateWriteSucceeded);
            Assert.Equal(1, RenderHealth.ReadPendingFailures(paths));

            var fail2 = RenderHealthPolicy.Evaluate(HealthyEnv, true, HealthyEnv, true, RenderHealth.ReadPendingFailures(paths), true, RenderMarkerKind.None, false);
            var p2 = RenderHealth.ApplyPersistence(paths, fail2, appV1, drvV1);
            Assert.Equal(RenderMarkerWriteResult.Failed, p2.MarkerWrite);
            Assert.True(p2.StateWriteSucceeded);
            Assert.Equal(2, RenderHealth.ReadPendingFailures(paths));

            // Subsequent launch with same app + driver sees count >= 2 and stays on software mode without a blank hardware start.
            var logs = new List<string>();
            var sw = false;
            RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvV1, () => sw = true, logs.Add);
            Assert.True(sw);
            Assert.Contains(logs, l => l.Contains("marker could not be saved", StringComparison.OrdinalIgnoreCase));

            // Settings UI sees failure state >= 2 and allows retrying.
            var ui = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: false, isSoftwareModeActive: true, hasFailureState: true);
            Assert.Equal(HardwareDrawingStatusKind.SoftwareFromAppMarker, ui.Kind);
            Assert.True(ui.CanRetryHardware);

            // Driver update clears the count and retries hardware.
            var swUpdated = false;
            RenderHealth.ApplyRememberedMode(paths, () => appV1, () => drvV2, () => swUpdated = true, _ => { });
            Assert.False(swUpdated);
            Assert.Equal(0, RenderHealth.ReadPendingFailures(paths));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GraphicsDriverComparisonAndUnionHandleDockingAndRemoteDesktop()
    {
        const string internalCard = "8086:A780=31.0.2.2";
        const string bothCards = "10DE:2684=32.0.1.1;8086:A780=31.0.2.2";
        const string internalUpdated = "8086:A780=31.0.3.0";
        const string bothAfterInternalUpdate = "10DE:2684=32.0.1.1;8086:A780=31.0.3.0";

        // Undocking an eGPU or leaving RDP (fewer adapters) is NOT a driver change.
        Assert.False(RenderHealthPolicy.GraphicsDriversDiffer(bothCards, internalCard));
        // Re-docking with the same driver is NOT a driver change.
        Assert.False(RenderHealthPolicy.GraphicsDriversDiffer(bothCards, bothCards));
        // First time an unseen adapter appears IS a driver change.
        Assert.True(RenderHealthPolicy.GraphicsDriversDiffer(internalCard, bothCards));
        // Updating a known adapter's driver even while the other is undocked IS a driver change.
        Assert.True(RenderHealthPolicy.GraphicsDriversDiffer(bothCards, internalUpdated));
        // Unknown / timed-out driver query is NOT a driver change.
        Assert.False(RenderHealthPolicy.GraphicsDriversDiffer(bothCards, null));

        // Union preserves previously seen adapters across undock/redock and updates changed ones.
        Assert.Equal(bothCards, RenderHealthPolicy.MergeGraphicsDriverVersions(bothCards, internalCard));
        Assert.Equal(bothCards, RenderHealthPolicy.MergeGraphicsDriverVersions(internalCard, bothCards));
        Assert.Equal(bothAfterInternalUpdate, RenderHealthPolicy.MergeGraphicsDriverVersions(bothCards, internalUpdated));
        Assert.Equal(bothCards, RenderHealthPolicy.MergeGraphicsDriverVersions(bothCards, null));

        var root = Path.Combine(Path.GetTempPath(), "ap-render-should4-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);
            File.WriteAllText(RenderHealth.MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(0, "1.0.13.0", bothCards)));

            // Undocked start stays in software mode and does not delete marker.
            var swUndocked = false;
            RenderHealth.ApplyRememberedMode(paths, () => "1.0.13.0", () => internalCard, () => swUndocked = true, _ => { });
            Assert.True(swUndocked);
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));

            // Re-docked start stays in software mode.
            var swRedocked = false;
            RenderHealth.ApplyRememberedMode(paths, () => "1.0.13.0", () => bothCards, () => swRedocked = true, _ => { });
            Assert.True(swRedocked);
            Assert.True(File.Exists(RenderHealth.MarkerFile(paths)));

            // Internal card driver update while undocked clears marker and preserves external card in stored union.
            var swDriverUpdated = false;
            RenderHealth.ApplyRememberedMode(paths, () => "1.0.13.0", () => internalUpdated, () => swDriverUpdated = true, _ => { });
            Assert.False(swDriverUpdated);
            Assert.False(File.Exists(RenderHealth.MarkerFile(paths)));
            Assert.Equal(bothAfterInternalUpdate, RenderHealth.ReadState(paths).State.GraphicsDriverVersion);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DriverQueryTimeoutReturnsNullWithoutHangingAndHealthyStartsSkipQuery()
    {
        // 1) Hung DXGI probe times out cleanly and returns null.
        using var gate = new ManualResetEventSlim(false);
        var timeoutLogs = new List<string>();
        var timedOutResult = RenderHealth.GetGraphicsDriverVersionWithTimeout(
            () => { gate.Wait(TimeSpan.FromSeconds(5)); return "10DE:2684=32.0.1.0"; },
            TimeSpan.FromMilliseconds(80),
            timeoutLogs.Add);
        gate.Set();
        Assert.Null(timedOutResult);
        Assert.Contains(timeoutLogs, l => l.Contains("timed out", StringComparison.OrdinalIgnoreCase));

        var root = Path.Combine(Path.GetTempPath(), "ap-render-should5-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AutomationPortalPaths.ForRoot(root);
            Directory.CreateDirectory(paths.LocalRoot);

            // 2) Healthy PC startup (no marker, no state) never invokes driver query.
            var startupQueries = 0;
            var swHealthy = false;
            RenderHealth.ApplyRememberedMode(
                paths,
                () => "1.0.13.0",
                () => { startupQueries++; return "10DE:2684=32.0.1.0"; },
                () => swHealthy = true,
                _ => { });
            Assert.False(swHealthy);
            Assert.Equal(0, startupQueries);

            // 3) Good start on healthy PC (no state file) never invokes driver query in watcher.
            var timers = new FakeTimerScheduler();
            var watcherQueries = 0;
            var watcherGood = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = false; return true; },
                timers.Start,
                () => true,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => { },
                () => "1.0.13.0",
                () => { watcherQueries++; return "10DE:2684=32.0.1.0"; },
                _ => { });
            watcherGood.Start();
            timers.FireNext();
            Assert.True(watcherGood.IsJudged);
            Assert.Equal(0, watcherQueries);

            // 4) Good start in software mode never invokes driver query even when state file exists.
            File.WriteAllText(RenderHealth.StateFile(paths), RenderHealthPolicy.SerializeState(new RenderHealthState(0, "1.0.13.0", "10DE:2684=32.0.1.0")));
            var timersSw = new FakeTimerScheduler();
            var swQueries = 0;
            var watcherSw = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = false; return true; },
                timersSw.Start,
                () => false,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => { },
                () => "1.0.13.0",
                () => { swQueries++; return "10DE:2684=32.0.1.0"; },
                _ => { });
            watcherSw.Start();
            timersSw.FireNext();
            Assert.True(watcherSw.IsJudged);
            Assert.Equal(0, swQueries);

            // 5) Failed start runs driver query asynchronously via scheduleDriverQuery; closing mid-query cancels cleanly.
            File.Delete(RenderHealth.StateFile(paths));
            var timersAsync = new FakeTimerScheduler();
            Action<string?>? pendingCallback = null;
            var fallbackCalls = 0;
            var watcherAsync = new RenderHealthWatcher(
                paths,
                () => true,
                () => HealthyEnv,
                (out bool b) => { b = true; return true; },
                timersAsync.Start,
                () => true,
                isPostFallbackRecreatedWindow: false,
                onFallbackToSoftware: () => fallbackCalls++,
                () => "1.0.13.0",
                () => "unused",
                _ => { },
                scheduleDriverQuery: cb => { pendingCallback = cb; return new FakeSubscription(); });
            watcherAsync.Start();
            timersAsync.FireNext();
            timersAsync.FireNext();
            Assert.NotNull(pendingCallback);
            Assert.False(watcherAsync.IsJudged);
            watcherAsync.Close();
            pendingCallback!("10DE:2684=32.0.1.0");
            Assert.False(watcherAsync.IsJudged);
            Assert.Equal(0, fallbackCalls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AllSevenHardwareDrawingUiStatesHaveDistinctNonEmptyTextsAndTooltips()
    {
        var hardware = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: false, isSoftwareModeActive: false, isHardwareAccelerated: true);
        var noAccel = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: false, isSoftwareModeActive: false, isHardwareAccelerated: false);
        var appMarker = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.AppOwned, fellBackThisSession: false, isSoftwareModeActive: true);
        var sessionFallback = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: true, isSoftwareModeActive: true);
        var untilRestart = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.None, fellBackThisSession: false, isSoftwareModeActive: true);
        var externalMarker = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.External, fellBackThisSession: false, isSoftwareModeActive: true);
        var unreadableMarker = RenderHealthPolicy.EvaluateHardwareDrawingUi(RenderMarkerKind.Unreadable, fellBackThisSession: false, isSoftwareModeActive: true, markerReadError: "Access denied");

        Assert.Equal(HardwareDrawingStatusKind.HardwareActive, hardware.Kind);
        Assert.False(hardware.CanRetryHardware);

        Assert.Equal(HardwareDrawingStatusKind.NoHardwareAcceleration, noAccel.Kind);
        Assert.False(noAccel.CanRetryHardware);

        Assert.Equal(HardwareDrawingStatusKind.SoftwareFromAppMarker, appMarker.Kind);
        Assert.True(appMarker.CanRetryHardware);

        Assert.Equal(HardwareDrawingStatusKind.SoftwareThisSession, sessionFallback.Kind);
        Assert.True(sessionFallback.CanRetryHardware);

        Assert.Equal(HardwareDrawingStatusKind.SoftwareUntilRestart, untilRestart.Kind);
        Assert.True(untilRestart.CanRetryHardware);
        Assert.DoesNotContain("blank window", untilRestart.StatusText, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HardwareDrawingStatusKind.SoftwareFromExternalMarker, externalMarker.Kind);
        Assert.False(externalMarker.CanRetryHardware);

        Assert.Equal(HardwareDrawingStatusKind.SoftwareFromUnreadableMarker, unreadableMarker.Kind);
        Assert.False(unreadableMarker.CanRetryHardware);
        Assert.Contains("Access denied", unreadableMarker.StatusText, StringComparison.Ordinal);

        var all = new[] { hardware, noAccel, appMarker, sessionFallback, untilRestart, externalMarker, unreadableMarker };
        Assert.All(all, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.StatusText));
            Assert.False(string.IsNullOrWhiteSpace(s.ButtonTooltip));
        });
        Assert.Equal(7, all.Select(s => s.StatusText).Distinct().Count());
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not find repository root.");
    }

    private sealed class FakeSubscription : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class FakeTimerScheduler
    {
        private sealed class Handle(FakeTimerScheduler owner, Action callback) : IDisposable
        {
            public bool Disposed { get; private set; }
            public void Fire() { if (!Disposed) { Disposed = true; owner._handles.Remove(this); callback(); } }
            public void ForceFire() => callback();
            public void Dispose() { Disposed = true; owner._handles.Remove(this); }
        }

        private readonly List<Handle> _handles = new();
        public int ActiveCount => _handles.Count(h => !h.Disposed);

        public IDisposable Start(TimeSpan _, Action callback)
        {
            var h = new Handle(this, callback);
            _handles.Add(h);
            return h;
        }

        public void FireNext()
        {
            var next = _handles.FirstOrDefault(h => !h.Disposed) ?? throw new InvalidOperationException("No active timer.");
            next.Fire();
        }

        public void FireAllEvenIfDisposed()
        {
            foreach (var h in _handles.ToArray()) h.ForceFire();
        }
    }
}
