using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;

namespace AutomationPortal.Flyout.Tests;

public class FlyoutAuditTests
{
    private const string UiSmokeLockName = @"Global\PortalMarathonUiSmokeLock";

    [Fact]
    public void QuickPanel_InsideClickPreserved_OutsideActivationDismisses_ZeroGhostWindows()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();
            using var tempDir = new TempDataDir();
            using var proc = LaunchApp(exe, "--background --no-global-input --show panel", tempDir.Path);
            Window? outsideWindow = null;

            try
            {
                var quickHwnd = WaitForFlyoutWindow(proc.Id, requireAutomationId: "PauseButton", TimeSpan.FromSeconds(15));
                Assert.NotEqual(IntPtr.Zero, quickHwnd);

                // Clicking inside interactive PauseButton toggles pause state and must keep QuickPanel open.
                var rootEl = AutomationElement.FromHandle(quickHwnd);
                var pauseBtn = WaitForChildByAutomationId(rootEl, "PauseButton", TimeSpan.FromSeconds(3));
                Assert.NotNull(pauseBtn);
                InvokeElement(pauseBtn!);
                Thread.Sleep(300);
                Assert.True(IsWindowVisible(quickHwnd), "QuickPanel closed when clicking PauseButton inside the flyout.");

                pauseBtn = WaitForChildByAutomationId(rootEl, "PauseButton", TimeSpan.FromSeconds(2));
                Assert.NotNull(pauseBtn);
                InvokeElement(pauseBtn!);
                Thread.Sleep(250);
                Assert.True(IsWindowVisible(quickHwnd), "QuickPanel closed on second inside click on PauseButton.");

                // Activate another window -> QuickPanel must light-dismiss and leave zero visible top-level HWNDs.
                outsideWindow = CreateOutsideActivator("AutomationPortalFlyoutOutsideActivator");
                var outsideHwnd = new WindowInteropHelper(outsideWindow).Handle;
                Assert.NotEqual(IntPtr.Zero, outsideHwnd);
                ForceActivate(outsideHwnd);
                if (GetForegroundWindow() != outsideHwnd)
                {
                    PostMessageW(quickHwnd, WmActivate, new IntPtr(WaActive), IntPtr.Zero);
                    Thread.Sleep(50);
                    PostMessageW(quickHwnd, WmActivate, new IntPtr(WaInactive), outsideHwnd);
                }

                var remaining = WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5));
                Assert.Empty(remaining);
                Assert.Empty(FindUiaTopLevelWindows(proc.Id));
            }
            finally
            {
                outsideWindow?.Close();
                StopProcessCleanly(proc);
            }
        });
    }

    [Fact]
    public void QuickRun_InsideInputPreserved_EscapeDismisses_ZeroGhostWindows()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();
            using var tempDir = new TempDataDir();
            using var proc = LaunchApp(exe, "--background --no-global-input --show quickrun", tempDir.Path);

            try
            {
                var quickRunHwnd = WaitForFlyoutWindow(proc.Id, requireAutomationId: "Box", TimeSpan.FromSeconds(15));
                Assert.NotEqual(IntPtr.Zero, quickRunHwnd);

                // Typing into the search Box inside QuickRun must keep it open.
                var rootEl = AutomationElement.FromHandle(quickRunHwnd);
                var box = WaitForChildByAutomationId(rootEl, "Box", TimeSpan.FromSeconds(3));
                Assert.NotNull(box);
                SetValue(box!, "1+1");
                Thread.Sleep(300);
                Assert.True(IsWindowVisible(quickRunHwnd), "QuickRun closed while typing into its search box.");

                // Esc must light-dismiss QuickRun and leave zero visible top-level HWNDs.
                ForceActivate(quickRunHwnd);
                Thread.Sleep(100);
                if (GetForegroundWindow() == quickRunHwnd)
                    SendEscapeKey();
                else
                    PostMessageW(quickRunHwnd, WmKeyDown, new IntPtr(VkEscape), IntPtr.Zero);

                var remaining = WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5));
                Assert.Empty(remaining);
                Assert.Empty(FindUiaTopLevelWindows(proc.Id));
            }
            finally
            {
                StopProcessCleanly(proc);
            }
        });
    }

    [Fact]
    public void CommandPalette_InsideInputPreserved_OutsideActivationDismisses_ZeroGhostWindows()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();
            using var tempDir = new TempDataDir();
            using var proc = LaunchApp(exe, "--no-global-input --show palette", tempDir.Path);
            Window? outsideWindow = null;

            try
            {
                var paletteHwnd = WaitForFlyoutWindowByChildName(proc.Id, "Command palette search", TimeSpan.FromSeconds(15));
                Assert.NotEqual(IntPtr.Zero, paletteHwnd);

                var paletteEl = AutomationElement.FromHandle(paletteHwnd);
                var searchBox = WaitForChildByName(paletteEl, "Command palette search", TimeSpan.FromSeconds(3));
                Assert.NotNull(searchBox);
                SetValue(searchBox!, "settings");
                Thread.Sleep(250);
                Assert.True(IsWindowVisible(paletteHwnd), "CommandPalette closed while typing into search box.");

                // Activate another window -> CommandPalette must light-dismiss.
                outsideWindow = CreateOutsideActivator("AutomationPortalPaletteOutsideActivator");
                var outsideHwnd = new WindowInteropHelper(outsideWindow).Handle;
                Assert.NotEqual(IntPtr.Zero, outsideHwnd);
                ForceActivate(outsideHwnd);
                if (GetForegroundWindow() != outsideHwnd)
                {
                    PostMessageW(paletteHwnd, WmActivate, new IntPtr(WaActive), IntPtr.Zero);
                    Thread.Sleep(50);
                    PostMessageW(paletteHwnd, WmActivate, new IntPtr(WaInactive), outsideHwnd);
                }

                var paletteClosed = WaitUntil(() => !IsWindowVisible(paletteHwnd), TimeSpan.FromSeconds(5));
                Assert.True(paletteClosed, "CommandPalette remained visible after outside activation.");

                // Close MainWindow cleanly and verify zero visible top-level HWNDs remain for the process.
                foreach (var (hwnd, _) in GetVisibleTopLevelWindows(proc.Id))
                {
                    try
                    {
                        var win = AutomationElement.FromHandle(hwnd);
                        if (win.TryGetCurrentPattern(WindowPattern.Pattern, out var wp) && wp is WindowPattern pattern)
                            pattern.Close();
                        else
                            PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                    }
                    catch
                    {
                        PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                    }
                }

                var remaining = WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5));
                Assert.Empty(remaining);
                Assert.Empty(FindUiaTopLevelWindows(proc.Id));
            }
            finally
            {
                outsideWindow?.Close();
                StopProcessCleanly(proc);
            }
        });
    }

    private static Window CreateOutsideActivator(string title)
    {
        var w = new Window
        {
            Title = title,
            Width = 200,
            Height = 120,
            Left = -3200,
            Top = 100,
            ShowActivated = true,
        };
        w.Show();
        return w;
    }

    private static void RunIfOwnerAway(Action action)
    {
        if (!OwnerAwayFlagExists())
            return;

        Exception? threadEx = null;
        var waitSeconds = int.TryParse(Environment.GetEnvironmentVariable("AP_UI_LOCK_WAIT_SECONDS"), out var s) && s > 0
            ? s
            : 1500;
        var thread = new Thread(() =>
        {
            using var uiLock = new Mutex(false, UiSmokeLockName);
            var acquired = false;
            try
            {
                try { acquired = uiLock.WaitOne(TimeSpan.FromSeconds(waitSeconds)); }
                catch (AbandonedMutexException) { acquired = true; }
                Assert.True(acquired, $"Timed out waiting for {UiSmokeLockName}.");
                action();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                if (acquired)
                {
                    try { uiLock.ReleaseMutex(); } catch { }
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (threadEx is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(threadEx).Throw();
    }

    private static bool OwnerAwayFlagExists()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var docs = Path.Combine(dir.FullName, "docs");
            if (Directory.Exists(docs) && Directory.EnumerateFiles(docs, "owner-away.flag", SearchOption.AllDirectories).Any())
                return true;
            dir = dir.Parent;
        }
        return false;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AutomationPortal.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("AutomationPortal.sln not found.");
    }

    private static string FindAppExe()
    {
        var root = RepoRoot();
        var candidates = new[]
        {
            Path.Combine(root, "src", "AutomationPortal.App", "bin", "x64", "Release", "net10.0-windows10.0.22621.0", "AutomationPortal.exe"),
            Path.Combine(root, "src", "AutomationPortal.App", "bin", "x64", "Debug", "net10.0-windows10.0.22621.0", "AutomationPortal.exe"),
            Path.Combine(root, "src", "AutomationPortal.App", "bin", "Release", "net10.0-windows10.0.22621.0", "AutomationPortal.exe"),
            Path.Combine(root, "src", "AutomationPortal.App", "bin", "Debug", "net10.0-windows10.0.22621.0", "AutomationPortal.exe"),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Built AutomationPortal.exe not found in Release or Debug output.", candidates[0]);
    }

    private static Process LaunchApp(string exe, string args, string dataDir)
    {
        var psi = new ProcessStartInfo(exe, $"--data-root \"{dataDir}\" {args}")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.Environment["AUTOMATIONPORTAL_DATA_ROOT"] = dataDir;
        psi.Environment["AUTOMATIONPORTAL_NO_CRASH_REPORTS"] = "1";
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start AutomationPortal.");
    }

    private static void StopProcessCleanly(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch { }
    }

    private static IntPtr WaitForFlyoutWindow(int pid, string requireAutomationId, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            foreach (var (hwnd, _) in GetVisibleTopLevelWindows(pid))
            {
                try
                {
                    var el = AutomationElement.FromHandle(hwnd);
                    var found = el.FindFirst(
                        TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, requireAutomationId));
                    if (found is not null) return hwnd;
                }
                catch { }
            }
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static IntPtr WaitForFlyoutWindowByChildName(int pid, string childName, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            foreach (var (hwnd, _) in GetVisibleTopLevelWindows(pid))
            {
                try
                {
                    var el = AutomationElement.FromHandle(hwnd);
                    var found = el.FindFirst(
                        TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.NameProperty, childName));
                    if (found is not null) return hwnd;
                }
                catch { }
            }
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static AutomationElement? WaitForChildByAutomationId(AutomationElement root, string automationId, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                var found = root.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
                if (found is not null) return found;
            }
            catch { }
            Thread.Sleep(75);
        }
        return null;
    }

    private static AutomationElement? WaitForChildByName(AutomationElement root, string name, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                var found = root.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, name));
                if (found is not null) return found;
            }
            catch { }
            Thread.Sleep(75);
        }
        return null;
    }

    private static void InvokeElement(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) && pattern is InvokePattern invoke)
        {
            invoke.Invoke();
            return;
        }
        throw new InvalidOperationException($"Element '{element.Current.AutomationId}' does not support InvokePattern.");
    }

    private static void SetValue(AutomationElement element, string value)
    {
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern vp)
        {
            vp.SetValue(value);
            return;
        }
        throw new InvalidOperationException($"Element '{element.Current.AutomationId}' does not support ValuePattern.");
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition()) return true;
            Thread.Sleep(75);
        }
        return condition();
    }

    private static List<string> WaitForZeroVisibleTopLevelWindows(int pid, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        List<string> last = [];
        while (sw.Elapsed < timeout)
        {
            last = GetVisibleTopLevelWindows(pid).Select(w => $"0x{w.Hwnd:X} ({w.Class})").ToList();
            if (last.Count == 0) return last;
            Thread.Sleep(100);
        }
        return last;
    }

    private static bool IsOsInputHelperClass(string className) =>
        className is "IME" or "MSCTFIME UI" or "UAC_InputIndicatorOverlayWnd" or "UAC Input Indicator" or "TaskbarIcon";

    private static List<(IntPtr Hwnd, string Class)> GetVisibleTopLevelWindows(int pid)
    {
        var list = new List<(IntPtr, string)>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var ownerPid);
            if (ownerPid == pid && IsWindowVisible(hwnd))
            {
                var sb = new StringBuilder(128);
                _ = GetClassNameW(hwnd, sb, sb.Capacity);
                var cls = sb.ToString();
                if (!IsOsInputHelperClass(cls))
                    list.Add((hwnd, cls));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static List<string> FindUiaTopLevelWindows(int pid)
    {
        var found = AutomationElement.RootElement.FindAll(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        var list = new List<string>();
        for (var i = 0; i < found.Count; i++)
        {
            try
            {
                var el = found[i];
                var cls = el.Current.ClassName;
                if (IsOsInputHelperClass(cls)) continue;
                var hwnd = new IntPtr(el.Current.NativeWindowHandle);
                if (hwnd == IntPtr.Zero || IsWindowVisible(hwnd))
                    list.Add($"{cls} (0x{hwnd:X})");
            }
            catch { }
        }
        return list;
    }

    private static void ForceActivate(IntPtr hwnd)
    {
        _ = AllowSetForegroundWindow(unchecked((uint)-1));
        _ = BringWindowToTop(hwnd);
        _ = SetForegroundWindow(hwnd);
    }

    private static void SendEscapeKey()
    {
        var inputs = new INPUT[2];
        inputs[0] = new INPUT
        {
            type = 1,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = 0x1B, dwFlags = 0 } },
        };
        inputs[1] = new INPUT
        {
            type = 1,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = 0x1B, dwFlags = 2 } },
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private sealed class TempDataDir : IDisposable
    {
        public string Path { get; }

        public TempDataDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ap-flyout-audit-" + Guid.NewGuid().ToString("N"));
            var roaming = System.IO.Path.Combine(Path, "roaming");
            Directory.CreateDirectory(roaming);
            File.WriteAllText(
                System.IO.Path.Combine(roaming, "settings.json"),
                """{"SendCrashReports":false,"WelcomeShown":true,"KeepRunningInTray":false}""");
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    private const uint WmActivate = 0x0006;
    private const uint WmClose = 0x0010;
    private const uint WmKeyDown = 0x0100;
    private const int WaInactive = 0;
    private const int WaActive = 1;
    private const int VkEscape = 0x1B;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
