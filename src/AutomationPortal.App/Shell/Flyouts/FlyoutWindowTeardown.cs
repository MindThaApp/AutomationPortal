using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using Wpf.Ui.Controls;

namespace Portal.Shell.Flyouts;

/// <summary>
/// Shared DWM, backdrop, foreground-activation, and Win32 teardown helpers so hidden flyouts and overlays
/// never leave lingering transparent HWNDs or DWM drop shadows.
/// </summary>
internal static class FlyoutWindowTeardown
{
    public const int DwmCornerDoNotRound = 1;
    public const int DwmCornerRound = 2;
    public const int DwmCornerRoundSmall = 3;

    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmncrpUseWindowStyle = 0;
    private const int DwmncrpDisabled = 1;
    private const int DwmwaCloak = 13;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    private const int SwHide = 0;
    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNozorder = 0x0004;
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpHidewindow = 0x0080;
    private const uint GwOwner = 4;
    private const uint GaRootOwner = 3;
    private const uint AsfwAny = unchecked((uint)-1);

    private sealed class BackdropState
    {
        public bool Suspended;
        public WindowBackdropType? SavedBackdrop;
    }

    private static readonly ConditionalWeakTable<Window, BackdropState> s_backdrops = new();

    public static void SetBackdropSuspended(Window window, bool suspended)
    {
        var state = s_backdrops.GetOrCreateValue(window);
        if (suspended && !state.Suspended && window is FluentWindow fw && fw.WindowBackdropType != WindowBackdropType.None)
            state.SavedBackdrop = fw.WindowBackdropType;
        state.Suspended = suspended;
    }

    public static bool IsBackdropSuspended(Window window) =>
        s_backdrops.TryGetValue(window, out var state) && state.Suspended;

    public static void ApplyNoActivateStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        if ((exStyle.ToInt64() & WsExNoActivate) == 0)
            _ = SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle.ToInt64() | WsExNoActivate));
    }

    /// <summary>
    /// Restores DWM non-client shadow/corners, uncloaks the HWND, and restores the window's backdrop before showing.
    /// </summary>
    public static void PrepareShow(
        Window window,
        IntPtr hwnd,
        bool applyCardChrome = false,
        int cornerPreference = DwmCornerRound,
        bool restoreBackdrop = true,
        WindowBackdropType? targetBackdrop = null)
    {
        if (hwnd != IntPtr.Zero)
        {
            var cloak = 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref cloak, sizeof(int));
            var policy = DwmncrpUseWindowStyle;
            _ = DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref policy, sizeof(int));
            if (applyCardChrome)
            {
                var corner = cornerPreference;
                _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
                var noBorder = DwmwaColorNone;
                _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
            }
        }

        if (restoreBackdrop)
        {
            SetBackdropSuspended(window, false);
            if (window is FluentWindow fw)
            {
                s_backdrops.TryGetValue(window, out var state);
                var wanted = targetBackdrop ?? state?.SavedBackdrop ?? fw.WindowBackdropType;
                var effective = HighContrast.Backdrop(wanted);
                // In high contrast the backdrop type is left alone (changing it rebuilds the chrome, which can fail there); the window goes solid instead.
                if (HighContrast.Active) { HighContrast.ApplyBackdrop(fw); return; }
                try
                {
                    fw.WindowBackdropType = effective;
                    if (hwnd != IntPtr.Zero && effective != WindowBackdropType.None)
                        WindowBackdrop.ApplyBackdrop(fw, effective);
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// Cancels animations/timers, clears WPF-UI WindowBackdrop and DWM shadow/composition state, and hides via both
    /// <see cref="Window.Hide"/> and Win32 <c>ShowWindow(SW_HIDE)</c>.
    /// </summary>
    public static void SafeHide(Window window, IntPtr hwnd, Action? cancelAnimations = null, bool clearBackdrop = true)
    {
        try { cancelAnimations?.Invoke(); } catch { }
        try
        {
            window.BeginAnimation(UIElement.OpacityProperty, null);
            window.Opacity = 1;
            if (window.Content is FrameworkElement content)
            {
                content.BeginAnimation(UIElement.OpacityProperty, null);
                content.Opacity = 1;
                if (content.RenderTransform is TranslateTransform tt)
                {
                    tt.BeginAnimation(TranslateTransform.XProperty, null);
                    tt.BeginAnimation(TranslateTransform.YProperty, null);
                    tt.X = 0;
                    tt.Y = 0;
                }
            }
        }
        catch { }

        if (clearBackdrop)
        {
            SetBackdropSuspended(window, true);
            if (window is FluentWindow fw)
            {
                try { WindowBackdrop.RemoveBackdrop(fw); } catch { }
                try { WindowBackdrop.RemoveBackground(fw); } catch { }
                if (!HighContrast.Active) try { fw.WindowBackdropType = WindowBackdropType.None; } catch { }
            }
            if (hwnd != IntPtr.Zero)
            {
                try { WindowBackdrop.RemoveBackdrop(hwnd); } catch { }
            }
        }

        if (hwnd != IntPtr.Zero)
        {
            var policy = DwmncrpDisabled;
            _ = DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref policy, sizeof(int));
            var cloak = 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref cloak, sizeof(int));
        }

        try { if (window.IsVisible) window.Hide(); } catch { }

        if (hwnd != IntPtr.Zero)
        {
            _ = ShowWindow(hwnd, SwHide);
            _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpHidewindow | SwpNoactivate | SwpNomove | SwpNosize | SwpNozorder);
        }
    }

    /// <summary>
    /// Reliably moves foreground activation to <paramref name="hwnd"/> so subsequent deactivation transitions fire.
    /// Honors <see cref="WindowActivation.Suppressed"/>.
    /// </summary>
    public static bool TryForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || WindowActivation.Suppressed) return false;
        if (GetForegroundWindow() == hwnd) return true;

        _ = AllowSetForegroundWindow(AsfwAny);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return true;

        var fg = GetForegroundWindow();
        var fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0u;
        var curThread = GetCurrentThreadId();
        if (fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true))
        {
            try
            {
                _ = BringWindowToTop(hwnd);
                _ = SetForegroundWindow(hwnd);
            }
            finally
            {
                _ = AttachThreadInput(curThread, fgThread, false);
            }
        }
        else
        {
            _ = BringWindowToTop(hwnd);
            _ = SetForegroundWindow(hwnd);
        }

        return GetForegroundWindow() == hwnd;
    }

    /// <summary>
    /// True when <paramref name="candidateHwnd"/> is a child or owned popup (e.g., ContextMenu, ComboBox, ToolTip) of <paramref name="ownerHwnd"/>.
    /// </summary>
    public static bool IsOwnedPopup(IntPtr candidateHwnd, IntPtr ownerHwnd)
    {
        if (candidateHwnd == IntPtr.Zero || ownerHwnd == IntPtr.Zero || candidateHwnd == ownerHwnd) return false;
        if (IsChild(ownerHwnd, candidateHwnd)) return true;
        if (GetAncestor(candidateHwnd, GaRootOwner) == ownerHwnd) return true;

        var cur = candidateHwnd;
        for (var i = 0; i < 8 && cur != IntPtr.Zero; i++)
        {
            var owner = GetWindow(cur, GwOwner);
            if (owner == IntPtr.Zero) break;
            if (owner == ownerHwnd) return true;
            cur = owner;
        }

        return false;
    }

    public static bool IsWindowVisibleNative(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindowVisible(hwnd);

    public static IntPtr GetForegroundNative() => GetForegroundWindow();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
}
