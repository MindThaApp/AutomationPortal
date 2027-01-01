using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace Portal.Shell.Flyouts;

/// <summary>
/// Controls light-dismiss activation, Escape handling, single-instance guarding, system lifecycle dismissal,
/// and ghost-free DWM/backdrop teardown for WPF flyout windows.
/// </summary>
internal sealed class LightDismissFlyoutController : ILightDismissFlyoutInstance, IDisposable
{
    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly LightDismissFlyoutState _state = new();
    private readonly int _cornerPreference;
    private readonly WindowBackdropType? _backdropType;
    private readonly bool _topmost;
    private readonly bool _closeOnHide;
    private IntPtr _hwnd;
    private WindowLifecycleSubclass? _lifecycle;
    private DispatcherTimer? _watch;
    private IntPtr _foregroundAtOpen;
    private bool _allowClose;
    private bool _disposed;

    public LightDismissFlyoutController(
        Window window,
        FrameworkElement root,
        int cornerPreference = FlyoutWindowTeardown.DwmCornerRound,
        WindowBackdropType? backdropType = null,
        bool topmost = true,
        bool closeOnHide = false)
    {
        _window = window;
        _root = root;
        _cornerPreference = cornerPreference;
        _backdropType = backdropType ?? (window is FluentWindow fw ? fw.WindowBackdropType : null);
        _topmost = topmost;
        _closeOnHide = closeOnHide;

        window.Activated += (_, _) => OnWindowActivated(isActive: true);
        window.Deactivated += (_, _) => OnWindowActivated(isActive: false);
        window.Closing += (_, e) =>
        {
            if (_allowClose || _disposed) return;
            e.Cancel = true;
            Hide(FlyoutDismissReason.WindowClosing);
        };
        window.Closed += (_, _) => Dispose();
        window.PreviewKeyDown += OnPreviewKeyDown;
    }

    public IntPtr Hwnd => _hwnd;
    public bool IsOpen => _state.IsOpenOrShowing;
    public bool JustDeactivated => _state.WasJustDismissedByDeactivation(Environment.TickCount64);
    public LightDismissFlyoutState State => _state;

    public Func<bool>? EscapeIntercept { get; set; }
    public Func<bool>? KeepOnFocusLoss { get; set; }
    public Action? CancelAnimations { get; set; }

    public IntPtr CompanionHwnd { get; set; }
    public Func<bool>? CompanionInteracting { get; set; }
    public Func<long>? CompanionReleaseTick { get; set; }

    public event Action<FlyoutDismissReason>? Dismissed;

    private bool Interacting => CompanionInteracting?.Invoke() ?? false;
    private long SinceRelease => CompanionReleaseTick is { } f ? Environment.TickCount64 - f() : long.MaxValue;

    public TrayClickAction HandleTrayClick() => _state.HandleTrayClick(Environment.TickCount64);

    public void Show(Action layoutBeforeShow, Action? afterShow = null)
    {
        if (_disposed || !_state.BeginShow()) return;
        var generation = _state.Generation;

        FlyoutInstanceRegistry.Shared.RegisterOpen(this);
        CancelAnimations?.Invoke();

        EnsureLifecycleAttached();
        FlyoutWindowTeardown.PrepareShow(
            _window,
            _hwnd,
            applyCardChrome: true,
            cornerPreference: _cornerPreference,
            restoreBackdrop: true,
            targetBackdrop: _backdropType);

        _window.WindowStartupLocation = WindowStartupLocation.Manual;
        if (!WindowActivation.Suppressed)
            _window.Topmost = _topmost;
        _window.ShowActivated = !WindowActivation.Suppressed;

        RunWithSuppressedDpiDismiss(layoutBeforeShow);

        if (!_window.IsVisible)
            _window.Show();
        _window.UpdateLayout();

        RunWithSuppressedDpiDismiss(layoutBeforeShow);

        if (_hwnd != IntPtr.Zero)
        {
            var after = _topmost && !WindowActivation.Suppressed ? HwndTopmost : IntPtr.Zero;
            var flags = SwpNomove | SwpNosize | SwpShowwindow | (after == IntPtr.Zero ? SwpNozorder : 0u) | (WindowActivation.Suppressed ? SwpNoactivate : 0u);
            _ = SetWindowPos(_hwnd, after, 0, 0, 0, 0, flags);
        }

        if (!WindowActivation.Suppressed)
        {
            _window.Activate();
            var forced = FlyoutWindowTeardown.TryForceForeground(_hwnd);
            if (forced || FlyoutWindowTeardown.GetForegroundNative() == _hwnd)
                _state.MarkActivated();
        }

        _foregroundAtOpen = FlyoutWindowTeardown.GetForegroundNative();
        _state.CompleteShow(generation);

        if (!_state.ActivatedOnce && IsOpen && !WindowActivation.Suppressed)
            StartWatch();

        afterShow?.Invoke();
    }

    public void Relayout(Action layoutAction)
    {
        if (!IsOpen) return;
        RunWithSuppressedDpiDismiss(layoutAction);
    }

    public void Hide() => Hide(FlyoutDismissReason.ProgrammaticHide);

    public void Hide(FlyoutDismissReason reason)
    {
        if (_disposed || !_state.BeginHide(reason, Environment.TickCount64, out var generation)) return;
        _watch?.Stop();
        FlyoutInstanceRegistry.Shared.Unregister(this);
        FlyoutWindowTeardown.SafeHide(_window, _hwnd, CancelAnimations, clearBackdrop: true);
        _state.CompleteHide(generation);
        Dismissed?.Invoke(reason);

        if (_closeOnHide && !_allowClose && !_disposed)
            Quit();
    }

