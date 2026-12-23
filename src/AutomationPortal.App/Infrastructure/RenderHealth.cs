using System.Drawing;
using System.Drawing.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Microsoft.Win32;

namespace AutomationPortal.App.Infrastructure;

internal enum RenderMarkerWriteResult
{
    None,
    Written,
    SkippedExternal,
    Failed,
}

internal enum RenderMarkerRemoveResult
{
    None,
    Removed,
    NotPresentOrExternal,
    Failed,
}

internal sealed record RenderStateReadResult(
    bool Unreadable,
    bool Damaged,
    RenderHealthState State,
    string? Error);

internal sealed record RenderPersistenceResult(
    bool StateWriteAttempted,
    bool StateWriteSucceeded,
    string? StateWriteError,
    RenderMarkerWriteResult MarkerWrite,
    string? MarkerWriteError,
    RenderMarkerRemoveResult MarkerRemove,
    string? MarkerRemoveError);

internal sealed record RenderResetResult(bool Succeeded, string? Error);

internal delegate bool BlankCaptureProbe(out bool isBlank);

/// <summary>
/// Watches one main window's render health, re-arming skipped/inconclusive checks until a check is judged,
/// and applies persistence and software fallback cleanly.
/// </summary>
internal sealed class RenderHealthWatcher
{
    private readonly AutomationPortalPaths _paths;
    private readonly Func<bool> _isWindowReadyForCheck;
    private readonly Func<RenderCheckEnvironment> _captureEnvironment;
    private readonly BlankCaptureProbe _tryIsBlank;
    private readonly Func<TimeSpan, Action, IDisposable> _startTimer;
    private readonly Func<Action<string?>, IDisposable> _scheduleDriverQuery;
    private readonly Func<bool> _isFallbackAllowed;
    private readonly bool _isPostFallbackRecreatedWindow;
    private readonly Action _onFallbackToSoftware;
    private readonly Func<string?> _getAppVersion;
    private readonly Action<string> _log;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _repeatDelay;
    private readonly Action? _onJudged;

    private IDisposable? _activeTimer;
    private IDisposable? _activeDriverQuery;
    private bool _inFlight;
    private bool _closed;

    public bool IsJudged { get; private set; }

