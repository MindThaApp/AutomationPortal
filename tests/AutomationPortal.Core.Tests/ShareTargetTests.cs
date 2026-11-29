using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ShareTargetTests
{
    private static Shortcut Make(string name, params ContentKind[] accepts)
    {
        var s = new Shortcut { Name = name };
        foreach (var k in accepts) s.AcceptsInput.Add(k);
        return s;
    }

    [Fact]
    public void Parses_share_arguments()
    {
        var launch = LaunchArguments.Parse(new[] { "--share-link", "https://example.com/a" });
        Assert.True(launch.HasShare);
        Assert.True(launch.ShareIsLink);
        var items = ShareItems.From(launch);
        Assert.Equal(ContentKind.Url, items.Kind);
    }

    [Fact]
    public void Shared_text_is_text()
    {
        var items = new ShareItems(Array.Empty<string>(), "hello", false);
        Assert.Equal(ContentKind.Text, items.Kind);
        Assert.False(items.IsEmpty);
    }

    [Fact]
    public void Images_are_recognised_by_extension()
    {
        var items = new ShareItems(new[] { @"C:\x\a.PNG", @"C:\x\b.jpg" }, null, false);
        Assert.Equal(ContentKind.Image, items.Kind);
    }

    [Fact]
    public void Rank_puts_fitting_shortcuts_first_and_hides_nothing()
    {
        var items = new ShareItems(new[] { @"C:\x\a.png" }, null, false);
        var text = Make("Aardvark", ContentKind.Text);
        var image = Make("Zebra", ContentKind.Image);
        var any = Make("Middle", ContentKind.Any);
        var none = Make("Nothing");
        var ranked = items.Rank(new[] { text, none, image, any });
        Assert.Equal(4, ranked.Count);
        Assert.Equal(new[] { "Middle", "Zebra" }, ranked.Take(2).Select(s => s.Name));
        Assert.False(items.Fits(none));
        Assert.False(items.Fits(text));
    }

    [Fact]
    public void Link_fits_text_shortcuts()
    {
        var items = new ShareItems(Array.Empty<string>(), "https://example.com", true);
        Assert.True(items.Fits(Make("T", ContentKind.Text)));
        Assert.True(items.Fits(Make("U", ContentKind.Url)));
    }

    [Fact]
    public void Manifests_declare_the_share_target()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "packaging"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        foreach (var f in new[] { "AppxManifest.store.template.xml", "AppxManifest.full.template.xml" })
        {
            var xml = File.ReadAllText(Path.Combine(dir!, "packaging", f));
            Assert.Contains("windows.shareTarget", xml);
            Assert.Contains("StorageItems", xml);
        }
    }
}
