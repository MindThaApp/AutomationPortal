using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Sends the app log of a test run to a temp file. Set before anything in this assembly runs, so <see cref="AppLog"/> never works out its
/// default path, which would open the real data folders and could even copy an old one over.
/// </summary>
internal static class TestLog
{
    internal static readonly string File = Path.Combine(Path.GetTempPath(), "automationportal-tests", "app.log");

    [ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_LOG", File);
}

public class TestLogTests
{
    [Fact]
    public void Tests_never_write_to_the_real_log()
    {
        Assert.Equal(TestLog.File, Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LOG"));
        Assert.StartsWith(Path.GetTempPath(), AppLog.FilePath);   // another test may have chosen its own temp file
    }
}
