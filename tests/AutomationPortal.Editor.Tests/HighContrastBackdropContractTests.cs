using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>
/// Setting WindowBackdropType on a window that already has a handle rebuilds its window chrome. In high contrast that fails
/// ("not a context for this Freezable") and leaves the window blank, so no code may do it while high contrast is on.
/// Setting it in a window's own constructor or object initializer is fine: there is no handle yet.
/// </summary>
public class HighContrastBackdropContractTests
{
    private static readonly Regex Assignment = new(@"\b\w+\.WindowBackdropType\s*=(?![=>])");
    private static readonly Regex Guard = new(@"!HighContrast\.Active|if \(HighContrast\.Active\).*\breturn;");

    [Fact]
    public void High_contrast_handling_never_sets_the_backdrop_type()
    {
        var file = Path.Combine(Source(), "AutomationPortal.Editor", "HighContrast.cs");
        Assert.Empty(Assignments(file).Select(a => a.Text));
    }

    [Fact]
    public void Every_change_of_an_existing_windows_backdrop_type_is_skipped_in_high_contrast()
    {
        var all = Directory.EnumerateFiles(Source(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(Assignments).ToList();
        Assert.NotEmpty(all);
        Assert.Empty(all.Where(a => !a.Guarded).Select(a => a.Text));
    }

    [Fact]
    public void The_window_background_resource_is_the_system_window_colour()
    {
        var xaml = File.ReadAllText(Path.Combine(Source(), "AutomationPortal.Editor", "Resources", "Tokens.HighContrast.xaml"));
        Assert.Matches("x:Key=\"" + HighContrast.WindowBackgroundKey + "\" Color=\"\\{x:Static sw:SystemColors.WindowColor\\}\"", xaml);
    }

    private static IEnumerable<(string Text, bool Guarded)> Assignments(string file)
    {
        var lines = File.ReadAllLines(file);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("//") || !Assignment.IsMatch(lines[i])) continue;
            var guarded = lines[Math.Max(0, i - 3)..(i + 1)].Any(l => Guard.IsMatch(l));
            yield return ($"{Path.GetFileName(file)}:{i + 1} {lines[i].Trim()}", guarded);
        }
    }

    private static string Source()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var src = Path.Combine(dir.FullName, "src");
            if (Directory.Exists(Path.Combine(src, "AutomationPortal.Editor"))) return src;
        }
        throw new DirectoryNotFoundException("src");
    }
}
