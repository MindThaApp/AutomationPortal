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

namespace AutomationPortal.App.Infrastructure;

/// <summary>
/// Detects a main window that is shown but paints nothing (a GPU driver that fails WPF's hardware path leaves only the backdrop color)
/// and falls back to software rendering, remembering that after two consecutive failed starts and self-healing after a good start.
/// </summary>
internal static class RenderHealth
{
    private static readonly TimeSpan InitialCheckDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RepeatCaptureDelay = TimeSpan.FromSeconds(1);
    private static bool _fellBackThisSession;

    internal static string MarkerFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "software-render");
    internal static string StateFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "render-health.json");

    public static void ApplyRememberedMode(AutomationPortalPaths paths)
    {
        if (!File.Exists(MarkerFile(paths))) return;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        AppLog.Write("Software rendering is on (hardware rendering produced a blank window earlier). Delete " + MarkerFile(paths) + " to retry hardware rendering.");
    }

    public static void Watch(Window window, AutomationPortalPaths paths, Action recreate)
    {
        var loadedAt = DateTime.UtcNow;
        var isPostFallbackRecreatedWindow = _fellBackThisSession;
        window.ContentRendered += (_, _) =>
        {
            AppLog.Write($"Main window content rendered {(DateTime.UtcNow - loadedAt).TotalMilliseconds:N0} ms after it was created; render tier {RenderCapability.Tier >> 16}.");
            Check(
                window,
                paths,
                InitialCheckDelay,
                RepeatCaptureDelay,
                RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly,
                isPostFallbackRecreatedWindow,
                recreate);
        };
        // ContentRendered never fires if the window is never shown, so a start-up in the tray costs nothing.
    }

    private static void Check(
        Window window,
        AutomationPortalPaths paths,
        TimeSpan delay,
        TimeSpan repeatPause,
        bool fallbackAllowed,
        bool isPostFallbackRecreatedWindow,
        Action recreate)
    {
        var initialTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = delay };
        DispatcherTimer? repeatTimer = null;
        var closed = false;

        void StopTimers()
        {
            closed = true;
            initialTimer.Stop();
            repeatTimer?.Stop();
        }

        window.Closed += (_, _) => StopTimers();

        initialTimer.Tick += (_, _) =>
        {
            initialTimer.Stop();
            if (closed) return;
            try
            {
                var firstEnv = CaptureEnvironment(window);
                if (!firstEnv.CanTrustCapture)
                {
                    AppLog.Write("Render self-check skipped (" + DescribeUntrustedEnvironment(firstEnv) + ").");
                    return;
                }

                if (!TryIsBlank(window, out var firstBlank))
                {
                    AppLog.Write("Render self-check inconclusive (capture unavailable).");
                    return;
                }

                if (RenderHealthPolicy.DecideAfterFirstCapture(firstEnv, firstBlank) == FirstCaptureAction.GoodStart)
                {
                    var decision = RenderHealthPolicy.Evaluate(
                        firstEnv,
                        firstBlank,
                        secondEnv: null,
                        secondCaptureBlank: null,
                        ReadPendingFailures(paths),
                        fallbackAllowed,
                        InspectMarker(paths),
                        isPostFallbackRecreatedWindow);
                    ApplyDecision(paths, decision, delay, recreate);
                    return;
                }

                repeatTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = repeatPause };
                repeatTimer.Tick += (_, _) =>
                {
                    repeatTimer.Stop();
                    if (closed) return;
                    try
                    {
                        var secondEnv = CaptureEnvironment(window);
                        if (!secondEnv.CanTrustCapture)
                        {
                            AppLog.Write("Render self-check repeat skipped (" + DescribeUntrustedEnvironment(secondEnv) + ").");
                            return;
                        }

                        if (!TryIsBlank(window, out var secondBlank))
                        {
                            AppLog.Write("Render self-check repeat inconclusive (capture unavailable).");
                            return;
                        }

                        var decision = RenderHealthPolicy.Evaluate(
                            firstEnv,
                            firstBlank,
                            secondEnv,
                            secondBlank,
                            ReadPendingFailures(paths),
                            fallbackAllowed,
                            InspectMarker(paths),
                            isPostFallbackRecreatedWindow);
                        ApplyDecision(paths, decision, delay, recreate);
                    }
                    catch (Exception ex) { AppLog.Write("Render self-check failed: " + ex.Message); }
                };
                repeatTimer.Start();
            }
            catch (Exception ex) { AppLog.Write("Render self-check failed: " + ex.Message); }
        };
        initialTimer.Start();
    }

    internal static RenderMarkerKind InspectMarker(AutomationPortalPaths paths)
    {
        var file = MarkerFile(paths);
        if (!File.Exists(file)) return RenderMarkerKind.None;
        try
        {
            return RenderHealthPolicy.ClassifyMarker(exists: true, File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RenderMarkerKind.External;
        }
    }

    internal static int ReadPendingFailures(AutomationPortalPaths paths)
    {
        try
        {
            var file = StateFile(paths);
            if (!File.Exists(file)) return 0;
            return RenderHealthPolicy.ParsePendingFailures(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    internal static void WritePendingFailures(AutomationPortalPaths paths, int count)
    {
        try
        {
            var file = StateFile(paths);
            if (count <= 0 && !File.Exists(file)) return;
            AtomicFile.WriteAllText(file, RenderHealthPolicy.SerializePendingFailures(count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void ApplyPersistence(AutomationPortalPaths paths, RenderCheckDecision decision)
    {
        if (decision.Outcome == RenderCheckOutcome.Inconclusive) return;

        WritePendingFailures(paths, decision.NextPendingFailures);

        if (decision.WriteAppMarker)
        {
            try
            {
                if (InspectMarker(paths) != RenderMarkerKind.External)
                    AtomicFile.WriteAllText(MarkerFile(paths), RenderHealthPolicy.AppMarkerContent);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (decision.RemoveAppMarker)
        {
            try
            {
                var marker = MarkerFile(paths);
                if (File.Exists(marker) && InspectMarker(paths) == RenderMarkerKind.AppOwned)
                    File.Delete(marker);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void ApplyDecision(AutomationPortalPaths paths, RenderCheckDecision decision, TimeSpan delay, Action recreate)
    {
        ApplyPersistence(paths, decision);

        if (decision.Outcome == RenderCheckOutcome.GoodStart)
        {
            if (decision.RemoveAppMarker)
            {
                AppLog.Write("Main window paints correctly; removed automatic software-rendering marker so hardware rendering can be tried on the next start.");
            }
            else if (RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
            {
                AppLog.Write("Main window paints correctly with software rendering.");
            }
            return;
        }

        if (decision.Outcome != RenderCheckOutcome.FailedStart) return;

        if (!decision.SwitchToSoftwareInSession)
        {
            AppLog.Write("ERROR: main window is still blank with software rendering.");
            return;
        }

        var markerNote = decision.WriteAppMarker
            ? " Wrote software-rendering marker after consecutive failed starts."
            : $" Recorded failed start ({decision.NextPendingFailures}/{RenderHealthPolicy.FailuresBeforeMarker} before saving permanent software-rendering marker).";
        AppLog.Write("ERROR: main window painted no content (one flat color) after " + delay.TotalSeconds + " s with hardware rendering; the graphics driver is likely failing. Switching to software rendering and reopening the window." + markerNote);

        _fellBackThisSession = true;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (decision.RecreateWindow) recreate();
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

    private static string DescribeUntrustedEnvironment(RenderCheckEnvironment env)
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

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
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
