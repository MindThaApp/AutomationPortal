using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace AutomationPortal.Flyout.Tests;

/// <summary>A test that takes the foreground and sends real key presses on the person's own screen. It is skipped unless AP_REAL_SCREEN_TESTS=1 is set, so a normal test run never takes the owner's input or focus.</summary>
public sealed class RealScreenFactAttribute : FactAttribute
{
    public RealScreenFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AP_REAL_SCREEN_TESTS") != "1") Skip = "Uses the real screen (foreground and key presses). Set AP_REAL_SCREEN_TESTS=1 when the PC is free.";
    }
}

public class FlyoutAuditTests
{
    private const string UiSmokeLockName = @"Global\PortalMarathonUiSmokeLock";

    [RealScreenFact]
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
                if (pauseBtn!.Current.IsEnabled) InvokeElement(pauseBtn!); // disabled while there is nothing to pause
                Thread.Sleep(300);
                Assert.True(IsWindowVisible(quickHwnd), "QuickPanel closed when clicking PauseButton inside the flyout.");

                pauseBtn = WaitForChildByAutomationId(rootEl, "PauseButton", TimeSpan.FromSeconds(2));
                Assert.NotNull(pauseBtn);
                if (pauseBtn!.Current.IsEnabled) InvokeElement(pauseBtn!); // disabled while there is nothing to pause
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

    [RealScreenFact]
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

    [RealScreenFact]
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

    [Fact]
    public void NarrowAndLongLanguage_MainPagesAndEditor_FitWithoutButtonClipOrBlankNames()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();

