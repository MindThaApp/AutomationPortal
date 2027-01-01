namespace Portal.Shell.Flyouts;

/// <summary>
/// Why a light-dismiss flyout or transient overlay was dismissed.
/// </summary>
internal enum FlyoutDismissReason
{
    None = 0,
    OutsideClick,
    Deactivated,
    EscapeKey,
    SecondTrayClick,
    SupersededByOtherFlyout,
    SessionLock,
    SessionUnlock,
    PowerSuspend,
    PowerResume,
    DisplayChanged,
    DpiChanged,
    ExplorerRestarted,
    ProgrammaticHide,
    WindowClosing,
}

/// <summary>
/// Lifecycle states for a reusable flyout window.
/// </summary>
internal enum FlyoutLifecycleState
{
    Hidden = 0,
    Showing,
    Open,
    Hiding,
    Closed,
}

/// <summary>
/// Result of evaluating a tray icon click against a flyout's current and recent state.
/// </summary>
internal enum TrayClickAction
{
    Show = 0,
    Hide,
    SuppressReopen,
}

/// <summary>
/// Represents an active flyout managed by <see cref="FlyoutInstanceRegistry"/>.
/// </summary>
internal interface ILightDismissFlyoutInstance
{
    bool IsOpen { get; }
    void Dismiss(FlyoutDismissReason reason);
}

/// <summary>
/// Enforces single-instance light-dismiss flyout semantics and broadcasts system-wide dismissals.
/// </summary>
internal sealed class FlyoutInstanceRegistry
{
    public static FlyoutInstanceRegistry Shared { get; } = new();

    private readonly object _gate = new();
    private readonly List<ILightDismissFlyoutInstance> _active = [];

    public ILightDismissFlyoutInstance? Active
    {
        get
        {
            lock (_gate) return _active.Count > 0 ? _active[^1] : null;
        }
    }

    public int ActiveCount
    {
        get
        {
            lock (_gate) return _active.Count;
        }
    }

    /// <summary>
    /// Registers an opening flyout and dismisses any other active flyout first.
    /// </summary>
    public void RegisterOpen(ILightDismissFlyoutInstance instance)
    {
        List<ILightDismissFlyoutInstance> toDismiss;
        lock (_gate)
        {
            toDismiss = _active.Where(x => !ReferenceEquals(x, instance)).ToList();
            _active.Clear();
            _active.Add(instance);
        }

        foreach (var other in toDismiss)
            other.Dismiss(FlyoutDismissReason.SupersededByOtherFlyout);
    }

    public void Unregister(ILightDismissFlyoutInstance instance)
    {
        lock (_gate) _active.RemoveAll(x => ReferenceEquals(x, instance));
    }

    public void DismissAll(FlyoutDismissReason reason)
    {
        List<ILightDismissFlyoutInstance> snapshot;
        lock (_gate)
        {
            snapshot = _active.ToList();
            _active.Clear();
        }

        foreach (var instance in snapshot)
            instance.Dismiss(reason);
    }
}

/// <summary>
/// Pure state machine for light-dismiss flyout transitions, toggle-off grace, and system lifecycle resilience.
/// </summary>
internal sealed class LightDismissFlyoutState
{
    public const long DefaultTrayToggleGraceMs = 400;
    public const long DefaultCompanionSettleMs = 300;

    public FlyoutLifecycleState State { get; private set; } = FlyoutLifecycleState.Hidden;
    public long Generation { get; private set; }
    public bool ActivatedOnce { get; private set; }
    public FlyoutDismissReason LastDismissReason { get; private set; }
    public long LastDismissTickMs { get; private set; } = long.MinValue;
    public long TrayToggleGraceMs { get; set; } = DefaultTrayToggleGraceMs;
    public bool SuppressDpiDismiss { get; set; }

    public bool IsOpenOrShowing => State is FlyoutLifecycleState.Showing or FlyoutLifecycleState.Open;

