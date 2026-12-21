using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Child-process tests for scripts\uia-helpers.ps1. They only load the script and call Click-El with a stub element
/// whose Invoke pattern is recorded; no mouse, keyboard or window function is ever called. PORTAL_ALLOW_REAL_INPUT is
/// only ever set in the child's environment, never in the test process. Temp files live in the test's own temp folder.
/// </summary>
public class UiaHelpersScriptTests : IDisposable
{
    private const string AllowVar = "PORTAL_ALLOW_REAL_INPUT";
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "uia-helpers-tests-" + Guid.NewGuid().ToString("N"));

    public UiaHelpersScriptTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private static string HelpersPath()
    {
        // Test-only override so the tests can be pointed at another copy of the script.
        var over = Environment.GetEnvironmentVariable("UIA_HELPERS_TEST_PATH");
        if (!string.IsNullOrEmpty(over)) return over;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "src", "AutomationPortal.App", "scripts", "uia-helpers.ps1");
            if (File.Exists(p)) return p;
        }
        throw new InvalidOperationException("uia-helpers.ps1 not found.");
    }

    private (int ExitCode, string Output) RunChild(string body, bool allowRealInput)
    {
        var script = Path.Combine(_tmp, Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(script, "$ErrorActionPreference = 'Stop'\n. '" + HelpersPath().Replace("'", "''") + "'\n" + body, new UTF8Encoding(true));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"",
            WorkingDirectory = _tmp,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment.Remove(AllowVar);
        if (allowRealInput) psi.Environment[AllowVar] = "1";
        using var proc = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        var sync = new object();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (sync) sb.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (sync) sb.AppendLine(e.Data); };
        Assert.True(proc.Start(), "Failed to start powershell.exe");
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        if (!proc.WaitForExit(120_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            Assert.Fail("child powershell timed out.");
        }
        proc.WaitForExit();
        lock (sync) return (proc.ExitCode, sb.ToString());
    }

    [Fact]
    public void Load_IsRefusedOnTheInteractiveDesktop_WithoutTheOverride()
    {
        // The test host runs on the default desktop; the guard must refuse to load there.
        var (code, output) = RunChild("Write-Output 'LOADED_MARKER'", allowRealInput: false);
        Assert.DoesNotContain("LOADED_MARKER", output);
        Assert.NotEqual(0, code);
        Assert.Contains("refused to load", output);
    }

    [Fact]
    public void Load_Succeeds_WhenTheOwnerOverrideIsSetInTheChildOnly()
    {
        var (code, output) = RunChild("Write-Output 'LOADED_MARKER'", allowRealInput: true);
        Assert.Equal(0, code);
        Assert.Contains("LOADED_MARKER", output);
        Assert.Null(Environment.GetEnvironmentVariable(AllowVar));
    }

    [Fact]
    public void ClickEl_UsesTheInvokePatternFirst_AndNeverReachesTheMouse()
    {
        // Safety: if Click-El has no pattern lookup (old version), bail out before calling it, because its fallback
        // would move the real mouse. The stub is a plain PowerShell object; no real element is involved.
        const string body = @"
$src = (Get-Command Click-El).Definition
if ($src -notmatch 'TryGetCurrentPattern') { Write-Output 'NO_INVOKE_FIRST'; exit 3 }
$script:calls = New-Object System.Collections.ArrayList
$script:stubPat = New-Object psobject
$script:stubPat | Add-Member -MemberType ScriptMethod -Name Invoke -Value { [void]$script:calls.Add('Invoke') }
$el = New-Object psobject
$el | Add-Member -MemberType ScriptMethod -Name TryGetCurrentPattern -Value {
    param($p, [ref]$out)
    [void]$script:calls.Add('TryGetCurrentPattern')
    $out.Value = $script:stubPat
    return $true
}
$el | Add-Member -MemberType ScriptProperty -Name Current -Value { [void]$script:calls.Add('Current'); throw 'real-mouse fallback reached' }
Click-El $el
Write-Output ('CALLS=' + ($script:calls -join ','))
";
        var (code, output) = RunChild(body, allowRealInput: true);
        Assert.DoesNotContain("NO_INVOKE_FIRST", output);
        Assert.Equal(0, code);
        Assert.Contains("CALLS=TryGetCurrentPattern,Invoke", output);
        Assert.DoesNotContain("real-mouse fallback reached", output);
    }
}
