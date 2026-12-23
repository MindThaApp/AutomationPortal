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
    Unreadable,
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
    NoHardwareAcceleration,
    SoftwareFromAppMarker,
    SoftwareThisSession,
    SoftwareUntilRestart,
    SoftwareFromExternalMarker,
    SoftwareFromUnreadableMarker,
}

public enum HardwareRetryChoice
{
    Cancel,
    RestartNow,
    AtNextStart,
}

public sealed record HardwareRetryPromptPlan(
    string Title,
    string Message,
    string RestartNowText,
    string? AtNextStartText,
    string CancelText,
    bool CancelIsDefault);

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
    bool RemoveAppMarker,
    bool ShouldPersistState = false);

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

    public static bool TryParseGraphicsDriverMap(string? text, out Dictionary<string, string> adapters)
    {
        adapters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1) return false;
            var card = part[..eq].Trim();
            var version = part[(eq + 1)..].Trim();
            if (card.Length == 0 || version.Length == 0) return false;
            adapters[card] = version;
        }
        return adapters.Count > 0;
    }

    /// <summary>
    /// True only when a known adapter reports a new driver version or an unseen adapter appears.
    /// Removed/undocked adapters never trigger a retry.
    /// </summary>
    public static bool GraphicsDriversDiffer(string? storedDrivers, string? currentDrivers)
    {
        if (string.IsNullOrWhiteSpace(storedDrivers) || string.IsNullOrWhiteSpace(currentDrivers))
            return false;

        var storedKeyed = TryParseGraphicsDriverMap(storedDrivers, out var storedMap);
        var currentKeyed = TryParseGraphicsDriverMap(currentDrivers, out var currentMap);

        if (storedKeyed && currentKeyed)
        {
            foreach (var (card, currentVersion) in currentMap)
            {
                if (!storedMap.TryGetValue(card, out var storedVersion))
                    return true;
                if (!string.Equals(storedVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        if (storedKeyed != currentKeyed)
            return true;

        return !string.Equals(storedDrivers.Trim(), currentDrivers.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Keeps the union of adapters seen so docking, undocking, or Remote Desktop switches do not forget earlier adapters.
    /// Known adapters update to their latest version; absent adapters keep their last stored version.
    /// </summary>
    public static string? MergeGraphicsDriverVersions(string? storedDrivers, string? currentDrivers)
    {
        if (string.IsNullOrWhiteSpace(currentDrivers))
            return string.IsNullOrWhiteSpace(storedDrivers) ? null : storedDrivers.Trim();

        if (string.IsNullOrWhiteSpace(storedDrivers))
            return currentDrivers.Trim();

        if (TryParseGraphicsDriverMap(storedDrivers, out var merged)
            && TryParseGraphicsDriverMap(currentDrivers, out var currentMap))
        {
            foreach (var (card, version) in currentMap)
                merged[card] = version;

            return string.Join(
                ";",
                merged.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => $"{kv.Key}={kv.Value}"));
        }

        return currentDrivers.Trim();
    }

    /// <summary>
    /// Repairs missing baseline version fields without overwriting non-empty stored versions.
    /// Returns null if nothing needs to be updated.
    /// </summary>
    public static RenderHealthState? CompleteMissingBaselineVersions(
        RenderHealthState state,
        string? currentAppVersion,
        string? currentGraphicsDriverVersion)
    {
        var nextApp = string.IsNullOrWhiteSpace(state.AppVersion) && !string.IsNullOrWhiteSpace(currentAppVersion)
            ? currentAppVersion.Trim()
            : state.AppVersion;

        var nextDriver = string.IsNullOrWhiteSpace(state.GraphicsDriverVersion) && !string.IsNullOrWhiteSpace(currentGraphicsDriverVersion)
            ? currentGraphicsDriverVersion.Trim()
            : state.GraphicsDriverVersion;

        if (string.Equals(nextApp, state.AppVersion, StringComparison.Ordinal)
            && string.Equals(nextDriver, state.GraphicsDriverVersion, StringComparison.Ordinal))
        {
            return null;
        }

        return state with { AppVersion = nextApp, GraphicsDriverVersion = nextDriver };
    }

    public static int EffectivePendingFailures(
        RenderHealthState state,
        string? currentAppVersion,
        string? currentGraphicsDriverVersion)
    {
        if (state.ConsecutiveBlankStarts <= 0) return 0;
        if (VersionsDiffer(state.AppVersion, currentAppVersion)
            || GraphicsDriversDiffer(state.GraphicsDriverVersion, currentGraphicsDriverVersion))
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
        if (markerKind == RenderMarkerKind.Unreadable)
            return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "marker-unreadable");

        if (markerKind == RenderMarkerKind.External)
            return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "external-marker");

        if (markerKind == RenderMarkerKind.None)
        {
            if (!stateUnreadable && state.ConsecutiveBlankStarts >= FailuresBeforeMarker)
            {
                if (VersionsDiffer(state.AppVersion, currentAppVersion))
                    return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "app-version-changed");

                if (GraphicsDriversDiffer(state.GraphicsDriverVersion, currentGraphicsDriverVersion))
                    return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "driver-version-changed");

                return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "consecutive-failures-state");
            }
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.None, Reason: null);
        }

        if (stateUnreadable)
            return new StartupRenderModeDecision(UseSoftwareMode: true, StartupMarkerAction.KeepSoftwareMode, Reason: "state-unreadable");

        if (VersionsDiffer(state.AppVersion, currentAppVersion))
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "app-version-changed");

        if (IsLegacyAppMarker(markerContent) && string.IsNullOrWhiteSpace(state.AppVersion))
            return new StartupRenderModeDecision(UseSoftwareMode: false, StartupMarkerAction.ClearAppMarkerAndTryHardware, Reason: "legacy-marker-upgraded");

        if (GraphicsDriversDiffer(state.GraphicsDriverVersion, currentGraphicsDriverVersion))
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
                RemoveAppMarker: false,
                ShouldPersistState: false);
        }

        var next = pending + 1;
        var shouldWriteMarker = next >= FailuresBeforeMarker && markerKind is not (RenderMarkerKind.External or RenderMarkerKind.Unreadable);

        return new RenderCheckDecision(
            RenderCheckOutcome.FailedStart,
            NextPendingFailures: next,
            SwitchToSoftwareInSession: true,
            RecreateWindow: true,
            WriteAppMarker: shouldWriteMarker,
            RemoveAppMarker: false,
            ShouldPersistState: true);
    }

    public static int ResolvePendingFailuresForStateWrite(
        RenderCheckDecision decision,
        bool markerWritten,
        bool markerSkippedExternal)
    {
        if (decision.Outcome != RenderCheckOutcome.FailedStart)
            return decision.NextPendingFailures;

        if (decision.WriteAppMarker)
            return (markerWritten || markerSkippedExternal) ? 0 : Math.Max(FailuresBeforeMarker, decision.NextPendingFailures);

        return decision.NextPendingFailures;
    }

    public static bool NeedsGraphicsDriverQueryAfterCheck(
        RenderCheckDecision decision,
        bool stateFileExists,
        bool stateHasPendingOrDamage = true)
    {
        if (decision.Outcome == RenderCheckOutcome.Inconclusive || !decision.ShouldPersistState)
            return false;

        if (decision.Outcome == RenderCheckOutcome.GoodStart)
            return stateFileExists && stateHasPendingOrDamage;

        return true;
    }

    public static HardwareDrawingUiState EvaluateHardwareDrawingUi(
        RenderMarkerKind markerKind,
        bool fellBackThisSession,
        bool isSoftwareModeActive,
        string? markerReadError = null,
        bool isHardwareAccelerated = true,
        bool hasFailureState = false)
    {
        if (markerKind == RenderMarkerKind.Unreadable)
        {
            var detail = string.IsNullOrWhiteSpace(markerReadError)
                ? Strings.Get("SettingsPage_SoftwareDrawingUnreadableMarker_Unknown")
                : markerReadError.Trim();
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareFromUnreadableMarker,
                Strings.Format("SettingsPage_SoftwareDrawingUnreadableMarker", detail),
                CanRetryHardware: false,
                Strings.Get("SettingsPage_SoftwareDrawingUnreadableMarker_Tip"));
        }

        if (markerKind == RenderMarkerKind.External)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareFromExternalMarker,
                Strings.Get("SettingsPage_SoftwareDrawingExternalMarker"),
                CanRetryHardware: false,
                Strings.Get("SettingsPage_SoftwareDrawingExternalMarker_Tip"));
        }

        if (markerKind == RenderMarkerKind.AppOwned || hasFailureState)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareFromAppMarker,
                Strings.Get("SettingsPage_SoftwareDrawingFromMarker"),
                CanRetryHardware: true,
                Strings.Get("SettingsPage_TryHardwareDrawingAgain_Tip"));
        }

        if (fellBackThisSession)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareThisSession,
                Strings.Get("SettingsPage_SoftwareDrawingThisSession"),
                CanRetryHardware: true,
                Strings.Get("SettingsPage_TryHardwareDrawingAgainSession_Tip"));
        }

        if (isSoftwareModeActive)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.SoftwareUntilRestart,
                Strings.Get("SettingsPage_SoftwareDrawingUntilRestart"),
                CanRetryHardware: true,
                Strings.Get("SettingsPage_TryHardwareDrawingAgainSession_Tip"));
        }

        if (!isHardwareAccelerated)
        {
            return new HardwareDrawingUiState(
                HardwareDrawingStatusKind.NoHardwareAcceleration,
                Strings.Get("SettingsPage_NoHardwareAcceleration"),
                CanRetryHardware: false,
                Strings.Get("SettingsPage_NoHardwareAcceleration_Tip"));
        }

        return new HardwareDrawingUiState(
            HardwareDrawingStatusKind.HardwareActive,
            Strings.Get("SettingsPage_HardwareDrawingActive"),
            CanRetryHardware: false,
            Strings.Get("SettingsPage_HardwareDrawingActive_Tip"));
    }

    public static HardwareRetryPromptPlan BuildHardwareRetryPrompt(
        int runningCount,
        bool hasUnkeptDraft,
        bool offerAtNextStart = true)
    {
        var running = Math.Max(0, runningCount);
        var parts = new List<string>
        {
            offerAtNextStart
                ? Strings.Get("SettingsPage_RetryHardwarePrompt_IntroWithNextStart")
                : Strings.Get("SettingsPage_RetryHardwarePrompt_IntroRestartOnly"),
        };

        if (running == 1)
            parts.Add(Strings.Get("SettingsPage_RetryHardwarePrompt_RunningOne"));
        else if (running > 1)
            parts.Add(Strings.Format("SettingsPage_RetryHardwarePrompt_RunningMany", running));

        if (hasUnkeptDraft)
        {
            parts.Add(offerAtNextStart
                ? Strings.Get("SettingsPage_RetryHardwarePrompt_UnkeptDraftWithNextStart")
                : Strings.Get("SettingsPage_RetryHardwarePrompt_UnkeptDraft"));
        }

        return new HardwareRetryPromptPlan(
            Title: Strings.Get("SettingsPage_TryHardwareDrawingAgain"),
            Message: string.Join("\n\n", parts),
            RestartNowText: Strings.Get("SettingsPage_RetryHardwarePrompt_RestartNow"),
            AtNextStartText: offerAtNextStart ? Strings.Get("SettingsPage_RetryHardwarePrompt_AtNextStart") : null,
            CancelText: Strings.Get("SettingsPage_RetryHardwarePrompt_Cancel"),
            CancelIsDefault: running > 0 || hasUnkeptDraft);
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
            RemoveAppMarker: false,
            ShouldPersistState: false);

    private static RenderCheckDecision GoodStart(int pending, bool fallbackAllowed, bool isPostFallbackRecreatedWindow)
    {
        // A good start in software mode (or on a post-fallback recreated window) says nothing about hardware,
        // so it never clears the marker, resets a hardware failure streak, or overwrites stored versions.
        if (isPostFallbackRecreatedWindow || !fallbackAllowed)
        {
            return new RenderCheckDecision(
                RenderCheckOutcome.GoodStart,
                NextPendingFailures: pending,
                SwitchToSoftwareInSession: false,
                RecreateWindow: false,
                WriteAppMarker: false,
                RemoveAppMarker: false,
                ShouldPersistState: false);
        }

        return new RenderCheckDecision(
            RenderCheckOutcome.GoodStart,
            NextPendingFailures: 0,
            SwitchToSoftwareInSession: false,
            RecreateWindow: false,
            WriteAppMarker: false,
            RemoveAppMarker: false,
            ShouldPersistState: true);
    }
}
