using System.Text.RegularExpressions;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>
/// Code and tests must never listen on every network address: Windows Firewall then asks the user for permission
/// each time a test program runs from a new folder. Listen on loopback, on port 0.
/// </summary>
public class LoopbackOnlyGuardTests
{
    private static readonly Regex AnyAddress = new(
        @"IPAddress\s*\.\s*(Any|IPv6Any)\b|""0\.0\.0\.0""|http://\+:|http://\*:|ListenAnyIP|\bnew\s+UdpClient\s*\(\s*\d",
        RegexOptions.Compiled);

    [Fact]
    public void No_source_or_test_file_binds_to_every_address()
    {
        var root = FindRepoRoot();
        var hits = new List<string>();
        foreach (var dir in new[] { "src", "tests" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
        {
            var sep = Path.DirectorySeparatorChar;
            if (file.Contains(sep + "obj" + sep) || file.Contains(sep + "bin" + sep)) continue;
            if (Path.GetFileName(file) == "LoopbackOnlyGuardTests.cs") continue;
            var n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                if (AnyAddress.IsMatch(line)) hits.Add($"{Path.GetRelativePath(root, file)}:{n}: {line.Trim()}");
            }
        }
        Assert.True(hits.Count == 0, "Bind to IPAddress.Loopback / 127.0.0.1 instead:\n" + string.Join("\n", hits));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src")) ) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