    public RenderHealthWatcher(
        AutomationPortalPaths paths,
        Func<bool> isWindowReadyForCheck,
        Func<RenderCheckEnvironment> captureEnvironment,
        BlankCaptureProbe tryIsBlank,
        Func<TimeSpan, Action, IDisposable> startTimer,
        Func<bool> isFallbackAllowed,
        bool isPostFallbackRecreatedWindow,
        Action onFallbackToSoftware,
        Func<string?> getAppVersion,
        Func<string?> getGraphicsDriverVersion,
        Action<string> log,
        TimeSpan? initialDelay = null,
        TimeSpan? repeatDelay = null,
        Action? onJudged = null,
        Func<Action<string?>, IDisposable>? scheduleDriverQuery = null)
    {
        _paths = paths;
        _isWindowReadyForCheck = isWindowReadyForCheck;
        _captureEnvironment = captureEnvironment;
        _tryIsBlank = tryIsBlank;
        _startTimer = startTimer;
        _isFallbackAllowed = isFallbackAllowed;
        _isPostFallbackRecreatedWindow = isPostFallbackRecreatedWindow;
        _onFallbackToSoftware = onFallbackToSoftware;
        _getAppVersion = getAppVersion;
        _log = log;
        _initialDelay = initialDelay ?? RenderHealth.InitialCheckDelay;
        _repeatDelay = repeatDelay ?? RenderHealth.RepeatCaptureDelay;
        _onJudged = onJudged;
        _scheduleDriverQuery = scheduleDriverQuery ?? (onComplete =>
        {
            onComplete(getGraphicsDriverVersion());
            return NoopDisposable.Instance;
        });
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    public void Start() => ScheduleInitialCheckIfNeeded();

    public void NotifyMaybeReady()
    {
        if (_closed || IsJudged || _inFlight) return;
        if (!_isWindowReadyForCheck()) return;
        ScheduleInitialCheckIfNeeded();
    }

    public void Close()
    {
        _closed = true;
        _inFlight = false;
        _activeTimer?.Dispose();
        _activeTimer = null;
        _activeDriverQuery?.Dispose();
        _activeDriverQuery = null;
    }

    private void ScheduleInitialCheckIfNeeded()
    {
        if (_closed || IsJudged || _inFlight) return;
        _inFlight = true;
        _activeTimer = _startTimer(_initialDelay, OnInitialTimerTick);
    }

    private void OnInitialTimerTick()
    {
        _activeTimer?.Dispose();
        _activeTimer = null;
        if (_closed || IsJudged)
        {
            _inFlight = false;
            return;
        }

        try
        {
            var firstEnv = _captureEnvironment();
            if (!firstEnv.CanTrustCapture)
            {
                _inFlight = false;
                _log("Render self-check skipped (" + RenderHealth.DescribeUntrustedEnvironment(firstEnv) + "); will retry when window is visible.");
                return;
            }

            if (!_tryIsBlank(out var firstBlank))
            {
                _inFlight = false;
                _log("Render self-check inconclusive (capture unavailable); will retry when window is visible.");
                return;
            }

            if (RenderHealthPolicy.DecideAfterFirstCapture(firstEnv, firstBlank) == FirstCaptureAction.GoodStart)
            {
                CompleteWithDecision(firstEnv, firstBlank, secondEnv: null, secondBlank: null);
                return;
            }

            _activeTimer = _startTimer(_repeatDelay, () => OnRepeatTimerTick(firstEnv, firstBlank));
        }
        catch (Exception ex)
        {
            _inFlight = false;
            _log("Render self-check failed: " + ex.Message);
        }
    }

    private void OnRepeatTimerTick(RenderCheckEnvironment firstEnv, bool firstBlank)
    {
        _activeTimer?.Dispose();
        _activeTimer = null;
        if (_closed || IsJudged)
        {
            _inFlight = false;
            return;
        }

        try
        {
            var secondEnv = _captureEnvironment();
            if (!secondEnv.CanTrustCapture)
            {
                _inFlight = false;
                _log("Render self-check repeat skipped (" + RenderHealth.DescribeUntrustedEnvironment(secondEnv) + "); will retry when window is visible.");
                return;
            }

            if (!_tryIsBlank(out var secondBlank))
            {
                _inFlight = false;
                _log("Render self-check repeat inconclusive (capture unavailable); will retry when window is visible.");
                return;
            }

            CompleteWithDecision(firstEnv, firstBlank, secondEnv, secondBlank);
        }
        catch (Exception ex)
        {
            _inFlight = false;
            _log("Render self-check failed: " + ex.Message);
        }
    }

    private void CompleteWithDecision(
        RenderCheckEnvironment firstEnv,
        bool firstBlank,
        RenderCheckEnvironment? secondEnv,
        bool? secondBlank)
    {
        var appVersion = _getAppVersion();
        var read = RenderHealth.ReadState(_paths, _log);
        var fallbackAllowed = _isFallbackAllowed();
        var markerKind = RenderHealth.InspectMarker(_paths, _log);
        var preliminaryPending = RenderHealthPolicy.EffectivePendingFailures(read.State, appVersion, currentGraphicsDriverVersion: null);
        var preliminaryDecision = RenderHealthPolicy.Evaluate(
            firstEnv,
            firstBlank,
            secondEnv,
            secondBlank,
            preliminaryPending,
            fallbackAllowed,
            markerKind,
            _isPostFallbackRecreatedWindow);

        var stateFileExists = File.Exists(RenderHealth.StateFile(_paths));
        var stateHasPendingOrDamage = !read.Unreadable && (read.State.ConsecutiveBlankStarts > 0 || read.Damaged);
        if (!RenderHealthPolicy.NeedsGraphicsDriverQueryAfterCheck(preliminaryDecision, stateFileExists, stateHasPendingOrDamage))
        {
            FinishDecision(firstEnv, firstBlank, secondEnv, secondBlank, appVersion, driverVersion: null, read, fallbackAllowed, markerKind);
            return;
        }

        _activeDriverQuery?.Dispose();
        _activeDriverQuery = _scheduleDriverQuery(driverVersion =>
        {
            _activeDriverQuery = null;
            if (_closed || IsJudged) return;
            var latestRead = RenderHealth.ReadState(_paths, _log);
            var latestMarker = RenderHealth.InspectMarker(_paths, _log);
            FinishDecision(firstEnv, firstBlank, secondEnv, secondBlank, appVersion, driverVersion, latestRead, _isFallbackAllowed(), latestMarker);
        });
    }

    private void FinishDecision(
        RenderCheckEnvironment firstEnv,
        bool firstBlank,
        RenderCheckEnvironment? secondEnv,
        bool? secondBlank,
        string? appVersion,
        string? driverVersion,
        RenderStateReadResult read,
        bool fallbackAllowed,
        RenderMarkerKind markerKind)
    {
        var effectivePending = RenderHealthPolicy.EffectivePendingFailures(read.State, appVersion, driverVersion);
        var decision = RenderHealthPolicy.Evaluate(
            firstEnv,
            firstBlank,
            secondEnv,
            secondBlank,
            effectivePending,
            fallbackAllowed,
            markerKind,
            _isPostFallbackRecreatedWindow);

        var persistence = RenderHealth.ApplyPersistence(_paths, decision, appVersion, driverVersion, _log);
        RenderHealth.LogDecisionOutcome(decision, persistence, _initialDelay, fallbackAllowed, _log);

        IsJudged = true;
        _inFlight = false;
        _onJudged?.Invoke();

        if (decision.Outcome == RenderCheckOutcome.FailedStart && decision.SwitchToSoftwareInSession && decision.RecreateWindow)
            _onFallbackToSoftware();
    }
}

/// <summary>
/// Detects a main window that is shown but paints nothing (a GPU driver that fails WPF's hardware path leaves only the backdrop color)
/// and falls back to software rendering, remembering that after two consecutive failed starts until the app or graphics driver updates
/// or the user retries from Settings.
/// </summary>
internal static class RenderHealth
{
    internal static readonly TimeSpan InitialCheckDelay = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan RepeatCaptureDelay = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan DriverQueryTimeout = TimeSpan.FromSeconds(2);
    private static bool _fellBackThisSession;

