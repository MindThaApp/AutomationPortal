<#
Contrast check: starts the app off-screen on a hidden desktop and reads the real pixels of every visible text and icon on every page, menu and dialog.
Matrix: app Dark and app Light, each under an imitated Light Windows and Dark Windows, with live theme switches in every run.
Text needs 4.5:1, icons and large text 3:1; a grey surface of the other theme fails too. Disabled, clipped and gradient items are excluded.

Use:  powershell -NoProfile -File run-contrast-check.ps1 -Exe <own copy>\AutomationPortal.exe [-Out <folder for the full reports and pictures>] [-Only <part of a case name>]
Run it on a hidden desktop nobody is using. It stops only the processes it started and removes only the data folders it made.
#>
param(
  [Parameter(Mandatory = $true)][string]$Exe,
  [string]$Out = "",
  [string]$Only = "",
  [int]$TimeoutSeconds = 600,
  [int]$ShowFailures = 12
)
$ErrorActionPreference = "Stop"

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ContrastHiddenDesktop {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct SI {
    public int cb;
    public string r, d, t;
    public int x, y, xs, ys, xc, yc, fa, fl;
    public short sw, rs;
    public IntPtr rr, i, o, e;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct PI {
    public IntPtr hP, hT;
    public int pid, tid;
  }

  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern IntPtr CreateDesktop(string n, IntPtr d, IntPtr dm, int f, uint a, IntPtr sa);

  [DllImport("user32.dll")]
  static extern bool CloseDesktop(IntPtr h);

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
  static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inh, uint fl, IntPtr env, string cwd, ref SI si, out PI pi);

  [DllImport("kernel32.dll")]
  static extern uint WaitForSingleObject(IntPtr h, uint ms);

  [DllImport("kernel32.dll")]
  static extern bool GetExitCodeProcess(IntPtr h, out uint c);

  [DllImport("kernel32.dll")]
  static extern bool TerminateProcess(IntPtr h, uint c);

  [DllImport("kernel32.dll")]
  static extern bool CloseHandle(IntPtr h);

  public static int Run(string desk, string exe, string args, string cwd, uint timeoutMs) {
    IntPtr d = CreateDesktop(desk, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
    if (d == IntPtr.Zero) throw new Exception("CreateDesktop failed " + Marshal.GetLastWin32Error());
    try {
      var si = new SI();
      si.cb = Marshal.SizeOf(typeof(SI));
      si.d = "winsta0\\" + desk;
      PI pi;
      var cmd = "\"" + exe + "\" " + args;
      if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, cwd, ref si, out pi))
        throw new Exception("CreateProcess failed " + Marshal.GetLastWin32Error());
      try {
        if (WaitForSingleObject(pi.hP, timeoutMs) == 0x102) {
          TerminateProcess(pi.hP, 99);
          return -3;
        }
        uint c;
        GetExitCodeProcess(pi.hP, out c);
        return (int)c;
      } finally {
        CloseHandle(pi.hT);
        CloseHandle(pi.hP);
      }
    } finally {
      CloseDesktop(d);
    }
  }
}
'@

$exePath = (Resolve-Path $Exe).Path
$exeDir = Split-Path -Parent $exePath
$bad = $false
$prevCrashEnv = $env:AUTOMATIONPORTAL_NO_CRASH_REPORTS
$env:AUTOMATIONPORTAL_NO_CRASH_REPORTS = "1"
try {
  foreach ($case in @(
      @{ Theme = "Dark"; ThemeNum = 2; Windows = "light" },
      @{ Theme = "Dark"; ThemeNum = 2; Windows = "dark" },
      @{ Theme = "Light"; ThemeNum = 1; Windows = "light" },
      @{ Theme = "Light"; ThemeNum = 1; Windows = "dark" })) {
    $name = "app-$($case.Theme)-windows-$($case.Windows)".ToLowerInvariant()
    if ($Only -and $name -notlike "*$Only*") { continue }
    $id = [guid]::NewGuid().ToString("N").Substring(0, 8)
    $root = Join-Path $env:TEMP ("contrast-check-" + $id)
    $roaming = Join-Path $root "roaming"
    $local = Join-Path $root "local"
    New-Item -ItemType Directory $roaming | Out-Null
    New-Item -ItemType Directory $local | Out-Null
    "contrast-check" | Set-Content (Join-Path $local "software-render") -Encoding UTF8
    ('{"Theme":' + $case.ThemeNum + ',"Material":"solid","MotionMode":"off","WelcomeShown":true,"WhatsNewSeenVersion":"9.9.9.0","KeepRunningInTray":false,"SendCrashReports":false,"CrashReportsChoice":false}') | Set-Content (Join-Path $roaming "settings.json") -Encoding UTF8

    $report = Join-Path $root "contrast.txt"
    $appArgs = "--data-root `"$root`" --no-global-input --no-activate --windows-theme=$($case.Windows) --contrast-check"
    $code = [ContrastHiddenDesktop]::Run("contrast-$id", $exePath, $appArgs, $exeDir, [uint32]($TimeoutSeconds * 1000))
    if (Test-Path $report) {
      $lines = Get-Content $report -Encoding UTF8
      $lines | Where-Object { $_ -like "FAIL *" -or $_ -like "CHECK STOPPED*" } | Select-Object -First $ShowFailures | ForEach-Object { "  $_" }
      "$name : $($lines[-2]) $($lines[-1]) (exit=$code)"
      if ($lines[-1] -ne "CONTRAST PASS") { $bad = $true }
      if ($Out) {
        New-Item -ItemType Directory -Force $Out | Out-Null
        $lines | Set-Content (Join-Path $Out "$name.txt") -Encoding UTF8
        $pictures = New-Item -ItemType Directory -Force (Join-Path $Out $name)
        Get-ChildItem (Join-Path $root "contrast-pictures") -Filter *.png -ErrorAction SilentlyContinue | Copy-Item -Destination $pictures
      }
    } else {
      "$name : NO REPORT (exit=$code)"
      $bad = $true
    }
    if ($root -like "*\contrast-check-*") { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
  }
} finally {
  $env:AUTOMATIONPORTAL_NO_CRASH_REPORTS = $prevCrashEnv
}
if ($bad) { "CONTRAST-CHECK FAILED"; exit 1 }
"CONTRAST-CHECK OK"
exit 0
