using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AutomationPortal.App.Infrastructure;

/// <summary>
/// Captures a window-only screenshot of an Automation Portal window via Win32 <c>PrintWindow</c>.
/// Verifies the target HWND belongs to the current process; never captures the desktop or other apps.
/// </summary>
internal static class WindowScreenshot
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const int BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int MaxWidth = 1280;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);

    /// <summary>Captures only <paramref name="window"/> (owned by this process) as PNG bytes, or null if unavailable.</summary>
    public static byte[]? CaptureOwnWindowPng(Window? window)
    {
        if (window is null) return null;
        var hwnd = new WindowInteropHelper(window).Handle;
        return CaptureOwnWindowPng(hwnd);
    }

    /// <summary>Captures only <paramref name="hwnd"/> when it belongs to the current process, using <c>PrintWindow</c>.</summary>
    internal static byte[]? CaptureOwnWindowPng(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid != (uint)Environment.ProcessId) return null;

        if (!Native.GetWindowRect(hwnd, out var rect)) return null;
        var width = rect.Width;
        var height = rect.Height;
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192) return null;

        IntPtr windowDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            windowDc = GetWindowDC(hwnd);
            if (windowDc == IntPtr.Zero) return null;

            memDc = CreateCompatibleDC(windowDc);
            if (memDc == IntPtr.Zero) return null;

            hBitmap = CreateCompatibleBitmap(windowDc, width, height);
            if (hBitmap == IntPtr.Zero) return null;

            oldObj = SelectObject(memDc, hBitmap);
            if (!PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT) && !PrintWindow(hwnd, memDc, 0))
                return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var lines = GetDIBits(memDc, hBitmap, 0, (uint)height, pixels, ref bmi, DIB_RGB_COLORS);
            if (lines == 0) return null;

            BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            if (width > MaxWidth)
            {
                var scale = (double)MaxWidth / width;
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }
            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (windowDc != IntPtr.Zero) ReleaseDC(hwnd, windowDc);
        }
    }
}
