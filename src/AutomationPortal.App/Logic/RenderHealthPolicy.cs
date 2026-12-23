using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutomationPortal.App.Logic;

/// <summary>Window and Windows session preconditions required before a blank-window capture can be trusted.</summary>
public readonly record struct RenderCheckEnvironment(
    bool HasWindowHandle,
    bool SessionConnected,
    bool SessionUnlocked,
    bool WindowVisible,
    bool WindowMinimized,
    bool WindowCloaked)
{
    public bool CanTrustCapture =>
        HasWindowHandle
        && SessionConnected
        && SessionUnlocked
        && WindowVisible
        && !WindowMinimized
        && !WindowCloaked;
}

public enum RenderMarkerKind
{
    None,
    AppOwned,
    External,
}

public enum FirstCaptureAction
{
    SkipInconclusive,
    GoodStart,
    RepeatAfterPause,
}

public enum RenderCheckOutcome
{
    Inconclusive,
    GoodStart,
    FailedStart,
}

public enum StartupMarkerAction
{
    None,
    KeepSoftwareMode,
    ClearAppMarkerAndTryHardware,
}

public enum HardwareDrawingStatusKind
{
    HardwareActive,
    SoftwareFromAppMarker,
    SoftwareThisSession,
    SoftwareFromExternalMarker,
}

public sealed record RenderHealthState(
    [property: JsonPropertyName("consecutiveBlankStarts")] int ConsecutiveBlankStarts,
    [property: JsonPropertyName("appVersion")] string? AppVersion = null,
    [property: JsonPropertyName("graphicsDriverVersion")] string? GraphicsDriverVersion = null);

public sealed record StartupRenderModeDecision(
    bool UseSoftwareMode,
    StartupMarkerAction MarkerAction,
    string? Reason);

public sealed record HardwareDrawingUiState(
    HardwareDrawingStatusKind Kind,
    string StatusText,
    bool CanRetryHardware,
    string ButtonTooltip);

public sealed record RenderCheckDecision(
    RenderCheckOutcome Outcome,
    int NextPendingFailures,
    bool SwitchToSoftwareInSession,
    bool RecreateWindow,
    bool WriteAppMarker,
    bool RemoveAppMarker);

/// <summary>
/// Pure decision logic for blank-window detection, repeat capture gating, consecutive-failure persistence,
/// version/driver-gated hardware retry, and Settings UI state.
/// </summary>
public static class RenderHealthPolicy
{
    public const int FailuresBeforeMarker = 2;
    public const string AppMarkerSentinel = "automation-portal:auto-software-render:v1";
    private const string LegacyAppMarkerText = "Hardware rendering gave a blank window; delete this file to retry.";

    public static string AppMarkerContent =>
        AppMarkerSentinel + Environment.NewLine + "Hardware rendering gave a blank window twice in a row; use Settings > Advanced > Try hardware drawing again to retry.";

    public static bool IsLegacyAppMarker(string? content) =>
        content is not null
        && !content.Contains(AppMarkerSentinel, StringComparison.Ordinal)
        && string.Equals(content.Trim(), LegacyAppMarkerText, StringComparison.Ordinal);

    public static RenderMarkerKind ClassifyMarker(bool exists, string? content)
    {
        if (!exists) return RenderMarkerKind.None;
        if (content is null) return RenderMarkerKind.External;
        if (content.Contains(AppMarkerSentinel, StringComparison.Ordinal) || IsLegacyAppMarker(content))
            return RenderMarkerKind.AppOwned;
        return RenderMarkerKind.External;
    }

    public static FirstCaptureAction DecideAfterFirstCapture(RenderCheckEnvironment env, bool firstCaptureBlank)
    {
        if (!env.CanTrustCapture) return FirstCaptureAction.SkipInconclusive;
        return firstCaptureBlank ? FirstCaptureAction.RepeatAfterPause : FirstCaptureAction.GoodStart;
    }

    public static bool VersionsDiffer(string? storedVersion, string? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(storedVersion) || string.IsNullOrWhiteSpace(currentVersion))
            return false;
        return !string.Equals(storedVersion.Trim(), currentVersion.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static int EffectivePendingFailures(
        RenderHealthState state,
        string? currentAppVersion,
        string? currentGraphicsDriverVersion)
    {
        if (state.ConsecutiveBlankStarts <= 0) return 0;
        if (VersionsDiffer(state.AppVersion, currentAppVersion)
            || VersionsDiffer(state.GraphicsDriverVersion, currentGraphicsDriverVersion))
        {
            return 0;
        }
        return state.ConsecutiveBlankStarts;
    }

    public static StartupRenderModeDecision DecideStartupMode(
        RenderMarkerKind markerKind,
        string? markerContent,
        bool stateUnreadable,
        RenderHealthState state,
        string? currentAppVersion,
        string? currentGraphicsDriverVersion)
    {
        if (markerKind == RenderMarkerKind.None)
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.None, Reason: null);

        if (markerKind == RenderMarkerKind.External)
            return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "external-marker");

