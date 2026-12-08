using System.Runtime.InteropServices;

namespace Portal.Shell.Flyouts;

/// <summary>
/// Subclasses a WPF HWND to observe activation transitions, escape keys, close attempts, session lock/unlock,
/// sleep/resume, display/DPI changes, and Explorer taskbar restarts.
/// </summary>
internal sealed class WindowLifecycleSubclass : IDisposable
{
    private const uint WmClose = 0x0010;
    private const uint WmActivate = 0x0006;
    private const uint WmKeyDown = 0x0100;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmWtsSessionChange = 0x02B1;
    private const uint WmNcDestroy = 0x0082;

    private const int WaInactive = 0;
    private const int VkEscape = 0x1B;

    private const int WtsSessionLock = 0x7;
    private const int WtsSessionUnlock = 0x8;
    private const uint NotifyForThisSession = 0;

    private const int PbtApmSuspend = 0x4;
    private const int PbtApmResumeSuspend = 0x7;
    private const int PbtApmResumeAutomatic = 0x12;

    private static readonly uint s_taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

    private readonly IntPtr _hwnd;
    private readonly UIntPtr _subclassId;
    private readonly SubclassProc _proc;
    private readonly GCHandle _selfHandle;
    private bool _wtsRegistered;
    private bool _disposed;

    public event Action<bool, IntPtr>? ActivateChanged;
    public event Action? EscapeKeyPressed;
    public event Func<bool>? CloseRequested;
    public event Action<FlyoutDismissReason>? SystemLifecycleEvent;

    public WindowLifecycleSubclass(IntPtr hwnd, uint subclassId = 101)
    {
        _hwnd = hwnd;
        _subclassId = new UIntPtr(subclassId);
        _proc = WindowProc;
        _selfHandle = GCHandle.Alloc(this);

        if (_hwnd != IntPtr.Zero)
        {
            _ = SetWindowSubclass(_hwnd, _proc, _subclassId, GCHandle.ToIntPtr(_selfHandle));
            _wtsRegistered = WTSRegisterSessionNotification(_hwnd, NotifyForThisSession);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            if (_wtsRegistered)
            {
                _ = WTSUnRegisterSessionNotification(_hwnd);
                _wtsRegistered = false;
            }
            _ = RemoveWindowSubclass(_hwnd, _proc, _subclassId);
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (dwRefData != UIntPtr.Zero && GCHandle.FromIntPtr((IntPtr)dwRefData.ToUInt64()).Target is WindowLifecycleSubclass owner)
        {
            if (owner.TryHandleMessage(hWnd, msg, wParam, lParam, out var result))
                return result;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private bool TryHandleMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (_disposed) return false;

        if (s_taskbarCreatedMsg != 0 && msg == s_taskbarCreatedMsg)
        {
            SystemLifecycleEvent?.Invoke(FlyoutDismissReason.ExplorerRestarted);
            return false;
        }

        switch (msg)
        {
            case WmActivate:
                var activeState = (int)(wParam.ToInt64() & 0xFFFF);
                ActivateChanged?.Invoke(activeState != WaInactive, lParam);
                return false;

            case WmKeyDown:
                if (wParam.ToInt64() == VkEscape)
                    EscapeKeyPressed?.Invoke();
                return false;

            case WmClose:
                if (CloseRequested is { } handler && handler())
                {
                    result = IntPtr.Zero;
                    return true;
                }
                return false;

            case WmWtsSessionChange:
                switch ((int)wParam.ToInt64())
                {
                    case WtsSessionLock:
                        SystemLifecycleEvent?.Invoke(FlyoutDismissReason.SessionLock);
                        break;
                    case WtsSessionUnlock:
                        SystemLifecycleEvent?.Invoke(FlyoutDismissReason.SessionUnlock);
                        break;
                }
                return false;

            case WmPowerBroadcast:
                switch ((int)wParam.ToInt64())
                {
                    case PbtApmSuspend:
                        SystemLifecycleEvent?.Invoke(FlyoutDismissReason.PowerSuspend);
                        break;
                    case PbtApmResumeSuspend:
                    case PbtApmResumeAutomatic:
                        SystemLifecycleEvent?.Invoke(FlyoutDismissReason.PowerResume);
                        break;
                }
                return false;

            case WmDisplayChange:
                SystemLifecycleEvent?.Invoke(FlyoutDismissReason.DisplayChanged);
                return false;

            case WmDpiChanged:
                SystemLifecycleEvent?.Invoke(FlyoutDismissReason.DpiChanged);
                return false;

            case WmNcDestroy:
                var next = DefSubclassProc(hWnd, msg, wParam, lParam);
                Dispose();
                result = next;
                return true;

            default:
                return false;
        }
    }

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}