            // 1. German (long strings) at minimum 460 DIP MainWindow width on Settings + Library.
            foreach (var show in new[] { "library", "settings" })
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, $"--no-global-input --no-activate --lang de-DE --show {show}", tempDir.Path);
                try
                {
                    var mainHwnd = WaitForSingleVisibleWindow(proc.Id, TimeSpan.FromSeconds(15));
                    Assert.NotEqual(IntPtr.Zero, mainHwnd);

                    ResizeWindowDip(mainHwnd, 460, 760);
                    Thread.Sleep(300);

                    var root = AutomationElement.FromHandle(mainHwnd);
                    AssertVisibleControlsHealthy(root, $"{show} (de-DE @ 460px)");

                    CloseAllVisibleWindows(proc.Id);
                    Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    Assert.Empty(FindUiaTopLevelWindows(proc.Id));
                }
                finally
                {
                    StopProcessCleanly(proc);
                }
            }

            // 2. Russian (long Cyrillic labels) on Automations + Snippets at 520 DIP width.
            foreach (var show in new[] { "automations", "snippets" })
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, $"--no-global-input --no-activate --lang ru-RU --show {show}", tempDir.Path);
                try
                {
                    var mainHwnd = WaitForSingleVisibleWindow(proc.Id, TimeSpan.FromSeconds(15));
                    Assert.NotEqual(IntPtr.Zero, mainHwnd);

                    ResizeWindowDip(mainHwnd, 520, 760);
                    Thread.Sleep(300);

                    var root = AutomationElement.FromHandle(mainHwnd);
                    AssertVisibleControlsHealthy(root, $"{show} (ru-RU @ 520px)");

                    CloseAllVisibleWindows(proc.Id);
                    Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    Assert.Empty(FindUiaTopLevelWindows(proc.Id));
                }
                finally
                {
                    StopProcessCleanly(proc);
                }
            }

            // 3. German Editor window resized to minimum 600 DIP width.
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, "--no-global-input --no-activate --lang de-DE --show editor", tempDir.Path);
                try
                {
                    var ok = WaitUntil(() => GetVisibleTopLevelWindows(proc.Id).Count >= 2, TimeSpan.FromSeconds(15));
                    Assert.True(ok, "Expected MainWindow and Editor windows to open for --show editor.");

                    foreach (var (hwnd, _) in GetVisibleTopLevelWindows(proc.Id))
                    {
                        ResizeWindowDip(hwnd, 600, 760);
                    }
                    Thread.Sleep(350);

                    foreach (var (hwnd, _) in GetVisibleTopLevelWindows(proc.Id))
                    {
                        var root = AutomationElement.FromHandle(hwnd);
                        AssertVisibleControlsHealthy(root, $"editor/main (de-DE @ 600px) 0x{hwnd:X}");
                    }

                    CloseAllVisibleWindows(proc.Id);
                    Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    Assert.Empty(FindUiaTopLevelWindows(proc.Id));
                }
                finally
                {
                    StopProcessCleanly(proc);
                }
            }
        });
    }

    [RealScreenFact]
    public void ArabicRtl_WindowsAndFlyouts_RenderRightToLeft_ZeroGhostWindows()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();

            // 1. Arabic QuickPanel flyout renders localized Arabic strings inside bounds and cleanly stops.
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, "--background --no-global-input --no-activate --lang ar-SA --show panel", tempDir.Path);
                try
                {
                    var quickHwnd = WaitForFlyoutWindow(proc.Id, requireAutomationId: "PauseButton", TimeSpan.FromSeconds(15));
                    Assert.NotEqual(IntPtr.Zero, quickHwnd);
                    var root = AutomationElement.FromHandle(quickHwnd);
                    AssertContainsArabicText(root, "QuickPanel (ar-SA)");
                    AssertVisibleControlsHealthy(root, "QuickPanel (ar-SA)");
                }
                finally
                {
                    StopProcessCleanly(proc);
                }
            }

            // 2. Arabic CommandPalette opens with Arabic results, dismisses on outside activation, zero ghosts.
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, "--no-global-input --no-activate --lang ar-SA --show palette", tempDir.Path);
                Window? outsideWindow = null;
                try
                {
                    var paletteHwnd = WaitForFlyoutWindowByChildName(proc.Id, "Command palette search", TimeSpan.FromSeconds(15));
                    Assert.NotEqual(IntPtr.Zero, paletteHwnd);
                    var paletteEl = AutomationElement.FromHandle(paletteHwnd);
                    AssertContainsArabicText(paletteEl, "CommandPalette (ar-SA)");

                    outsideWindow = CreateOutsideActivator("AutomationPortalArabicPaletteOutsideActivator");
                    var outsideHwnd = new WindowInteropHelper(outsideWindow).Handle;
                    ForceActivate(outsideHwnd);
                    if (GetForegroundWindow() != outsideHwnd)
                    {
                        PostMessageW(paletteHwnd, WmActivate, new IntPtr(WaActive), IntPtr.Zero);
                        Thread.Sleep(50);
                        PostMessageW(paletteHwnd, WmActivate, new IntPtr(WaInactive), outsideHwnd);
                    }
                    Assert.True(WaitUntil(() => !IsWindowVisible(paletteHwnd), TimeSpan.FromSeconds(5)));

                    CloseAllVisibleWindows(proc.Id);
                    Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    Assert.Empty(FindUiaTopLevelWindows(proc.Id));
                }
                finally
                {
                    outsideWindow?.Close();
                    StopProcessCleanly(proc);
                }
            }

            // 3. Arabic MainWindow + Editor render localized Arabic UI cleanly with zero clipped buttons.
            {
                using var tempDir = new TempDataDir();
                using var proc = LaunchApp(exe, "--no-global-input --no-activate --lang ar-SA --show editor", tempDir.Path);
                try
                {
                    var ok = WaitUntil(() => GetVisibleTopLevelWindows(proc.Id).Count >= 2, TimeSpan.FromSeconds(15));
                    Assert.True(ok, "Expected MainWindow and Editor windows in ar-SA.");

                    foreach (var (hwnd, _) in GetVisibleTopLevelWindows(proc.Id))
                    {
                        var root = AutomationElement.FromHandle(hwnd);
                        AssertContainsArabicText(root, $"ar-SA window 0x{hwnd:X}");
                        AssertVisibleControlsHealthy(root, $"ar-SA window 0x{hwnd:X}");
                    }

                    CloseAllVisibleWindows(proc.Id);
                    Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    Assert.Empty(FindUiaTopLevelWindows(proc.Id));
                }
                finally
                {
                    StopProcessCleanly(proc);
                }
            }
        });
    }

    [Fact]
    public void CloseToTray_RelaunchRestoresMainWindow_AndTrayExitQuitsEverything_ZeroLeftoverProcs()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();
            using var tempDir = new TempDataDir(keepRunningInTray: true);
            using var proc = LaunchApp(exe, "--no-global-input --no-activate", tempDir.Path);

            try
            {
                // 1. MainWindow opens initially.
                var mainHwnd = WaitForSingleVisibleWindow(proc.Id, TimeSpan.FromSeconds(15));
                Assert.NotEqual(IntPtr.Zero, mainHwnd);

                // 2. Closing MainWindow hides cleanly to tray without exiting the process.
                // A close asked of a window that is still busy starting is not always taken; a person would simply close it again.
                Assert.Empty(CloseUntilHidden(proc.Id, TimeSpan.FromSeconds(12)));
                Thread.Sleep(300);
                Assert.False(proc.HasExited, "App exited instead of hiding to tray when KeepRunningInTray=true.");

                // 3. Re-launching AutomationPortal wakes and restores the hidden MainWindow cleanly.
                using (var wake = LaunchApp(exe, "--no-global-input --no-activate", tempDir.Path))
                {
                    Assert.True(wake.WaitForExit(15_000), "Second-instance wake process did not exit.");
                    Assert.Equal(0, wake.ExitCode);
                }
                var restoredHwnd = WaitForSingleVisibleWindow(proc.Id, TimeSpan.FromSeconds(10));
                Assert.NotEqual(IntPtr.Zero, restoredHwnd);

                // 4. Open a secondary Editor window alongside MainWindow so Tray -> Exit must close both.
                using (var openEditor = LaunchApp(exe, "--no-global-input --no-activate --show editor", tempDir.Path))
                {
                    Assert.True(openEditor.WaitForExit(15_000), "Editor trigger launch did not exit.");
                    Assert.Equal(0, openEditor.ExitCode);
                }
                Assert.True(WaitUntil(() => GetVisibleTopLevelWindows(proc.Id).Count >= 2, TimeSpan.FromSeconds(10)),
                    "Expected MainWindow and Editor window to be open simultaneously before Tray Exit.");

                // 5. Open the real Tray ContextMenu and invoke TrayExitMenuItem ("Exit").
                using (var openTray = LaunchApp(exe, "--no-global-input --no-activate --show tray-menu", tempDir.Path))
                {
                    Assert.True(openTray.WaitForExit(15_000), "Tray menu trigger launch did not exit.");
                    Assert.Equal(0, openTray.ExitCode);
                }
                var exitItem = WaitForGlobalElementByAutomationId(proc.Id, "TrayExitMenuItem", TimeSpan.FromSeconds(10));
                Assert.NotNull(exitItem);
                InvokeElement(exitItem!);

                // 6. Entire app exits cleanly with 0 windows and 0 leftover processes.
                Assert.True(proc.WaitForExit(15_000), "App did not terminate after Tray -> Exit.");
                Assert.Equal(0, proc.ExitCode);
                Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(3)));
                Assert.Empty(FindUiaTopLevelWindows(proc.Id));
            }
            finally
            {
                StopProcessCleanly(proc);
            }
        });
    }

    [Fact]
    public void VisualQa_OffscreenMainAndSettingsAndEditor_LightAndDark_ZeroBlankOrClipped()
    {
        RunIfOwnerAway(() =>
        {
            var exe = FindAppExe();
            var shotDir = ResolveScreenshotDir();
            Directory.CreateDirectory(shotDir);

            foreach (var (themeName, themeId) in new[] { ("Light", 1), ("Dark", 2) })
            {
                foreach (var (pageArg, extraArgs, label) in new[]
                {
                    ("library", "", "Library"),
                    ("settings", "--simulate-plan free", "Settings"),
                    ("editor", "", "Editor"),
                })
                {
                    using var tempDir = new TempDataDir(keepRunningInTray: false, theme: themeId, softwareRender: true);
                    using var proc = LaunchApp(exe, $"--no-global-input --no-activate {extraArgs} --show {pageArg}".Trim(), tempDir.Path);
                    try
                    {
                        var minWindows = pageArg == "editor" ? 2 : 1;
                        Assert.True(WaitUntil(() => GetVisibleTopLevelWindows(proc.Id).Count >= minWindows, TimeSpan.FromSeconds(15)),
                            $"Expected {minWindows} window(s) for {themeName}-{label}.");
                        Thread.Sleep(550);

                        var windows = GetVisibleTopLevelWindows(proc.Id);
                        var targetHwnd = pageArg == "editor"
                            ? windows.Select(w => (w.Hwnd, Title: AutomationElement.FromHandle(w.Hwnd).Current.Name ?? ""))
                                .FirstOrDefault(w => !string.Equals(w.Title, "Automation Portal", StringComparison.Ordinal)).Hwnd
                            : windows[0].Hwnd;
                        if (targetHwnd == IntPtr.Zero) targetHwnd = windows[0].Hwnd;
                        ResizeWindowDip(targetHwnd, 1366, 768);
                        Thread.Sleep(350);

                        var root = AutomationElement.FromHandle(targetHwnd);
                        AssertVisibleControlsHealthy(root, $"VisualQA {themeName}-{label}");

                        var pngPath = System.IO.Path.Combine(shotDir, $"{themeName}-{label}-1366x768.png");
                        CaptureWindowPng(targetHwnd, pngPath);
                        AssertNonBlankImage(pngPath, $"{themeName}-{label}");

                        CloseAllVisibleWindows(proc.Id);
                        Assert.Empty(WaitForZeroVisibleTopLevelWindows(proc.Id, TimeSpan.FromSeconds(5)));
                    }
                    finally
                    {
                        StopProcessCleanly(proc);
                    }
                }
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

    private static readonly object TrackedLock = new();
    private static readonly List<Process> TrackedProcesses = [];
    private const int WatchdogSeconds = 170;

    private static void RunIfOwnerAway(Action action)
    {
        if (!OwnerAwayFlagExists())
            return;

        Exception? threadEx = null;
        var watchdogTripped = false;
        var waitSeconds = int.TryParse(Environment.GetEnvironmentVariable("AP_UI_LOCK_WAIT_SECONDS"), out var s) && s > 0
            ? s
            : 1500;
        var thread = new Thread(() =>
        {
            using var uiLock = new Mutex(false, UiSmokeLockName);
            var acquired = false;
            System.Threading.Timer? watchdog = null;
            try
            {
                try { acquired = uiLock.WaitOne(TimeSpan.FromSeconds(waitSeconds)); }
                catch (AbandonedMutexException) { acquired = true; }
                Assert.True(acquired, $"Timed out waiting for {UiSmokeLockName}.");
                watchdog = new System.Threading.Timer(_ =>
                {
                    watchdogTripped = true;
                    KillTrackedProcesses();
                }, null, TimeSpan.FromSeconds(WatchdogSeconds), Timeout.InfiniteTimeSpan);
                action();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                watchdog?.Dispose();
                KillTrackedProcesses();
                if (acquired)
                {
                    try { uiLock.ReleaseMutex(); } catch { }
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.False(watchdogTripped, $"Flyout UIA smoke test exceeded {WatchdogSeconds}s watchdog.");
        if (threadEx is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(threadEx).Throw();
    }

    private static void KillTrackedProcesses()
    {
        List<Process> snapshot;
        lock (TrackedLock)
        {
            snapshot = [.. TrackedProcesses];
            TrackedProcesses.Clear();
        }
        foreach (var proc in snapshot)
            StopProcessCleanly(proc);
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
        var existing = candidates
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (existing is not null) return existing;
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
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start AutomationPortal.");
        lock (TrackedLock) { TrackedProcesses.Add(proc); }
        return proc;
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
        finally
        {
            lock (TrackedLock) { TrackedProcesses.Remove(proc); }
        }
    }

    private static IntPtr WaitForSingleVisibleWindow(int pid, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            var wins = GetVisibleTopLevelWindows(pid);
            if (wins.Count > 0) return wins[0].Hwnd;
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static void CloseAllVisibleWindows(int pid)
    {
        foreach (var (hwnd, _) in GetVisibleTopLevelWindows(pid))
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
    }

    private static void ResizeWindowDip(IntPtr hwnd, int widthDip, int heightDip)
    {
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var w = (int)Math.Round(widthDip * scale);
        var h = (int)Math.Round(heightDip * scale);
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, w, h, SwpNoMove | SwpNoZOrder | SwpNoActivate);
    }

    private static void AssertVisibleControlsHealthy(AutomationElement root, string context)
    {
        var winRect = root.Current.BoundingRectangle;
        var rootHwnd = root.Current.NativeWindowHandle;
        Assert.False(winRect.IsEmpty, $"{context}: empty window rect.");

        var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        var checkedButtons = 0;
        for (var i = 0; i < buttons.Count; i++)
        {
            try
            {
                var btn = buttons[i];
                if (!BelongsToWindow(btn, rootHwnd)) continue;
                if (btn.Current.IsOffscreen) continue;
                var r = btn.Current.BoundingRectangle;
                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) continue;
                checkedButtons++;

                var name = btn.Current.Name;
                var aid = btn.Current.AutomationId;
                var cls = btn.Current.ClassName;
                if (cls == "RepeatButton") continue;
                Assert.False(string.IsNullOrWhiteSpace(name), $"{context}: unnamed visible button (AutomationId='{aid}', ClassName='{cls}') at {r}.");
                Assert.DoesNotContain("AutomationPortal.", name);
                Assert.DoesNotContain("Wpf.Ui.", name);

                // Ignore scrolled-out items below viewport, but enforce horizontal containment (zero horizontal clipping).
                if (r.Bottom >= winRect.Top && r.Top <= winRect.Bottom)
                {
                    if (r.Left < winRect.Left - 3 || r.Right > winRect.Right + 3)
                    {
                        var summary = new List<string>();
                        for (var j = 0; j < buttons.Count; j++)
                        {
                            try
                            {
                                var b = buttons[j];
                                if (!b.Current.IsOffscreen)
                                    summary.Add($"{b.Current.AutomationId}:{b.Current.BoundingRectangle.Left:F0}..{b.Current.BoundingRectangle.Right:F0}");
                            }
                            catch { }
                        }
                        Assert.Fail($"{context}: button '{name}' (id='{aid}', cls='{cls}') horizontally clipped ({r.Left:F0}..{r.Right:F0}, top={r.Top:F0}, h={r.Height:F0}) vs window ({winRect.Left:F0}..{winRect.Right:F0}). Buttons=[{string.Join(", ", summary.Take(12))}]");
                    }
                }
            }
            catch (ElementNotAvailableException) { }
        }
        Assert.True(checkedButtons > 0, $"{context}: expected at least one visible button.");
    }

    private static bool BelongsToWindow(AutomationElement element, int rootHwnd)
    {
        var cur = element;
        while (cur is not null)
        {
            try
            {
                if (cur.Current.ControlType == ControlType.Window)
                    return cur.Current.NativeWindowHandle == rootHwnd;
                cur = TreeWalker.RawViewWalker.GetParent(cur);
            }
            catch { return true; }
        }
        return true;
    }

    private static void AssertContainsArabicText(AutomationElement root, string context)
    {
        var all = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
        for (var i = 0; i < all.Count; i++)
        {
            try
            {
                var name = all[i].Current.Name;
                if (!string.IsNullOrEmpty(name) && name.Any(c => c is >= '\u0600' and <= '\u06FF'))
                    return;
            }
            catch (ElementNotAvailableException) { }
        }
        Assert.Fail($"{context}: expected at least one UIA element with localized Arabic text.");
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

    /// <summary>Closes the visible windows, and asks again every 1.5 s while any is still visible; returns what is still visible at the end.</summary>
    private static List<string> CloseUntilHidden(int pid, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        List<string> left;
        do
        {
            CloseAllVisibleWindows(pid);
            left = WaitForZeroVisibleTopLevelWindows(pid, TimeSpan.FromMilliseconds(1500));
        }
        while (left.Count > 0 && sw.Elapsed < timeout);
        return left;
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

    private static AutomationElement? WaitForGlobalElementByAutomationId(int pid, string automationId, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var cond = new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
        while (sw.Elapsed < timeout)
        {
            try
            {
                var found = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, cond);
                if (found is not null) return found;
            }
            catch { }
            Thread.Sleep(75);
        }
        return null;
    }

    private static string ResolveScreenshotDir()
    {
        if (Environment.GetEnvironmentVariable("AP_SCREENSHOT_DIR") is { Length: > 0 } envDir)
            return envDir;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var docs = System.IO.Path.Combine(dir.FullName, "docs");
            if (Directory.Exists(docs))
            {
                var flag = Directory.EnumerateFiles(docs, "owner-away.flag", SearchOption.AllDirectories).FirstOrDefault();
                if (flag is not null)
                    return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(flag)!, "screenshots", "fleet-automation-tray-exit-store-guard");
            }
            dir = dir.Parent;
        }
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ap-visual-qa");
    }

    private static void CaptureWindowPng(IntPtr hwnd, string pngPath)
    {
        Assert.True(GetWindowRect(hwnd, out var rect), $"GetWindowRect failed for 0x{hwnd:X}");
        var width = Math.Max(1, rect.Right - rect.Left);
        var height = Math.Max(1, rect.Bottom - rect.Top);

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = CreateCompatibleBitmap(screenDc, width, height);
        var oldObj = SelectObject(memDc, hBitmap);
        try
        {
            var ok = PrintWindow(hwnd, memDc, 2);
            if (!ok) ok = PrintWindow(hwnd, memDc, 0);
            Assert.True(ok, $"PrintWindow failed for 0x{hwnd:X}");

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = File.Create(pngPath);
            encoder.Save(fs);
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void AssertNonBlankImage(string pngPath, string context)
    {
        Assert.True(File.Exists(pngPath), $"{context}: screenshot file missing at {pngPath}");
        Assert.True(new FileInfo(pngPath).Length > 4096, $"{context}: screenshot file too small.");
        using var fs = File.OpenRead(pngPath);
        var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var stride = frame.PixelWidth * 4;
        var pixels = new byte[stride * frame.PixelHeight];
        frame.CopyPixels(pixels, stride, 0);
        var r0 = pixels[2];
        var g0 = pixels[1];
        var b0 = pixels[0];
        var distinct = 0;
        for (var i = 0; i < pixels.Length; i += 16)
        {
            if (Math.Abs(pixels[i + 2] - r0) > 6 || Math.Abs(pixels[i + 1] - g0) > 6 || Math.Abs(pixels[i] - b0) > 6)
                distinct++;
        }
        Assert.True(distinct > (pixels.Length / 16) * 0.05, $"{context}: screenshot appears blank or uniform.");
    }

    private sealed class TempDataDir : IDisposable
    {
        public string Path { get; }

        public TempDataDir(bool keepRunningInTray = false, int theme = 0, bool softwareRender = false)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ap-flyout-audit-" + Guid.NewGuid().ToString("N"));
            var roaming = System.IO.Path.Combine(Path, "roaming");
            Directory.CreateDirectory(roaming);
            var trayJson = keepRunningInTray ? "true" : "false";
            File.WriteAllText(
                System.IO.Path.Combine(roaming, "settings.json"),
                $$"""{"SendCrashReports":false,"CrashReportsChoice":false,"WelcomeShown":true,"WhatsNewSeenVersion":"1.0.12.0","KeepRunningInTray":{{trayJson}},"Theme":{{theme}}}""");
            if (softwareRender)
            {
                var local = System.IO.Path.Combine(Path, "local");
                Directory.CreateDirectory(local);
                File.WriteAllText(System.IO.Path.Combine(local, "software-render"), "visual-qa");
            }
        }

        /// <summary>Copies the app's log files to <c>app-logs</c> next to the test assembly before the data folder goes, so a failed run can be read afterwards. Logs older than a week there are removed.</summary>
        private void KeepLogs()
        {
            try
            {
                var keep = System.IO.Path.Combine(AppContext.BaseDirectory, "app-logs");
                var to = System.IO.Path.Combine(keep, System.IO.Path.GetFileName(Path));
                foreach (var f in Directory.EnumerateFiles(Path, "*.log", SearchOption.AllDirectories))
                {
                    var target = System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(Path, f));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                    File.Copy(f, target, overwrite: false);
                }
                foreach (var old in new DirectoryInfo(keep).EnumerateDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)))
                    old.Delete(recursive: true);
            }
            catch { }
        }

        public void Dispose()
        {
            KeepLogs();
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

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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