        if (stateUnreadable)
            return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "state-unreadable");

        if (VersionsDiffer(state.AppVersion, currentAppVersion))
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "app-version-changed");

        if (IsLegacyAppMarker(markerContent) && string.IsNullOrWhiteSpace(state.AppVersion))
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "legacy-marker-upgraded");

        if (VersionsDiffer(state.GraphicsDriverVersion, currentGraphicsDriverVersion))
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "driver-version-changed");

        return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "marker-current");
    }

    public static RenderCheckDecision Evaluate(
        RenderCheckEnvironment firstEnv,
        bool firstCaptureBlank,
        RenderCheckEnvironment? secondEnv,
        bool? secondCaptureBlank,
        int currentPendingFailures,
        bool fallbackAllowed,
        RenderMarkerKind markerKind,
        bool isPostFallbackRecreatedWindow)
    {
        var pending = Math.Max(0, currentPendingFailures);

        if (!firstEnv.CanTrustCapture)
            return Inconclusive(pending);

        if (!firstCaptureBlank)
            return GoodStart(pending, fallbackAllowed, isPostFallbackRecreatedWindow);

        if (secondEnv is null || secondCaptureBlank is null || !secondEnv.Value.CanTrustCapture)
            return Inconclusive(pending);

        if (!secondCaptureBlank.Value)
            return GoodStart(pending, fallbackAllowed, isPostFallbackRecreatedWindow);

        if (!fallbackAllowed || isPostFallbackRecreatedWindow)
        {
            return new RenderCheckDecision(
                RenderCheckOutcome.FailedStart,
                NextPendingFailures: pending,
                SwitchToSoftwareInSession: false,
                RecreateWindow: false,
                WriteAppMarker: false,
                RemoveAppMarker: false);
        }

        var next = pending + 1;
        var shouldWriteMarker = next >= FailuresBeforeMarker && markerKind != RenderMarkerKind.External;
        var nextPending = next >= FailuresBeforeMarker ? 0 : next;

        return new RenderCheckDecision(
            RenderCheckOutcome.FailedStart,
            NextPendingFailures: nextPending,
            SwitchToSoftwareInSession: true,
            RecreateWindow: true,
            WriteAppMarker: shouldWriteMarker,
            RemoveAppMarker: false);
    }

    public static HardwareDrawingUiState EvaluateHardwareDrawingUi(
        RenderMarkerKind markerKind,
        bool fellBackThisSession,
        bool isSoftwareModeActive)
    {
        if (markerKind == RenderMarkerKind.External)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareFromExternalMarker,
                Strings.Get("SettingsPage_SoftwareDrawingExternalMarker"),
                CanRetryHardware: false,
                Strings.Get("SettingsPage_SoftwareDrawingExternalMarker_Tip"));
        }

        if (markerKind == RenderMarkerKind.AppOwned)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareFromAppMarker,
                Strings.Get("SettingsPage_SoftwareDrawingFromMarker"),
                CanRetryHardware: true,
                Strings.Get("SettingsPage_TryHardwareDrawingAgain_Tip"));
        }

        if (fellBackThisSession || isSoftwareModeActive)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareThisSession,
                Strings.Get("SettingsPage_SoftwareDrawingThisSession"),
                CanRetryHardware: true,
                Strings.Get("SettingsPage_TryHardwareDrawingAgainSession_Tip"));
        }

        return new HardwareDrawingUiState(
            HardwareDrawingStatusKind.HardwareActive,
            Strings.Get("SettingsPage_HardwareDrawingActive"),
            CanRetryHardware: false,
            Strings.Get("SettingsPage_HardwareDrawingActive_Tip"));
    }

    public static bool TryParseState(string? json, out RenderHealthState state)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            state = new RenderHealthState(0);
            return true;
        }
        try
        {
            var model = JsonSerializer.Deserialize<RenderHealthState>(json);
            if (model is null)
            {
                state = new RenderHealthState(0);
                return false;
            }
            state = new RenderHealthState(
                Math.Max(0, model.ConsecutiveBlankStarts),
                string.IsNullOrWhiteSpace(model.AppVersion) ? null : model.AppVersion.Trim(),
                string.IsNullOrWhiteSpace(model.GraphicsDriverVersion) ? null : model.GraphicsDriverVersion.Trim());
            return true;
        }
        catch (JsonException)
        {
            state = new RenderHealthState(0);
            return false;
        }
    }

    public static int ParsePendingFailures(string? json)
    {
        TryParseState(json, out var state);
        return state.ConsecutiveBlankStarts;
    }

    public static string SerializeState(RenderHealthState state) =>
        JsonSerializer.Serialize(new RenderHealthState(
            Math.Max(0, state.ConsecutiveBlankStarts),
            string.IsNullOrWhiteSpace(state.AppVersion) ? null : state.AppVersion.Trim(),
            string.IsNullOrWhiteSpace(state.GraphicsDriverVersion) ? null : state.GraphicsDriverVersion.Trim()));

    public static string SerializePendingFailures(int count) =>
        SerializeState(new RenderHealthState(count));

    private static RenderCheckDecision Inconclusive(int pending) =>
        new(
            RenderCheckOutcome.Inconclusive,
            NextPendingFailures: pending,
            SwitchToSoftwareInSession: false,
            RecreateWindow: false,
            WriteAppMarker: false,
            RemoveAppMarker: false);

    private static RenderCheckDecision GoodStart(int pending, bool fallbackAllowed, bool isPostFallbackRecreatedWindow)
    {
        // A good start in software mode (or on a post-fallback recreated window) says nothing about hardware,
        // so it never clears the marker or resets a hardware failure streak.
        if (isPostFallbackRecreatedWindow || !fallbackAllowed)
        {
            return new RenderCheckDecision(
                RenderCheckOutcome.GoodStart,
                NextPendingFailures: pending,
                SwitchToSoftwareInSession: false,
                RecreateWindow: false,
                WriteAppMarker: false,
                RemoveAppMarker: false);
        }

        return new RenderCheckDecision(
            RenderCheckOutcome.GoodStart,
            NextPendingFailures: 0,
            SwitchToSoftwareInSession: false,
            RecreateWindow: false,
            WriteAppMarker: false,
            RemoveAppMarker: false);
    }
}
