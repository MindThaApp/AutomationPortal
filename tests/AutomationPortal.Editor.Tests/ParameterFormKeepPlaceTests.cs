using System.IO;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>
/// Source-contract checks ensuring ParameterForm caches row elements and toggles visibility on
/// controlling parameter changes instead of clearing and rebuilding its stack.
/// </summary>
public sealed class ParameterFormKeepPlaceTests
{
    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    [Fact]
    public void ParameterForm_toggles_cached_row_visibility_on_commit_instead_of_clearing_stack()
    {
        var path = Path.Combine(RepoRoot(), "src", "AutomationPortal.Editor", "ParameterForm.cs");
        var code = File.ReadAllText(path);

        var onCommitStart = code.IndexOf("private void OnCommit(", StringComparison.Ordinal);
        Assert.True(onCommitStart >= 0);
        var onCommit = code[onCommitStart..];
        Assert.Contains("UpdateVisibility()", onCommit);
        Assert.DoesNotContain("_stack.Children.Clear()", onCommit);
        Assert.DoesNotContain("Rebuild()", onCommit);

        var updateStart = code.IndexOf("private void UpdateVisibility()", StringComparison.Ordinal);
        Assert.True(updateStart >= 0);
        var updateEnd = code.IndexOf("private FrameworkElement Row(", updateStart, StringComparison.Ordinal);
        Assert.True(updateEnd > updateStart);
        var update = code[updateStart..updateEnd];
        Assert.DoesNotContain("_stack.Children.Clear()", update);
        Assert.Contains("Visibility.Visible : Visibility.Collapsed", update);
    }
}
