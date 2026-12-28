using System.Diagnostics;
using System.Text;
using AutomationPortal.Core;
using AutomationPortal.Core.AppControl;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class PerformancePathTests
{
    private sealed class TestAction(string id, string title, string category, string description = "", params string[] keywords) : ShortcutAction
    {
        public override ActionDescriptor Descriptor { get; } = new()
        {
            Id = id,
            Title = title,
            Category = category,
            Description = description,
            Keywords = keywords,
        };

        public override Task<ContentValue> RunAsync(ActionContext ctx) => Task.FromResult(ContentValue.Empty);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", "Anything", true)]
    [InlineData("   ", "Anything", true)]
    [InlineData("*", "", true)]
    [InlineData("***", "Some Window Title", true)]
    [InlineData("* - Editor", "  draft.txt - EDITOR  ", true)]
    [InlineData("* - Editor", "Editor", false)]
    [InlineData("a.b (1) [x]+?^$", "A.B (1) [X]+?^$", true)]
    [InlineData("Line1*Line2", "Line1\r\nmiddle\nLine2", true)]
    [InlineData("a*b*c", "abc", true)]
    [InlineData("a*b*c", "aXXbYYc", true)]
    [InlineData("a*b*c", "aXXbYYd", false)]
    [InlineData("a*a*b", "aaaaab", true)]
    [InlineData("exact", "exact2", false)]
    public void TitlePattern_Matches_PreservesExactSemantics(string? pattern, string? title, bool expected)
    {
        Assert.Equal(expected, UiTitlePattern.Matches(pattern, title));
    }

    [Fact]
    public void TitlePattern_Matches_StaysFastOnRepeatedWildcards()
    {
        var pattern = string.Concat(Enumerable.Repeat("a*", 25)) + "b";
        var title = new string('a', 200) + "c";

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
            Assert.False(UiTitlePattern.Matches(pattern, title));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Title pattern matching took {sw.Elapsed}.");
    }

    [Fact]
    public void ActionRegistry_Search_RanksWordStartsAheadOfMidWordContains()
    {
        var registry = new ActionRegistry();
        registry.Register(new TestAction("a.exact", "Format", ActionCategories.Text));
        registry.Register(new TestAction("a.prefix", "Format Document", ActionCategories.Text));
        registry.Register(new TestAction("a.word", "Quick Format Tool", ActionCategories.Text));
        registry.Register(new TestAction("a.contains", "Unformatted Output", ActionCategories.Text));
        registry.Register(new TestAction("a.other", "Open Folder", ActionCategories.FilesAndFolders));

        var results = registry.Search("format");
        Assert.Equal(
            new[] { "a.exact", "a.prefix", "a.word", "a.contains" },
            results.Select(r => r.Id).ToArray());

        Assert.Empty(registry.Search("   "));
    }

    [Fact]
    public void ActionRegistry_Search_StaysFastAcrossManyDescriptors()
    {
        var registry = new ActionRegistry();
        for (var i = 0; i < 250; i++)
        {
            registry.Register(new TestAction(
                $"sample.action.{i}",
                $"Run Sample Step Number {i}",
                ActionCategories.Scripting,
                "Performs a synthetic action for lookup testing."));
        }

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            var hits = registry.Search("number");
            Assert.Equal(250, hits.Count);
        }
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Registry search took {sw.Elapsed}.");
    }

    [Fact]
    public void ShortcutVersions_ContentHash_IgnoresVolatileFieldsCaseInsensitively()
    {
        var first = Encoding.UTF8.GetBytes("""{"name":"Sample","modifiedAt":"2026-01-01T00:00:00Z","sortOrder":1,"folderId":null,"pinned":false,"actions":[]}""");
        var second = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("""{"name":"Sample","MODIFIEDAT":"2026-02-02T00:00:00Z","SortOrder":9,"FolderId":"00000000-0000-0000-0000-000000000001","PINNED":true,"actions":[]}"""))
            .ToArray();
        var changed = Encoding.UTF8.GetBytes("""{"name":"Sample Updated","modifiedAt":"2026-01-01T00:00:00Z","actions":[]}""");

        Assert.Equal(ShortcutVersions.ContentHash(first), ShortcutVersions.ContentHash(second));
        Assert.NotEqual(ShortcutVersions.ContentHash(first), ShortcutVersions.ContentHash(changed));

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
            _ = ShortcutVersions.ContentHash(first);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"ContentHash loop took {sw.Elapsed}.");
    }

    [Fact]
    public void AutomationPortalJson_Utf8NoBom_RoundTripsWithoutBom()
    {
        const string sample = "Hello — sample ✓";
        Assert.Empty(AutomationPortalJson.Utf8NoBom.GetPreamble());
        var bytes = AutomationPortalJson.Utf8NoBom.GetBytes(sample);
        Assert.Equal(sample, AutomationPortalJson.Utf8NoBom.GetString(bytes));
    }
}
