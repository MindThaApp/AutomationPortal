using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// The result bar, the undo report and Run History's rows are built from resources only, so every language gets the whole
/// sentence. Keys and placeholders of each language are checked by <see cref="LocalizationParityTests"/>.
/// </summary>
public class RunTextLocalizationTests
{
    private static string? Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        return null;
    }

    // Resource keys and .NET date patterns are not text the user reads.
    private static readonly Regex Key = new(@"^(RunResultText|RunHistory)_[A-Za-z_]+$", RegexOptions.CultureInvariant);
    private static readonly string[] NotText = { "dddd", "d MMMM yyyy", "_One", "_Many" };

    [Theory]
    [InlineData("RunResultText.cs")]
    [InlineData("RunHistoryGrouping.cs")]
    public void No_English_text_is_written_in_the_code(string file)
    {
        var root = Root();
        Assert.NotNull(root);
        var code = File.ReadAllLines(Path.Combine(root!, "src", "AutomationPortal.App", "Logic", file))
            .Select(l => Regex.Replace(l, @"^\s*//.*$", ""));
        var found = new List<string>();
        foreach (var line in code)
            foreach (Match m in Regex.Matches(line, "\\$?\"((?:[^\"\\\\]|\\\\.)*)\""))
            {
                var text = Regex.Replace(m.Groups[1].Value, @"\{[^}]*\}", "");
                if (Key.IsMatch(text) || NotText.Contains(text)) continue;
                if (Regex.IsMatch(text, @"\p{L}{2,}")) found.Add(m.Value);
            }
        Assert.True(found.Count == 0, file + " still has English text: " + string.Join(" | ", found));
    }
}
