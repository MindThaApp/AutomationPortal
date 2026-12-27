using System.IO;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Source-contract checks ensuring Settings › AI, the automation wizard, and the Get AI ready sheet
/// update controls in place instead of clearing and recreating their child trees.
/// </summary>
public sealed class KeepPlaceContractTests
{
    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static string ReadAppFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot(), "src", "AutomationPortal.App" }.Concat(parts).ToArray()));

    [Fact]
    public void AiSettingsPanel_updates_cards_in_place_without_clearing_root()
    {
        var code = ReadAppFile("Pages", "AiSettingsPanel.cs");

        Assert.DoesNotContain("_root.Children.Clear()", code);
        Assert.DoesNotContain(".Children.Clear()", code);
        Assert.Contains("private void EnsureBuilt()", code);
        Assert.Contains("private readonly Dictionary<string, ProviderCardHandle> _providerCards = new();", code);
        Assert.Contains("handle.Form.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("handle.KeyRow.Visibility = store.KeysReadOnlyReason is null ? Visibility.Visible : Visibility.Collapsed;", code);
        Assert.Contains("UpdateWindowsAiCard(Store, Store.DefaultProviderId);", code);
        Assert.Contains("UpdateHostCard(store, defaultId);", code);
        // Only a card's own successful Save clears its PasswordBox input.
        Assert.Equal(1, code.Split("key.Password = string.Empty;", StringSplitOptions.None).Length - 1);
    }
}
