using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// The test tools never take the person's input or focus: the screenshot harness runs the app on a private desktop with UI Automation
/// patterns and PrintWindow only, and a throwaway data root never activates a window (decision in <c>WindowActivation.Decide</c>).
/// </summary>
public class HarnessNeverTakesInputTests
{
    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static readonly Regex Forbidden = new(@"\b(SendInput|SetCursorPos|mouse_event|keybd_event|SetForegroundWindow|AllowSetForegroundWindow|SwitchToThisWindow|BringWindowToTop|SendKeys)\b|\.Activate\(\)|Topmost\s*=\s*true|IsAlwaysOnTop|HWND_TOPMOST", RegexOptions.Compiled);

    [Fact]
    public void The_screenshot_harness_uses_no_input_focus_or_always_on_top_calls()
    {
        var folder = Path.Combine(RepoRoot(), "tools", "AutomationPortal.ShotHarness");
        var files = Directory.GetFiles(folder, "*.cs", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(files);
        foreach (var f in files)
            foreach (var (line, i) in File.ReadAllLines(f).Select((l, i) => (l, i + 1)))
            {
                var code = line.Split("//")[0];
                Assert.False(Forbidden.IsMatch(code), $"{Path.GetFileName(f)}:{i} takes input or focus: {line.Trim()}");
            }
    }

    [Fact]
    public void The_harness_starts_the_app_on_its_own_desktop_with_the_no_activate_and_no_global_input_switches()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "AutomationPortal.ShotHarness", "Program.cs"));
        Assert.Contains("--no-global-input --no-activate", program);
        Assert.Contains("--data-root", program);
        Assert.Contains("PrivateDesktop", program);
        var native = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "AutomationPortal.ShotHarness", "Native.cs"));
        Assert.Contains("CreateDesktopW", native);
        Assert.Contains("lpDesktop", native);
        // Windows are placed without activation.
        Assert.Contains("NOACTIVATE", native);
    }

    [Fact]
    public void Tests_that_use_the_real_screen_are_skipped_unless_asked_for()
    {
        // Any test file that sends key presses or takes the foreground must gate its tests behind WindowTestSessionGuard.
        var offenders = new List<string>();
        foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "tests"), "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.EndsWith("HarnessNeverTakesInputTests.cs", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!Regex.IsMatch(text, @"\b(SendInput|SetCursorPos|SetForegroundWindow|AllowSetForegroundWindow|SwitchToThisWindow|BringWindowToTop|keybd_event|mouse_event)\(")) continue;
            if (!text.Contains("WindowTestSessionGuard", StringComparison.Ordinal)) offenders.Add(Path.GetFileName(f));
        }
        Assert.True(offenders.Count == 0, "Not gated: " + string.Join(", ", offenders));
    }

    [Fact]
    public void Every_flyout_audit_test_that_launches_the_real_app_is_real_screen_gated_and_no_file_on_disk_turns_them_on()
    {
        var path = Path.Combine(RepoRoot(), "tests", "AutomationPortal.Flyout.Tests", "FlyoutAuditTests.cs");
        var text = File.ReadAllText(path);
        // No plain [Fact] (it would run on every test run and open windows on the owner's screen): every test carries [RealScreenFact].
        Assert.DoesNotContain("[Fact]", text);
        Assert.DoesNotContain("[Theory]", text);
        Assert.Equal(7, Regex.Matches(text, @"\[RealScreenFact\]").Count);
        // Gated by fail-closed WindowTestSessionGuard: no marker file read from disk or env var bypass.
        Assert.Contains("WindowTestSessionGuard.EvaluateCurrentProcess(", text);
        Assert.DoesNotContain(".flag", text);
        Assert.DoesNotContain("OwnerAway", text);
        // The helpers that take the foreground or send keys refuse to run unless WindowTestSessionGuard allows it, whatever calls them.
        foreach (var helper in new[] { "ForceActivate", "SendEscapeKey" })
        {
            var at = text.IndexOf($"private static void {helper}(", StringComparison.Ordinal);
            Assert.True(at > 0, helper);
            Assert.Contains("RequireRealScreen();", text.Substring(at, 120));
        }
        Assert.Contains("WindowTestSessionGuard.ThrowIfBlocked()", text.Substring(text.IndexOf("private static void RequireRealScreen()", StringComparison.Ordinal), 120));
        var retired = string.Concat("owner", "-away", ".", "flag");
        foreach (var f in Directory.GetFiles(RepoRoot(), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(RepoRoot(), f);
            if (rel.StartsWith(".") || rel.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) || rel.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            Assert.False(Path.GetFileName(f).Equals(retired, StringComparison.OrdinalIgnoreCase), rel);
        }
    }

    [Fact]
    public void Main_window_activation_goes_through_the_suppressible_helper()
    {
        var host = File.ReadAllText(Path.Combine(RepoRoot(), "src", "AutomationPortal.App", "AppHost.cs"));
        // The start-up decision includes the throwaway data root.
        Assert.Contains("WindowActivation.Decide(args, Environment.GetEnvironmentVariable(WindowActivation.EnvVar), _customDataRoot)", host);
        // MainWindow.Activate() / Topmost sit inside WindowActivation.Run(...).
        var at = host.IndexOf("MainWindow.Activate();", StringComparison.Ordinal);
        Assert.True(at > 0);
        var before = host.Substring(Math.Max(0, at - 120), 120);
        Assert.Contains("WindowActivation.Run(", before);
    }
}
