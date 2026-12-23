using System.IO;
using AutomationPortal.App.Integration;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Xunit;
using AutomationPortal.TestSupport;

namespace AutomationPortal.App.Tests;

public class RealDataGuardAppTests
{
    private static AutomationPortalPaths TempPaths() => AutomationPortalPaths.ForRoot(Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]));

    [Fact]
    public void The_real_shell_registration_throws() =>
        Refusals.Throws<RealDataAccessException>(() => ShellOptions.ForCurrentUser(TempPaths()));

    [Fact]
    public void Shell_options_that_name_a_real_registry_key_throw_unless_they_are_off()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
        ShellOptions Options(string? classes, string? run) => new()
        {
            ExePath = "x.exe", LauncherPath = "x.exe", SendToFolder = root, DesktopFolder = root, ProgramsFolder = root, IconsFolder = root, StateFile = Path.Combine(root, "state.json"),
            ClassesKey = classes ?? ShellOptions.RealClassesKey, RunKey = run ?? ShellOptions.RealRunKey,
        };
        Refusals.Throws<RealDataAccessException>(() => new WindowsShellIntegration(Options(null, @"Software\Test\Run"), () => Array.Empty<Shortcut>()));
        Refusals.Throws<RealDataAccessException>(() => new WindowsShellIntegration(Options(@"Software\Test\Classes", null), () => Array.Empty<Shortcut>()));
        Assert.False(new WindowsShellIntegration(ShellOptions.Disabled(TempPaths()), () => Array.Empty<Shortcut>()).IsEnabled);
    }

    [Fact]
    public void Shell_options_that_name_a_real_folder_throw_unless_they_are_off()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
        ShellOptions Options(string? desktop = null, string? sendTo = null, string? programs = null, bool enabled = true) => new()
        {
            Enabled = enabled, ExePath = "x.exe", LauncherPath = "x.exe", IconsFolder = root, StateFile = Path.Combine(root, "state.json"),
            DesktopFolder = desktop ?? root, SendToFolder = sendTo ?? root, ProgramsFolder = programs ?? root,
            ClassesKey = @"Software\Test\Classes", RunKey = @"Software\Test\Run", NotifyShell = false, UseJumpList = false,
        };
        static string Real(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        WindowsShellIntegration Make(ShellOptions o) => new(o, () => Array.Empty<Shortcut>());

        Refusals.Throws<RealDataAccessException>(() => Make(Options(desktop: Real(Environment.SpecialFolder.DesktopDirectory))));
        Refusals.Throws<RealDataAccessException>(() => Make(Options(sendTo: Real(Environment.SpecialFolder.SendTo))));
        Refusals.Throws<RealDataAccessException>(() => Make(Options(programs: Path.Combine(Real(Environment.SpecialFolder.Programs), "Sub"))));
        Assert.True(Make(Options()).IsEnabled);
        Assert.False(Make(Options(desktop: Real(Environment.SpecialFolder.DesktopDirectory), enabled: false)).IsEnabled);
    }

    [Fact]
    public void The_real_trial_record_throws() => Refusals.Throws<RealDataAccessException>(() => new RegistryTrialMarker());

    [Fact]
    public void The_store_marker_without_a_folder_throws() => Refusals.Throws<RealDataAccessException>(() => new StoreLicensing());

    [Fact]
    public void The_app_log_is_in_the_temp_folder() => Assert.StartsWith(Path.GetTempPath(), AppLog.FilePath);
}
