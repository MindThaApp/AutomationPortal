namespace AutomationPortal.Actions.Documents;

/// <summary>Where the on-device picture features stand on this PC.</summary>
public enum OnDeviceImagingState { Ready, NotReady, NotSupported, DisabledByUser, Unavailable }

/// <summary>A cut-out picture: PNG bytes with a transparent background.</summary>
public sealed record CutOutPicture(byte[] Png, int Width, int Height);

/// <summary>
/// The Windows on-device picture features (Copilot+ PC, packaged app), supplied by the host through <see cref="OnDeviceImaging.Provider"/>.
/// Implementations only read the bytes they are given; callers write any result to a new file.
/// </summary>
public interface IOnDeviceImaging
{
    Task<OnDeviceImagingState> GetStateAsync(CancellationToken ct);
    /// <summary>Asks Windows to set the features up. Null on success, otherwise a plain-English problem.</summary>
    Task<string?> EnsureReadyAsync(CancellationToken ct);
    /// <summary>The main subject with a transparent background, or null when none was found.</summary>
    Task<CutOutPicture?> RemoveBackgroundAsync(byte[] image, CancellationToken ct);
    /// <summary>The text in the picture, or null when none was found.</summary>
    Task<string?> RecognizeTextAsync(byte[] image, CancellationToken ct);
}

public static class OnDeviceImaging
{
    /// <summary>Set by the host at start-up. Null means the features aren't offered at all (CLI, tests).</summary>
    public static IOnDeviceImaging? Provider { get; set; }

    public static string NeedsCopilotPc => Strings.Get("OnDeviceImaging_Reason_NeedsCopilotPc");

    /// <summary>Null when the features can be used now, otherwise the sentence that says why not (also the tooltip for a disabled button).</summary>
    public static async Task<string?> UnavailableReasonAsync(CancellationToken ct, IOnDeviceImaging? provider = null)
    {
        provider ??= Provider;
        if (provider is null) return NeedsCopilotPc;
        OnDeviceImagingState state;
        try { state = await provider.GetStateAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return NeedsCopilotPc; }
        switch (state)
        {
            case OnDeviceImagingState.Ready: return null;
            case OnDeviceImagingState.NotReady:
                try { return await provider.EnsureReadyAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return Strings.Get("OnDeviceImaging_Reason_SetupFailed"); }
            case OnDeviceImagingState.DisabledByUser: return Strings.Get("OnDeviceImaging_Reason_Disabled");
            default: return NeedsCopilotPc;
        }
    }
}
