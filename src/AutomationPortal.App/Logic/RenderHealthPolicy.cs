using System.Text.Json;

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

public sealed record RenderCheckDecision(
    RenderCheckOutcome Outcome,
    int NextPendingFailures,
    bool SwitchToSoftwareInSession,
    bool RecreateWindow,
    bool WriteAppMarker,
    bool RemoveAppMarker);

/// <summary>
/// Pure decision logic for blank-window detection, repeat capture gating, consecutive-failure persistence,
/// and self-healing marker cleanup.
/// </summary>
public static class RenderHealthPolicy
{
    public const int FailuresBeforeMarker = 2;
    public const string AppMarkerSentinel = "automation-portal:auto-software-render:v1";
    private const string LegacyAppMarkerText = "Hardware rendering gave a blank window; delete this file to retry.";

    public static string AppMarkerContent =>
        AppMarkerSentinel + Environment.NewLine + "Hardware rendering gave a blank window twice in a row; delete this file to retry.";

    public static RenderMarkerKind ClassifyMarker(bool exists, string? content)
    {
        if (!exists) return RenderMarkerKind.None;
        if (content is null) return RenderMarkerKind.External;
        if (content.Contains(AppMarkerSentinel, StringComparison.Ordinal)
            || string.Equals(content.Trim(), LegacyAppMarkerText, StringComparison.Ordinal))
        {
            return RenderMarkerKind.AppOwned;
        }
        return RenderMarkerKind.External;
    }

    public static FirstCaptureAction DecideAfterFirstCapture(RenderCheckEnvironment env, bool firstCaptureBlank)
    {
        if (!env.CanTrustCapture) return FirstCaptureAction.SkipInconclusive;
        return firstCaptureBlank ? FirstCaptureAction.RepeatAfterPause : FirstCaptureAction.GoodStart;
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
            return GoodStart(pending, markerKind, isPostFallbackRecreatedWindow);

        if (secondEnv is null || secondCaptureBlank is null || !secondEnv.Value.CanTrustCapture)
            return Inconclusive(pending);

        if (!secondCaptureBlank.Value)
            return GoodStart(pending, markerKind, isPostFallbackRecreatedWindow);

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

    public static int ParsePendingFailures(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        try
        {
            var model = JsonSerializer.Deserialize<PendingState>(json);
            return model is null || model.ConsecutiveBlankStarts < 0 ? 0 : model.ConsecutiveBlankStarts;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    public static string SerializePendingFailures(int count) =>
        JsonSerializer.Serialize(new PendingState(Math.Max(0, count)));

    private static RenderCheckDecision Inconclusive(int pending) =>
        new(
            RenderCheckOutcome.Inconclusive,
            NextPendingFailures: pending,
            SwitchToSoftwareInSession: false,
            RecreateWindow: false,
            WriteAppMarker: false,
            RemoveAppMarker: false);

    private static RenderCheckDecision GoodStart(int pending, RenderMarkerKind markerKind, bool isPostFallbackRecreatedWindow)
    {
        if (isPostFallbackRecreatedWindow)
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
            RemoveAppMarker: markerKind == RenderMarkerKind.AppOwned);
    }

    private sealed record PendingState(
        [property: System.Text.Json.Serialization.JsonPropertyName("consecutiveBlankStarts")] int ConsecutiveBlankStarts);
}