    internal static bool FellBackThisSession => _fellBackThisSession;
    internal static bool IsSoftwareModeActive => RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;

    internal static string MarkerFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "software-render");
    internal static string StateFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "render-health.json");

    public static void ApplyRememberedMode(AutomationPortalPaths paths) =>
        ApplyRememberedMode(
            paths,
            GetAppVersion,
            GetGraphicsDriverVersion,
            () => RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly,
            AppLog.Write);

    internal static void ApplyRememberedMode(
        AutomationPortalPaths paths,
        Func<string?> getAppVersion,
        Func<string?> getGraphicsDriverVersion,
        Action setSoftwareMode,
        Action<string> log,
        TimeSpan? driverQueryTimeout = null)
    {
        var (markerKind, markerContent, markerReadError) = InspectMarkerWithContent(paths, log);
        if (markerKind == RenderMarkerKind.Unreadable)
        {
            setSoftwareMode();
            log("Software rendering is on (software-render marker file could not be read: " + markerReadError + ").");
            return;
        }

        if (markerKind == RenderMarkerKind.External)
        {
            setSoftwareMode();
            log("Software rendering is on (custom software-render marker file is present).");
            return;
        }

        var stateFile = StateFile(paths);
        if (markerKind == RenderMarkerKind.None && !File.Exists(stateFile))
            return;

        var stateRead = ReadState(paths, log);
        if (markerKind == RenderMarkerKind.None
            && (stateRead.Unreadable || stateRead.State.ConsecutiveBlankStarts < RenderHealthPolicy.FailuresBeforeMarker))
        {
            return;
        }

        if (markerKind == RenderMarkerKind.AppOwned && stateRead.Unreadable)
        {
            setSoftwareMode();
            log("Software rendering is on (render-health state file could not be read).");
            return;
        }

        var currentAppVersion = getAppVersion();
        var currentDriverVersion = GetGraphicsDriverVersionWithTimeout(
            getGraphicsDriverVersion,
            driverQueryTimeout ?? DriverQueryTimeout,
            log);

        var decision = RenderHealthPolicy.DecideStartupMode(
            markerKind,
            markerContent,
            stateRead.Unreadable,
            stateRead.State,
            currentAppVersion,
            currentDriverVersion);

        if (decision.MarkerAction == StartupMarkerAction.ClearAppMarkerAndTryHardware)
        {
            var marker = MarkerFile(paths);
            try
            {
                if (markerKind == RenderMarkerKind.AppOwned && File.Exists(marker) && InspectMarker(paths, log) == RenderMarkerKind.AppOwned)
                    File.Delete(marker);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("Failed to remove software-rendering marker (" + ex.Message + "); staying on software rendering.");
                setSoftwareMode();
                return;
            }

            var mergedDriver = RenderHealthPolicy.MergeGraphicsDriverVersions(stateRead.State.GraphicsDriverVersion, currentDriverVersion);
            var resetWrite = WriteState(paths, new RenderHealthState(0, currentAppVersion, mergedDriver), log);
            var reasonText = decision.Reason switch
            {
                "app-version-changed" => $"app version changed from {stateRead.State.AppVersion} to {currentAppVersion}",
                "driver-version-changed" => $"graphics driver version changed from {stateRead.State.GraphicsDriverVersion} to {currentDriverVersion}",
                "legacy-marker-upgraded" => "upgraded from an earlier version",
                _ => "environment changed",
            };
            var stateNote = resetWrite.Succeeded ? "" : $" (failed to update render-health state: {resetWrite.Error})";
            log($"Cleared automatic software-rendering marker to retry hardware rendering ({reasonText}).{stateNote}");
            return;
        }

        if (!decision.UseSoftwareMode) return;

        if (!stateRead.Unreadable
            && RenderHealthPolicy.CompleteMissingBaselineVersions(stateRead.State, currentAppVersion, currentDriverVersion) is { } repairedState)
        {
            WriteState(paths, repairedState, log);
        }

        setSoftwareMode();
        var message = decision.Reason switch
        {
            "external-marker" => "Software rendering is on (custom software-render marker file is present).",
            "state-unreadable" => "Software rendering is on (render-health state file could not be read).",
            "consecutive-failures-state" => "Software rendering is on (hardware rendering produced a blank window twice earlier and the marker could not be saved). Use Settings > Advanced > Try hardware drawing again to retry.",
            _ => "Software rendering is on (hardware rendering produced a blank window earlier). Use Settings > Advanced > Try hardware drawing again to retry.",
        };
        log(message);
    }

    public static HardwareDrawingUiState GetHardwareDrawingUiState(AutomationPortalPaths paths)
    {
        var (markerKind, _, markerReadError) = InspectMarkerWithContent(paths);
        var hasFailureState = false;
        if (markerKind == RenderMarkerKind.None && File.Exists(StateFile(paths)))
        {
            var stateRead = ReadState(paths);
            hasFailureState = !stateRead.Unreadable
                && stateRead.State.ConsecutiveBlankStarts >= RenderHealthPolicy.FailuresBeforeMarker;
        }

        var isHardwareAccelerated = (RenderCapability.Tier >> 16) > 0;
        return RenderHealthPolicy.EvaluateHardwareDrawingUi(
            markerKind,
            _fellBackThisSession,
            IsSoftwareModeActive,
            markerReadError,
            isHardwareAccelerated,
            hasFailureState);
    }

    public static RenderResetResult TryResetToHardware(AutomationPortalPaths paths)
    {
        var result = TryResetToHardware(
            paths,
            GetAppVersion,
            () => GetGraphicsDriverVersionWithTimeout(GetGraphicsDriverVersion, DriverQueryTimeout, AppLog.Write),
            AppLog.Write);
        if (result.Succeeded) _fellBackThisSession = false;
        return result;
    }

    internal static RenderResetResult TryResetToHardware(
        AutomationPortalPaths paths,
        Func<string?> getAppVersion,
        Func<string?> getGraphicsDriverVersion,
        Action<string> log)
    {
        var marker = MarkerFile(paths);
        var (kind, _, readError) = InspectMarkerWithContent(paths, log);
        if (readError is not null || kind == RenderMarkerKind.Unreadable)
        {
            return new RenderResetResult(false, readError ?? Strings.Get("SettingsPage_SoftwareDrawingUnreadableMarker_Unknown"));
        }
        if (kind == RenderMarkerKind.External)
        {
            log("Cannot clear custom software-render marker from Settings.");
            return new RenderResetResult(false, Strings.Get("SettingsPage_SoftwareDrawingExternalMarker_Tip"));
        }

        var markerDeleted = false;
        if (kind == RenderMarkerKind.AppOwned)
        {
            try
            {
                if (File.Exists(marker))
                {
                    File.Delete(marker);
                    markerDeleted = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("Failed to remove software-rendering marker: " + ex.Message);
                return new RenderResetResult(false, ex.Message);
            }
        }

        var existingState = ReadState(paths);
        var mergedDriver = RenderHealthPolicy.MergeGraphicsDriverVersions(
            existingState.Unreadable ? null : existingState.State.GraphicsDriverVersion,
            getGraphicsDriverVersion());
        var stateWrite = WriteState(paths, new RenderHealthState(0, getAppVersion(), mergedDriver), log);
        if (!stateWrite.Succeeded && !markerDeleted && File.Exists(StateFile(paths)))
            return new RenderResetResult(false, stateWrite.Error);

        var detail = markerDeleted
            ? "User requested retrying hardware rendering from Settings; removed software-rendering marker."
            : "User requested retrying hardware rendering from Settings; reset session fallback state.";
        if (!stateWrite.Succeeded) detail += $" (Failed to save render-health state: {stateWrite.Error})";
        log(detail);
        return new RenderResetResult(true, null);
    }

    public static void Watch(Window window, AutomationPortalPaths paths, Action recreate)
    {
        var loadedAt = DateTime.UtcNow;
        var isPostFallbackRecreatedWindow = _fellBackThisSession;
        SessionSwitchEventHandler? sessionSwitchHandler = null;
        void DetachSessionSwitch()
        {
            if (sessionSwitchHandler is null) return;
            SystemEvents.SessionSwitch -= sessionSwitchHandler;
            sessionSwitchHandler = null;
        }

        var watcher = new RenderHealthWatcher(
            paths,
            isWindowReadyForCheck: () => window.IsVisible && window.WindowState != WindowState.Minimized,
            captureEnvironment: () => CaptureEnvironment(window),
            tryIsBlank: (out bool isBlank) => TryIsBlank(window, out isBlank),
            startTimer: (interval, tick) => StartDispatcherTimer(window.Dispatcher, interval, tick),
            isFallbackAllowed: () => RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly,
            isPostFallbackRecreatedWindow: isPostFallbackRecreatedWindow,
            onFallbackToSoftware: () =>
            {
                _fellBackThisSession = true;
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                recreate();
            },
            getAppVersion: GetAppVersion,
            getGraphicsDriverVersion: GetGraphicsDriverVersion,
            log: AppLog.Write,
            onJudged: DetachSessionSwitch,
            scheduleDriverQuery: onDone => RunDriverQueryOnWorker(
                GetGraphicsDriverVersion,
                DriverQueryTimeout,
                result =>
                {
                    if (!window.Dispatcher.HasShutdownStarted && !window.Dispatcher.HasShutdownFinished)
                        window.Dispatcher.BeginInvoke(() => onDone(result));
                },
                AppLog.Write));

        sessionSwitchHandler = (_, e) =>
        {
            if (e.Reason is not (SessionSwitchReason.SessionUnlock
                or SessionSwitchReason.SessionLogon
                or SessionSwitchReason.RemoteConnect
                or SessionSwitchReason.ConsoleConnect))
            {
                return;
            }
            if (!window.Dispatcher.HasShutdownStarted && !window.Dispatcher.HasShutdownFinished)
                window.Dispatcher.BeginInvoke(() => watcher.NotifyMaybeReady());
        };
        SystemEvents.SessionSwitch += sessionSwitchHandler;

        window.Activated += (_, _) => watcher.NotifyMaybeReady();
        window.StateChanged += (_, _) => watcher.NotifyMaybeReady();
        window.IsVisibleChanged += (_, _) => watcher.NotifyMaybeReady();
        window.Closed += (_, _) =>
        {
            watcher.Close();
            DetachSessionSwitch();
        };
        window.ContentRendered += (_, _) =>
        {
            AppLog.Write($"Main window content rendered {(DateTime.UtcNow - loadedAt).TotalMilliseconds:N0} ms after it was created; render tier {RenderCapability.Tier >> 16}.");
            watcher.Start();
        };
        // ContentRendered never fires if the window is never shown, so a start-up in the tray costs nothing.
    }

    private static IDisposable StartDispatcherTimer(Dispatcher dispatcher, TimeSpan interval, Action onTick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = interval };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            onTick();
        };
        timer.Start();
        return new TimerSubscription(timer);
    }

    private sealed class TimerSubscription(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    internal static RenderMarkerKind InspectMarker(AutomationPortalPaths paths, Action<string>? log = null) =>
        InspectMarkerWithContent(paths, log).Kind;

    private static (RenderMarkerKind Kind, string? Content, string? ReadError) InspectMarkerWithContent(AutomationPortalPaths paths, Action<string>? log = null)
    {
        var file = MarkerFile(paths);
        if (!File.Exists(file)) return (RenderMarkerKind.None, null, null);
        try
        {
            var text = File.ReadAllText(file);
            return (RenderHealthPolicy.ClassifyMarker(exists: true, text), text, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke("Render marker could not be read: " + ex.Message);
            return (RenderMarkerKind.Unreadable, null, ex.Message);
        }
    }

    internal static RenderStateReadResult ReadState(AutomationPortalPaths paths, Action<string>? log = null)
    {
        try
        {
            var file = StateFile(paths);
            if (!File.Exists(file)) return new RenderStateReadResult(false, false, new RenderHealthState(0), null);
            var text = File.ReadAllText(file);
            if (!RenderHealthPolicy.TryParseState(text, out var parsed))
            {
                log?.Invoke("Render health state file is damaged and will be reset.");
                return new RenderStateReadResult(false, true, parsed, null);
            }
            return new RenderStateReadResult(false, false, parsed, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke("Render health state could not be read: " + ex.Message);
            return new RenderStateReadResult(true, false, new RenderHealthState(0), ex.Message);
        }
    }

    internal static int ReadPendingFailures(AutomationPortalPaths paths) =>
        ReadState(paths).State.ConsecutiveBlankStarts;

    private static (bool Attempted, bool Succeeded, string? Error) WriteState(
        AutomationPortalPaths paths,
        RenderHealthState state,
        Action<string>? log = null)
    {
        try
        {
            var file = StateFile(paths);
            var hasMetadata = !string.IsNullOrWhiteSpace(state.AppVersion) || !string.IsNullOrWhiteSpace(state.GraphicsDriverVersion);
            if (state.ConsecutiveBlankStarts <= 0 && !hasMetadata && !File.Exists(file))
                return (false, true, null);
            AtomicFile.WriteAllText(file, RenderHealthPolicy.SerializeState(state));
            return (true, true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke("Failed to save render-health state: " + ex.Message);
            return (true, false, ex.Message);
        }
    }

    internal static RenderPersistenceResult ApplyPersistence(
        AutomationPortalPaths paths,
        RenderCheckDecision decision,
        string? appVersion = null,
        string? graphicsDriverVersion = null,
        Action<string>? log = null)
    {
        if (decision.Outcome == RenderCheckOutcome.Inconclusive || !decision.ShouldPersistState)
        {
            return new RenderPersistenceResult(
                false, true, null,
                RenderMarkerWriteResult.None, null,
                RenderMarkerRemoveResult.None, null);
        }

        // Write the app marker BEFORE resetting pending failures so an unwritable marker keeps pending >= 2.
        var markerWrite = RenderMarkerWriteResult.None;
        string? markerWriteError = null;
        if (decision.WriteAppMarker)
        {
            var existing = InspectMarker(paths, log);
            if (existing is RenderMarkerKind.External or RenderMarkerKind.Unreadable)
            {
                markerWrite = RenderMarkerWriteResult.SkippedExternal;
            }
            else
            {
                try
                {
                    AtomicFile.WriteAllText(MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
                    markerWrite = RenderMarkerWriteResult.Written;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log?.Invoke("Failed to write software-rendering marker: " + ex.Message);
                    markerWrite = RenderMarkerWriteResult.Failed;
                    markerWriteError = ex.Message;
                }
            }
        }

        var markerRemove = RenderMarkerRemoveResult.None;
        string? markerRemoveError = null;
        if (decision.RemoveAppMarker)
        {
            try
            {
                var marker = MarkerFile(paths);
                if (File.Exists(marker) && InspectMarker(paths, log) == RenderMarkerKind.AppOwned)
                {
                    File.Delete(marker);
                    markerRemove = RenderMarkerRemoveResult.Removed;
                }
                else
                {
                    markerRemove = RenderMarkerRemoveResult.NotPresentOrExternal;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke("Failed to remove software-rendering marker: " + ex.Message);
                markerRemove = RenderMarkerRemoveResult.Failed;
                markerRemoveError = ex.Message;
            }
        }

        var stateAttempted = false;
        var stateSucceeded = true;
        string? stateError = null;

        if (decision.Outcome == RenderCheckOutcome.FailedStart)
        {
            var nextPending = RenderHealthPolicy.ResolvePendingFailuresForStateWrite(
                decision,
                markerWrite == RenderMarkerWriteResult.Written,
                markerWrite == RenderMarkerWriteResult.SkippedExternal);
            var existingRead = ReadState(paths);
            var mergedDriver = RenderHealthPolicy.MergeGraphicsDriverVersions(
                existingRead.Unreadable ? null : existingRead.State.GraphicsDriverVersion,
                graphicsDriverVersion);
            (stateAttempted, stateSucceeded, stateError) = WriteState(
                paths,
                new RenderHealthState(nextPending, appVersion, mergedDriver),
                log);
        }
        else if (decision.Outcome == RenderCheckOutcome.GoodStart && File.Exists(StateFile(paths)))
        {
            var existingRead = ReadState(paths);
            if (!existingRead.Unreadable && (existingRead.State.ConsecutiveBlankStarts > 0 || existingRead.Damaged))
            {
                var mergedDriver = RenderHealthPolicy.MergeGraphicsDriverVersions(
                    existingRead.State.GraphicsDriverVersion,
                    graphicsDriverVersion);
                (stateAttempted, stateSucceeded, stateError) = WriteState(
                    paths,
                    new RenderHealthState(0, appVersion, mergedDriver),
                    log);
            }
        }

        return new RenderPersistenceResult(
            stateAttempted,
            stateSucceeded,
            stateError,
            markerWrite,
            markerWriteError,
            markerRemove,
            markerRemoveError);
    }

    internal static string? GetGraphicsDriverVersionWithTimeout(
        Func<string?> query,
        TimeSpan timeout,
        Action<string>? log = null)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.TrySetResult(query()); }
            catch (Exception ex)
            {
                log?.Invoke("Graphics driver query failed: " + ex.Message);
                tcs.TrySetResult(null);
            }
        })
        {
            IsBackground = true,
            Name = "RenderHealthDxgiProbe",
        };
        thread.Start();
        if (tcs.Task.Wait(timeout)) return tcs.Task.Result;
        log?.Invoke($"Graphics driver query timed out after {timeout.TotalSeconds:0.#} s; treating driver version as unknown.");
        return null;
    }

    internal static IDisposable RunDriverQueryOnWorker(
        Func<string?> query,
        TimeSpan timeout,
        Action<string?> onComplete,
        Action<string>? log = null)
    {
        var sub = new DriverQuerySubscription();
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.TrySetResult(query()); }
            catch (Exception ex)
            {
                log?.Invoke("Graphics driver query failed: " + ex.Message);
                tcs.TrySetResult(null);
            }
        })
        {
            IsBackground = true,
            Name = "RenderHealthDxgiProbe",
        };
        thread.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                var winner = await Task.WhenAny(tcs.Task, Task.Delay(timeout, sub.Token)).ConfigureAwait(false);
                if (sub.IsDisposed) return;
                string? result = null;
                if (winner == tcs.Task)
                {
                    result = tcs.Task.Result;
                }
                else
                {
                    log?.Invoke($"Graphics driver query timed out after {timeout.TotalSeconds:0.#} s; treating driver version as unknown.");
                }
                if (!sub.IsDisposed) onComplete(result);
            }
            catch (OperationCanceledException)
            {
            }
        });
        return sub;
    }

    private sealed class DriverQuerySubscription : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private int _disposed;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public CancellationToken Token => _cts.Token;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            _cts.Dispose();
        }
    }

    internal static void LogDecisionOutcome(
        RenderCheckDecision decision,
        RenderPersistenceResult persistence,
        TimeSpan delay,
        bool fallbackAllowed,
        Action<string> log)
    {
        if (decision.Outcome == RenderCheckOutcome.GoodStart)
        {
            if (decision.RemoveAppMarker && persistence.MarkerRemove == RenderMarkerRemoveResult.Removed)
            {
                log("Main window paints correctly; removed automatic software-rendering marker so hardware rendering can be tried on the next start.");
            }
            else if (decision.RemoveAppMarker && persistence.MarkerRemove == RenderMarkerRemoveResult.Failed)
            {
                log("Main window paints correctly, but removing software-rendering marker failed: " + persistence.MarkerRemoveError);
            }
            else if (!fallbackAllowed)
            {
                log("Main window paints correctly with software rendering.");
            }
            else if (persistence.StateWriteAttempted && !persistence.StateWriteSucceeded)
            {
                log("Main window paints correctly, but resetting render-health state failed: " + persistence.StateWriteError);
            }
            return;
        }

        if (decision.Outcome != RenderCheckOutcome.FailedStart) return;

        if (!decision.SwitchToSoftwareInSession)
        {
            log("ERROR: main window is still blank with software rendering.");
            return;
        }

        string markerNote;
        if (decision.WriteAppMarker)
        {
            markerNote = persistence.MarkerWrite switch
            {
                RenderMarkerWriteResult.Written => " Wrote software-rendering marker after consecutive failed starts.",
                RenderMarkerWriteResult.SkippedExternal => " Preserved existing custom software-rendering marker.",
                RenderMarkerWriteResult.Failed => $" Failed to write software-rendering marker: {persistence.MarkerWriteError}.",
                _ => "",
            };
            if (persistence.StateWriteAttempted && !persistence.StateWriteSucceeded)
                markerNote += $" Failed to save render-health state: {persistence.StateWriteError}.";
        }
        else
        {
            markerNote = persistence.StateWriteSucceeded
                ? $" Recorded failed start ({decision.NextPendingFailures}/{RenderHealthPolicy.FailuresBeforeMarker} before saving permanent software-rendering marker)."
                : $" Failed to save failed-start count ({decision.NextPendingFailures}/{RenderHealthPolicy.FailuresBeforeMarker}): {persistence.StateWriteError}.";
        }

        log("ERROR: main window painted no content (one flat color) after " + delay.TotalSeconds + " s with hardware rendering; the graphics driver is likely failing. Switching to software rendering and reopening the window." + markerNote);
    }

    internal static string GetAppVersion()
    {
        if (PackageIdentity.IsPackaged)
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            }
            catch (Exception) { }
        }
        return typeof(RenderHealth).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    }

    internal static string? GetGraphicsDriverVersion()
    {
        try
        {
            var iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            var iidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            if (CreateDXGIFactory1(ref iidFactory1, out var factory) != 0 || factory == IntPtr.Zero)
                return null;

            try
            {
                var vtblF = Marshal.ReadIntPtr(factory);
                var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(Marshal.ReadIntPtr(vtblF, 12 * IntPtr.Size));

                var hardware = new List<string>();
                var software = new List<string>();

                for (uint i = 0; enumAdapters1(factory, i, out var adapter) == 0; i++)
                {
                    try
                    {
                        var vtblA = Marshal.ReadIntPtr(adapter);
                        var checkInterface = Marshal.GetDelegateForFunctionPointer<CheckInterfaceSupportDelegate>(Marshal.ReadIntPtr(vtblA, 9 * IntPtr.Size));
                        var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(Marshal.ReadIntPtr(vtblA, 10 * IntPtr.Size));

                        if (getDesc1(adapter, out var desc) != 0) continue;
                        if (checkInterface(adapter, ref iidDxgiDevice, out var umd) != 0) continue;

                        var ver = $"{(umd >> 48) & 0xFFFF}.{(umd >> 32) & 0xFFFF}.{(umd >> 16) & 0xFFFF}.{umd & 0xFFFF}";
                        var entry = $"{desc.VendorId:X4}:{desc.DeviceId:X4}={ver}";
                        if ((desc.Flags & DxgiAdapterFlagSoftware) == 0)
                            hardware.Add(entry);
                        else
                            software.Add(entry);
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }

                var selected = hardware.Count > 0 ? hardware : software;
                if (selected.Count == 0) return null;
                return string.Join(";", selected.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static RenderCheckEnvironment CaptureEnvironment(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var sessionConnected = IsSessionConnected();
        var sessionUnlocked = IsSessionUnlocked();
        var visible = window.IsVisible && (hwnd == IntPtr.Zero || IsWindowVisible(hwnd));
        var minimized = window.WindowState == WindowState.Minimized || (hwnd != IntPtr.Zero && IsIconic(hwnd));
        var cloaked = hwnd != IntPtr.Zero && IsWindowCloaked(hwnd);
        return new RenderCheckEnvironment(
            HasWindowHandle: hwnd != IntPtr.Zero,
            SessionConnected: sessionConnected,
            SessionUnlocked: sessionUnlocked,
            WindowVisible: visible,
            WindowMinimized: minimized,
            WindowCloaked: cloaked);
    }

    internal static string DescribeUntrustedEnvironment(RenderCheckEnvironment env)
    {
        if (!env.HasWindowHandle) return "no window handle";
        if (!env.SessionConnected) return "session disconnected";
        if (!env.SessionUnlocked) return "session locked";
        if (!env.WindowVisible) return "window hidden";
        if (env.WindowMinimized) return "window minimized";
        if (env.WindowCloaked) return "window cloaked";
        return "environment unavailable";
    }

    private static bool IsSessionConnected()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformation(IntPtr.Zero, WtsCurrentSession, WtsConnectState, out buffer, out var bytesReturned)
                || buffer == IntPtr.Zero
                || bytesReturned < sizeof(int))
            {
                return false;
            }
            return Marshal.ReadInt32(buffer) == WtsActive;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
    }

    private static bool IsSessionUnlocked()
    {
        IntPtr desktop = IntPtr.Zero;
        try
        {
            desktop = OpenInputDesktop(0, false, DesktopReadObjects);
            if (desktop == IntPtr.Zero) return false;

            var nameBuf = new char[128];
            if (!GetUserObjectInformation(desktop, UoiName, nameBuf, nameBuf.Length * sizeof(char), out var needed) || needed <= 0)
                return false;

            int charCount = Math.Min(nameBuf.Length, needed / sizeof(char));
            var name = new string(nameBuf, 0, charCount).TrimEnd('\0');
            return string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (desktop != IntPtr.Zero) CloseDesktop(desktop);
        }
    }

    private static bool IsWindowCloaked(IntPtr hwnd)
    {
        try
        {
            return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Attempts to sample the window's pixels (PrintWindow, so other windows in front don't matter). Returns false when capture cannot be trusted.</summary>
    private static bool TryIsBlank(Window window, out bool isBlank)
    {
        isBlank = false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w < 50 || h < 50) return false;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            try { if (!PrintWindow(hwnd, dc, 2)) return false; }
            finally { g.ReleaseHdc(dc); }
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[w];
            int first = 0; bool haveFirst = false;
            for (int y = 0; y < h; y += 4)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, w);
                for (int x = 0; x < w; x += 2)
                {
                    if (!haveFirst) { first = row[x]; haveFirst = true; }
                    else if (row[x] != first) { isBlank = false; return true; }
                }
            }
            isBlank = true;
            return true;
        }
        finally { bmp.UnlockBits(data); }
    }

    private const int WtsCurrentSession = -1;
    private const int WtsConnectState = 8;
    private const int WtsActive = 0;
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;
    private const int DwmwaCloaked = 14;
    private const uint DxgiAdapterFlagSoftware = 2;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr self, out DxgiAdapterDesc1 desc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckInterfaceSupportDelegate(IntPtr self, ref Guid interfaceName, out long pUmdVersion);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(IntPtr hDesktop);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, [Out] char[] pvInfo, int nLength, out int lpnLengthNeeded);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr pMemory);
}
