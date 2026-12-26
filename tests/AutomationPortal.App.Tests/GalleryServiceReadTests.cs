using System.IO;
using AutomationPortal.App.Services;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class GalleryServiceReadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-gallery-" + Guid.NewGuid().ToString("N"));

    public GalleryServiceReadTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void A_file_that_cannot_be_read_is_reported_not_left_out_in_silence()
    {
        File.WriteAllText(Path.Combine(_root, "broken.autoportal"), "{oops");
        var file = Path.Combine(_root, "locked.autoportal");
        File.WriteAllText(file, "{}");
        var gallery = new GalleryService(_root);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Empty(gallery.Load());
        Assert.Equal(2, gallery.Problems.Count);
        Assert.Contains(gallery.Problems, p => p.StartsWith("locked.autoportal", StringComparison.Ordinal));
    }

    [Fact]
    public void A_locked_index_only_costs_the_headings()
    {
        var index = Path.Combine(_root, "index.json");
        File.WriteAllText(index, "{}");
        var gallery = new GalleryService(_root);
        using (new FileStream(index, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Empty(gallery.Load());
        Assert.Empty(gallery.Problems);
    }
}
