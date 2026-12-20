using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace AutomationPortal.ShotHarness;

/// <summary>Win32 calls for a private, never-shown desktop: the app runs there, so no window appears on the person's screen and nothing takes their focus.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktopW(string name, string? device, IntPtr devMode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? app, string cmd, IntPtr pa, IntPtr ta, bool inherit, int flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    private const uint GenericAll = 0x10000000;

    public sealed record WindowInfo(IntPtr Hwnd, string Class, string Title, int Width, int Height);

    public sealed class PrivateDesktop : IDisposable
    {
        public string Name { get; }
        public IntPtr Handle { get; }
        private IntPtr _process;
        private int _pid;

        public PrivateDesktop()
        {
            Name = "ap-shots-" + Guid.NewGuid().ToString("N")[..8];
            Handle = CreateDesktopW(Name, null, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
            if (Handle == IntPtr.Zero) throw new InvalidOperationException("Couldn't create the private desktop (error " + Marshal.GetLastWin32Error() + ").");
        }

        /// <summary>Starts the program on this desktop. It inherits this process's environment, so set the data-root variables first.</summary>
        public void Start(string exe, string args)
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"WinSta0\" + Name };
            if (!CreateProcessW(null, $"\"{exe}\" {args}", IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out var pi))
                throw new InvalidOperationException("Couldn't start the app (error " + Marshal.GetLastWin32Error() + ").");
            CloseHandle(pi.hThread);
            _process = pi.hProcess; _pid = pi.dwProcessId;
        }

        public bool HasExited => _process == IntPtr.Zero || WaitForSingleObject(_process, 0) == 0;

        public void Stop()
        {
            if (_process == IntPtr.Zero) return;
            try { TerminateProcess(_process, 0); WaitForSingleObject(_process, 5000); } finally { CloseHandle(_process); _process = IntPtr.Zero; }
        }

        public List<WindowInfo> Windows()
        {
            var list = new List<WindowInfo>();
            EnumDesktopWindows(Handle, (h, _) =>
            {
                if (!IsWindowVisible(h) || !GetWindowRect(h, out var r)) return true;
                var t = new StringBuilder(256); var c = new StringBuilder(256);
                GetWindowTextW(h, t, 256); GetClassNameW(h, c, 256);
                list.Add(new WindowInfo(h, c.ToString(), t.ToString(), r.Right - r.Left, r.Bottom - r.Top));
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public void Dispose() { Stop(); if (Handle != IntPtr.Zero) CloseDesktop(Handle); }
    }

    /// <summary>Moves and sizes the window without activating it.</summary>
    public static void Place(IntPtr hwnd, int x, int y, int w, int h) => SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, 0x0010 | 0x0004); // NOACTIVATE | NOZORDER

    /// <summary>The window's own pixels (PrintWindow with the full-content flag), so nothing in front matters. Null when it painted nothing.</summary>
    public static Bitmap? CaptureBitmap(IntPtr hwnd, out string why)
    {
        why = "";
        if (!GetWindowRect(hwnd, out var r)) { why = "no rectangle"; return null; }
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w < 50 || h < 50) { why = "too small"; return null; }
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            try { if (!PrintWindow(hwnd, dc, 2)) { why = "PrintWindow failed"; bmp.Dispose(); return null; } }
            finally { g.ReleaseHdc(dc); }
        }
        if (IsFlat(bmp)) { why = "flat colour (nothing painted)"; bmp.Dispose(); return null; }
        return bmp;
    }

    public static bool Capture(IntPtr hwnd, string pngPath, out string why)
    {
        using var bmp = CaptureBitmap(hwnd, out why);
        if (bmp is null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        bmp.Save(pngPath, ImageFormat.Png);
        return true;
    }

    /// <summary>An overlay window (Quick Run, the palette, the Quick Panel) placed over a dimmed capture of the main window, as it looks in use.</summary>
    public static bool Composite(IntPtr main, IntPtr overlay, string pngPath, out string why)
    {
        using var back = CaptureBitmap(main, out why);
        using var front = back is null ? null : CaptureBitmap(overlay, out why);
        if (back is null || front is null) return false;
        using (var g = Graphics.FromImage(back))
        {
            using (var dim = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(dim, 0, 0, back.Width, back.Height);
            g.DrawImage(front, (back.Width - front.Width) / 2, Math.Min(90, Math.Max(0, back.Height - front.Height)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        back.Save(pngPath, ImageFormat.Png);
        return true;
    }

    private static bool IsFlat(Bitmap bmp)
    {
        var first = bmp.GetPixel(0, 0).ToArgb();
        for (int y = 0; y < bmp.Height; y += 7)
            for (int x = 0; x < bmp.Width; x += 5)
                if (bmp.GetPixel(x, y).ToArgb() != first) return false;
        return true;
    }
}