    public void Dismiss(FlyoutDismissReason reason) => Hide(reason);

    public void DebugDeactivate() => HandleDeactivation(IntPtr.Zero, forceCheck: true);

    public void Quit()
    {
        if (_disposed) return;
        _allowClose = true;
        Hide(FlyoutDismissReason.ProgrammaticHide);
        _state.MarkClosed();
        _lifecycle?.Dispose();
        _lifecycle = null;
        _disposed = true;
        try { _window.Close(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _allowClose = true;
        _watch?.Stop();
        FlyoutInstanceRegistry.Shared.Unregister(this);
        _state.MarkClosed();
        _lifecycle?.Dispose();
        _lifecycle = null;
        _disposed = true;
    }

    private void EnsureLifecycleAttached()
    {
        if (_hwnd == IntPtr.Zero)
            _hwnd = new WindowInteropHelper(_window).EnsureHandle();
        if (_lifecycle is not null || _hwnd == IntPtr.Zero)
            return;

        var lifecycle = new WindowLifecycleSubclass(_hwnd, subclassId: 101);
        lifecycle.ActivateChanged += (active, otherHwnd) =>
        {
            if (active)
            {
                _state.MarkActivated();
                _watch?.Stop();
            }
            else
            {
                HandleDeactivation(otherHwnd);
            }
        };
        lifecycle.EscapeKeyPressed += () => HandleEscape();
        lifecycle.CloseRequested += () =>
        {
            if (_allowClose || _disposed) return false;
            Hide(FlyoutDismissReason.WindowClosing);
            return true;
        };
        lifecycle.SystemLifecycleEvent += OnSystemLifecycleEvent;
        _lifecycle = lifecycle;
    }

    private void RunWithSuppressedDpiDismiss(Action action)
    {
        _state.SuppressDpiDismiss = true;
        try { action(); }
        finally { _state.SuppressDpiDismiss = false; }
    }

    private void OnWindowActivated(bool isActive)
    {
        if (isActive)
        {
            _state.MarkActivated();
            _watch?.Stop();
            return;
        }
        HandleDeactivation(IntPtr.Zero);
    }

    private void HandleDeactivation(IntPtr otherHwnd, bool forceCheck = false)
    {
        if (!IsOpen) return;
        if (!forceCheck && _state.State == FlyoutLifecycleState.Showing) return;
        if (KeepOnFocusLoss?.Invoke() == true) return;

        var fg = otherHwnd != IntPtr.Zero ? otherHwnd : FlyoutWindowTeardown.GetForegroundNative();
        if (FlyoutWindowTeardown.IsOwnedPopup(fg, _hwnd))
        {
            StartWatch();
            return;
        }

        if (CompanionHwnd != IntPtr.Zero && (fg == CompanionHwnd || Interacting || SinceRelease < LightDismissFlyoutState.DefaultCompanionSettleMs))
        {
            StartWatch();
            return;
        }

        if (_state.ShouldDismissOnDeactivation(
            fg,
            _hwnd,
            CompanionHwnd,
            Interacting,
            SinceRelease,
            keepOnFocusLoss: false,
            isOwnedPopup: false,
            requirePriorActivation: !forceCheck))
        {
            Hide(FlyoutDismissReason.Deactivated);
            return;
        }

        if (!_state.ActivatedOnce && fg != IntPtr.Zero && fg != _foregroundAtOpen && fg != _hwnd && fg != CompanionHwnd)
            Hide(FlyoutDismissReason.OutsideClick);
    }

    private void StartWatch()
    {
        if (_watch is null)
        {
            _watch = new DispatcherTimer(DispatcherPriority.Input, _window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(100),
            };
            _watch.Tick += (_, _) => WatchTick();
        }
        if (!_watch.IsEnabled) _watch.Start();
    }

    private void WatchTick()
    {
        if (!IsOpen)
        {
            _watch?.Stop();
            return;
        }

        var fg = FlyoutWindowTeardown.GetForegroundNative();
        if (fg == _hwnd)
        {
            _state.MarkActivated();
            _watch?.Stop();
            return;
        }

        if (KeepOnFocusLoss?.Invoke() == true) return;
        if (FlyoutWindowTeardown.IsOwnedPopup(fg, _hwnd)) return;

        if (_state.ActivatedOnce)
        {
            if (_state.ShouldDismissOnDeactivation(fg, _hwnd, CompanionHwnd, Interacting, SinceRelease, false, false, requirePriorActivation: true))
                Hide(FlyoutDismissReason.Deactivated);
            return;
        }

        if (fg != IntPtr.Zero && fg != _foregroundAtOpen && fg != CompanionHwnd && !Interacting)
            Hide(FlyoutDismissReason.OutsideClick);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (e.OriginalSource is ComboBox { IsDropDownOpen: true }) return;
        e.Handled = true;
        HandleEscape();
    }

    private void HandleEscape()
    {
        if (!IsOpen) return;
        var intercepted = EscapeIntercept?.Invoke() == true;
        if (!_state.ShouldDismissOnEscape(intercepted)) return;
        Hide(FlyoutDismissReason.EscapeKey);
    }

    private void OnSystemLifecycleEvent(FlyoutDismissReason reason)
    {
        if (!_state.ShouldDismissOnSystemEvent(reason)) return;
        Hide(reason);
    }

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNosize = 0x1;
    private const uint SwpNomove = 0x2;
    private const uint SwpNozorder = 0x4;
    private const uint SwpNoactivate = 0x10;
    private const uint SwpShowwindow = 0x40;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
