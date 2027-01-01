using System.Drawing;
using System.Drawing.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationPortal.Core;

namespace AutomationPortal.App.Infrastructure;

internal enum RenderHealthAction
{
    SkipDesktopHidden,
    PaintedOk,
    RetryOnce,
    FallbackToSoftware,
    StillBlankInSoftware,
}

/// <summary>
/// Pure decision and strike-tracking logic for <see cref="RenderHealth"/>: never treats a locked/disconnected desktop as a
/// GPU failure, retries once before switching to software rendering, and only persists the permanent marker after two
/// confirmed blank-window runs.
/// </summary>
internal static class RenderHealthPolicy
{
    private const string StrikeValue = "strike";
    private const string OkValue = "ok";
    private const string PermanentValue = "permanent";

    public static string MarkerFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "software-render");

    public static string StateFile(AutomationPortalPaths paths) => Path.Combine(paths.LocalRoot, "software-render-state");

    public static bool HasPermanentMarker(AutomationPortalPaths paths) => File.Exists(MarkerFile(paths));

    public static RenderHealthAction Evaluate(bool desktopShown, bool isBlank, bool alreadyRetried, bool fallbackAllowed)
    {
        if (!desktopShown) return RenderHealthAction.SkipDesktopHidden;
        if (!isBlank) return RenderHealthAction.PaintedOk;
        if (!fallbackAllowed) return RenderHealthAction.StillBlankInSoftware;
        return alreadyRetried ? RenderHealthAction.FallbackToSoftware : RenderHealthAction.RetryOnce;
    }

    /// <summary>
    /// Records a confirmed blank-window fallback in <see cref="AutomationPortalPaths.LocalRoot"/>.
    /// First hit records a strike only (next start retries hardware rendering); a second consecutive hit writes the
    /// permanent software-render marker. Returns true when promoted to the permanent marker.
    /// </summary>
    public static bool RecordConfirmedBlankHit(AutomationPortalPaths paths)
    {
        Directory.CreateDirectory(paths.LocalRoot);
        var statePath = StateFile(paths);
        var hadPriorStrike = File.Exists(statePath)
            && string.Equals(File.ReadAllText(statePath).Trim(), StrikeValue, StringComparison.OrdinalIgnoreCase);

        if (hadPriorStrike)
        {
            File.WriteAllText(MarkerFile(paths), "Hardware rendering gave a blank window on consecutive runs; delete this file to retry.");
            File.WriteAllText(statePath, PermanentValue);
            return true;
        }

        File.WriteAllText(statePath, StrikeValue);
        return false;
    }

    /// <summary>Clears any prior single-run strike after hardware rendering paints normally.</summary>
    public static void RecordHealthyHardwarePaint(AutomationPortalPaths paths)
    {
        var statePath = StateFile(paths);
        if (!File.Exists(statePath)) return;
        if (string.Equals(File.ReadAllText(statePath).Trim(), StrikeValue, StringComparison.OrdinalIgnoreCase))
            File.WriteAllText(statePath, OkValue);
    }
}