    public bool BeginShow()
    {
        if (State == FlyoutLifecycleState.Closed) return false;
        Generation++;
        ActivatedOnce = false;
        State = FlyoutLifecycleState.Showing;
        return true;
    }

    public bool CompleteShow(long expectedGeneration)
    {
        if (State != FlyoutLifecycleState.Showing || expectedGeneration != Generation) return false;
        State = FlyoutLifecycleState.Open;
        return true;
    }

    public void MarkActivated()
    {
        if (IsOpenOrShowing) ActivatedOnce = true;
    }

    public bool BeginHide(FlyoutDismissReason reason, long nowMs, out long generation)
    {
        if (State is FlyoutLifecycleState.Hidden or FlyoutLifecycleState.Hiding or FlyoutLifecycleState.Closed)
        {
            generation = Generation;
            return false;
        }

        State = FlyoutLifecycleState.Hiding;
        generation = ++Generation;
        LastDismissReason = reason;
        LastDismissTickMs = nowMs;
        return true;
    }

    public void CompleteHide(long expectedGeneration)
    {
        if (State == FlyoutLifecycleState.Hiding && Generation == expectedGeneration)
            State = FlyoutLifecycleState.Hidden;
    }

    public bool MarkClosed()
    {
        if (State == FlyoutLifecycleState.Closed) return false;
        State = FlyoutLifecycleState.Closed;
        Generation++;
        return true;
    }

    public bool WasJustDismissedByDeactivation(long nowMs)
    {
        if (State != FlyoutLifecycleState.Hidden) return false;
        if (LastDismissReason is not (FlyoutDismissReason.Deactivated or FlyoutDismissReason.OutsideClick))
            return false;
        if (LastDismissTickMs == long.MinValue) return false;
        var elapsed = nowMs - LastDismissTickMs;
        return elapsed >= 0 && elapsed < TrayToggleGraceMs;
    }

    public void ClearGrace()
    {
        LastDismissTickMs = long.MinValue;
        LastDismissReason = FlyoutDismissReason.None;
    }

    public TrayClickAction HandleTrayClick(long nowMs)
    {
        if (IsOpenOrShowing) return TrayClickAction.Hide;
        if (WasJustDismissedByDeactivation(nowMs))
        {
            ClearGrace();
            return TrayClickAction.SuppressReopen;
        }
        return TrayClickAction.Show;
    }

    public bool ShouldDismissOnDeactivation(
        IntPtr activatingOrForegroundHwnd,
        IntPtr selfHwnd,
        IntPtr companionHwnd,
        bool companionInteracting,
        long msSinceCompanionRelease,
        bool keepOnFocusLoss,
        bool isOwnedPopup,
        bool requirePriorActivation = true)
    {
        if (!IsOpenOrShowing) return false;
        if (keepOnFocusLoss) return false;
        if (requirePriorActivation && !ActivatedOnce) return false;
        if (activatingOrForegroundHwnd == selfHwnd) return false;
        if (isOwnedPopup) return false;
        if (companionHwnd != IntPtr.Zero && activatingOrForegroundHwnd == companionHwnd) return false;
        if (companionInteracting || msSinceCompanionRelease < DefaultCompanionSettleMs) return false;
        return true;
    }

    public bool ShouldDismissOnEscape(bool escapeIntercepted)
    {
        if (!IsOpenOrShowing) return false;
        return !escapeIntercepted;
    }

    public bool ShouldDismissOnSystemEvent(FlyoutDismissReason reason)
    {
        if (!IsOpenOrShowing) return false;
        if (reason == FlyoutDismissReason.DpiChanged && SuppressDpiDismiss) return false;
        return reason is FlyoutDismissReason.SessionLock
            or FlyoutDismissReason.SessionUnlock
            or FlyoutDismissReason.PowerSuspend
            or FlyoutDismissReason.PowerResume
            or FlyoutDismissReason.DisplayChanged
            or FlyoutDismissReason.DpiChanged
            or FlyoutDismissReason.ExplorerRestarted;
    }
}
