using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;
using AutomationPortal.TestSupport;

namespace AutomationPortal.Core.Tests;

public sealed class RealDataGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    private static string Real(Environment.SpecialFolder parent, string name) =>
        Path.Combine(Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify), name);

    [Fact]
    public void The_real_folders_throw_and_say_what_to_do()
    {
        Assert.True(RealDataGuard.IsOn);   // checked first: without the guard the next line would open the real folders
        var ex = Refusals.Throws<RealDataAccessException>(() => AutomationPortalPaths.Default);
        Assert.Contains(RealDataGuard.EnvVar, ex.Message);
        Assert.Contains("ForRoot", ex.Message);
        Refusals.Throws<RealDataAccessException>(() => AutomationPortalPaths.Default);   // the refusal is not cached as a success
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths());
    }

    [Fact]
    public void One_missing_root_is_enough_to_throw()
    {
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(roamingRoot: Path.Combine(_root, "r")));
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(localRoot: Path.Combine(_root, "l")));
        Assert.False(Directory.Exists(_root));
    }

    [Theory]
    [InlineData("Automation Portal")]
    [InlineData("Flowmate")]
    [InlineData(@"Automation Portal\deeper")]
    public void A_real_folder_given_by_name_throws_too(string name)
    {
        var temp = Path.Combine(_root, "x");
        var roaming = Real(Environment.SpecialFolder.ApplicationData, name);
        var local = Real(Environment.SpecialFolder.LocalApplicationData, name);
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(roaming, temp));
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(temp, local));
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(temp, temp, null, roaming, null));
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(temp, temp, roaming));
    }

    [Theory]
    [InlineData(@"\\?\")]
    [InlineData(@"\\.\")]
    [InlineData("//?/")]
    public void The_long_form_of_a_real_folder_throws_too(string prefix)
    {
        var temp = Path.Combine(_root, "x");
        var roaming = prefix + Real(Environment.SpecialFolder.ApplicationData, "Automation Portal");
        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(roaming, temp));
        Refusals.Throws<RealDataAccessException>(() => { RealDataGuard.CheckFolder(prefix + Real(Environment.SpecialFolder.SendTo, "a.lnk"), Environment.SpecialFolder.SendTo); return null; });
        RealDataGuard.CheckPath(prefix + temp);   // a temp folder is fine in either form
        RealDataGuard.CheckPath(prefix + Real(Environment.SpecialFolder.ApplicationData, "Automation Portal 2"));
    }

    [Fact]
    public void It_throws_before_an_old_folder_is_copied_or_a_leftover_copy_is_removed()
    {
        var oldRoaming = Path.Combine(_root, "old");
        var newRoaming = Path.Combine(_root, "new");
        var leftover = newRoaming + DataRootMigration.TempMarker + "0123abcd";
        Directory.CreateDirectory(oldRoaming);
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(oldRoaming, "settings.json"), "{}");
        Directory.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddDays(-2));

        Refusals.Throws<RealDataAccessException>(() => new AutomationPortalPaths(newRoaming, null, null, oldRoaming, null));

        Assert.False(Directory.Exists(newRoaming));
        Assert.True(Directory.Exists(leftover));
    }

    [Fact]
    public void Services_only_ask_for_the_real_folders_when_no_paths_were_given()
    {
        var services = new AutomationPortalServices();
        Refusals.Throws<RealDataAccessException>(() => services.Paths);

        services.Paths = AutomationPortalPaths.ForRoot(_root);
        Assert.StartsWith(_root, services.Paths.LocalRoot);
        using var host = new TestHost();
        Assert.StartsWith(host.Root, host.Services.Paths.LocalRoot);
    }

    [Fact]
    public void A_program_started_by_a_test_inherits_the_guard_and_the_temp_root()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c echo %{RealDataGuard.EnvVar}%#%AUTOMATIONPORTAL_DATA_ROOT%")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        Assert.Equal("1#" + Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT"), output);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void Only_the_value_1_turns_it_on(string? value, bool on) => Assert.Equal(on, RealDataGuard.IsSet(value));
}