/// <summary>
/// Detects a main window that is shown on an active desktop but paints nothing (a GPU driver that fails WPF's hardware
/// path leaves only the backdrop color) and falls back to software rendering after one retry, persisting the marker only
/// after consecutive confirmed hits.
/// </summary>
internal static class RenderHealth
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    public static void ApplyRememberedMode(AutomationPortalPaths paths)
    {
        if (!RenderHealthPolicy.HasPermanentMarker(paths)) return;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        AppLog.Write("Software rendering is on (hardware rendering produced a blank window earlier). Delete " + RenderHealthPolicy.MarkerFile(paths) + " to retry hardware rendering.");
    }

    public static void Watch(Window window, AutomationPortalPaths paths, Action recreate)
    {
        var loadedAt = DateTime.UtcNow;
        window.ContentRendered += (_, _) =>
        {
            AppLog.Write($"Main window content rendered {(DateTime.UtcNow - loadedAt).TotalMilliseconds:N0} ms after it was created; render tier {RenderCapability.Tier >> 16}.");
            Check(window, paths, InitialDelay, alreadyRetried: false, RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly, recreate);
        };
        // ContentRendered never fires if the window is never shown, so a start-up in the tray costs nothing.
    }

    private static void Check(Window window, AutomationPortalPaths paths, TimeSpan delay, bool alreadyRetried, bool fallbackAllowed, Action recreate)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                if (!IsWindowEligible(window)) return;

                var desktopShown = IsDesktopShown();
                var isBlank = desktopShown && IsBlank(window);
                switch (RenderHealthPolicy.Evaluate(desktopShown, isBlank, alreadyRetried, fallbackAllowed))
                {
                    case RenderHealthAction.SkipDesktopHidden:
                        AppLog.Write("Render self-check skipped because the desktop is locked or disconnected.");
                        return;

                    case RenderHealthAction.PaintedOk:
                        if (RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
                            AppLog.Write("Main window paints correctly with software rendering.");
                        else
                            try { RenderHealthPolicy.RecordHealthyHardwarePaint(paths); } catch { }
                        return;

                    case RenderHealthAction.StillBlankInSoftware:
                        AppLog.Write("ERROR: main window is still blank with software rendering.");
                        return;

                    case RenderHealthAction.RetryOnce:
                        AppLog.Write($"Main window looked blank after {delay.TotalSeconds:0.#} s with hardware rendering; retrying once in {RetryDelay.TotalSeconds:0.#} s.");
                        Check(window, paths, RetryDelay, alreadyRetried: true, fallbackAllowed, recreate);
                        return;

                    case RenderHealthAction.FallbackToSoftware:
                        AppLog.Write("ERROR: main window painted no content (one flat color) on retry with hardware rendering; switching to software rendering and reopening the window.");
                        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                        try
                        {
                            var promoted = RenderHealthPolicy.RecordConfirmedBlankHit(paths);
                            AppLog.Write(promoted
                                ? "Remembered software rendering after consecutive blank-window runs."
                                : "Switched to software rendering for this session only; next launch will retry hardware rendering.");
                        }
                        catch { }
                        recreate();
                        return;
                }
            }
            catch (Exception ex) { AppLog.Write("Render self-check failed: " + ex.Message); }
        };
        timer.Start();
    }

    private static bool IsWindowEligible(Window window)
    {
        if (!window.IsVisible || window.WindowState == WindowState.Minimized) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd);
    }

    /// <summary>True when the current session is active (not RDP-disconnected) and the input desktop is open (not locked/UAC).</summary>
    internal static bool IsDesktopShown()
    {
        if (TryGetSessionConnectState(out var state) && state != WtsActive)
            return false;

        var desk = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desk == IntPtr.Zero) return false;
        CloseDesktop(desk);
        return true;
    }

    private static bool TryGetSessionConnectState(out int connectState)
    {
        connectState = WtsActive;
        var buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformation(IntPtr.Zero, WtsCurrentSession, WtsConnectStateInfoClass, out buffer, out var bytes)
                || buffer == IntPtr.Zero || bytes < sizeof(int))
            {
                return false;
            }

            connectState = Marshal.ReadInt32(buffer);
            return true;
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

    /// <summary>True when the window's own pixels (PrintWindow, so other windows in front don't matter) are all one color.</summary>
    private static bool IsBlank(Window window)
    {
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
                    else if (row[x] != first) return false;
                }
            }
            return true;
        }
        finally { bmp.UnlockBits(data); }
    }

    private const uint DesktopReadObjects = 0x0001;
    private const int WtsCurrentSession = -1;
    private const int WtsConnectStateInfoClass = 8;
    private const int WtsActive = 0;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(IntPtr hDesktop);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQuerySessionInformation(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out int pBytesReturned);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr pointer);
}
