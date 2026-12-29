using System.Text;
using System.Text.Json;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class ParserHostileInputTests
{
    [Fact]
    public void ContentValue_TryParseJson_HandlesNullEmptyAndTruncated()
    {
        Assert.False(ContentValue.TryParseJson(null!, out _));
        Assert.False(ContentValue.TryParseJson("", out _));
        Assert.False(ContentValue.TryParseJson("   \t\r\n  ", out _));
        Assert.False(ContentValue.TryParseJson("{\"a\":", out _));
        Assert.False(ContentValue.TryParseJson("[1, 2,", out _));
        Assert.False(ContentValue.TryParseJson("{\"a\":\"\0\u0001\"", out _));
    }

    [Fact]
    public void ContentValue_FromJson_RejectsDeeplyNestedJson()
    {
        var depth = 80;
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);
        Assert.ThrowsAny<JsonException>(() => ContentValue.FromJson(deep));
        Assert.False(ContentValue.TryParseJson(deep, out _));
    }

    [Fact]
    public void ContentValue_Converter_RejectsDeeplyNestedDictionariesEvenWithHighOptionsMaxDepth()
    {
        // With nested Dictionary items, calling JsonSerializer.Deserialize inside the converter used to reset depth tracking.
        var depth = 70;
        var sb = new StringBuilder();
        for (var i = 0; i < depth; i++) sb.Append("[{\"kind\":\"Dictionary\",\"v\":{\"a\":");
        sb.Append("[{\"kind\":\"Text\",\"v\":\"leaf\"}]");
        for (var i = 0; i < depth; i++) sb.Append("}}]");

        var options = new JsonSerializerOptions { MaxDepth = 512 };
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>(sb.ToString(), options));
    }

    [Fact]
    public void ContentValue_Converter_RejectsMalformedAndOverflowingFields()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>("[123]"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>("[{\"kind\":\"Boolean\",\"v\":\"not-a-bool\"}]"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>("[{\"kind\":\"Date\",\"v\":\"not-a-date\"}]"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>("[{\"kind\":\"Image\",\"v\":\"a.png\",\"w\":99999999999999999999}]"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContentValue>("[{\"kind\":\"Dictionary\",\"v\":null}]"));
    }

    [Fact]
    public void ContentValue_Regexes_HandleHugeInputsWithoutHanging()
    {
        var hugeDigits = new string('1', 50_000) + "," + new string('2', 50_000);
        var numbers = ContentValue.Text(hugeDigits).AsNumbers();
        Assert.NotEmpty(numbers);

        var hugeNoUrl = new string('a', 50_000) + ".b";
        Assert.Empty(ContentValue.Text(hugeNoUrl).AsUrls());
    }

    [Fact]
    public void PackageCapabilities_RejectsOversizedDtdAndMalformedXml()
    {
        var huge = "<Package><Capabilities><Capability Name=\"unvirtualizedResources\"/></Capabilities>"
                   + new string(' ', 2 * 1024 * 1024) + "</Package>";
        Assert.False(PackageCapabilities.ManifestTextDeclaresUnvirtualizedResources(huge));

        const string dtd = "<!DOCTYPE foo [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;\">]><Package><Capability Name=\"unvirtualizedResources\"/></Package>";
        Assert.False(PackageCapabilities.ManifestTextDeclaresUnvirtualizedResources(dtd));

        Assert.False(PackageCapabilities.ManifestTextDeclaresUnvirtualizedResources(null));
        Assert.False(PackageCapabilities.ManifestTextDeclaresUnvirtualizedResources("<Package><Capability Name=\"unvirtualizedResources\""));
        Assert.False(PackageCapabilities.ManifestTextDeclaresUnvirtualizedResources("\0\u0007<>"));
    }

    [Fact]
    public void ShortcutPackage_RejectsNullEmptyOversizedAndDeeplyNested()
    {
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse(null!));
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse(""));

        var oversized = "{\"format\":\"autoportal.shortcut\",\"version\":1,\"shortcut\":{\"name\":\""
                        + new string('a', ShortcutPackage.MaxPackageChars) + "\"}}";
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse(oversized));

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(oversized));
        Assert.Throws<LibraryException>(() => ShortcutPackage.Load(stream));

        var deep = "{\"format\":\"autoportal.shortcut\",\"version\":1,\"shortcut\":"
                   + string.Concat(Enumerable.Repeat("{\"a\":", 80)) + "1" + new string('}', 80) + "}";
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse(deep));
    }

    [Fact]
    public void ShortcutPackage_OpensLargeShortcutOver4MillionChars()
    {
        var large = new Shortcut
        {
            Name = "Large Shortcut",
            Description = new string('x', 5 * 1024 * 1024),
        };
        var json = ShortcutPackage.Serialize(large);
        Assert.True(json.Length > 4 * 1024 * 1024);

        var parsed = ShortcutPackage.Parse(json);
        Assert.Equal("Large Shortcut", parsed.Name);
        Assert.Equal(5 * 1024 * 1024, parsed.Description?.Length);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var loaded = ShortcutPackage.Load(stream);
        Assert.Equal("Large Shortcut", loaded.Name);
    }

    [Fact]
    public void LibraryBackup_ReadShortcutsDetailed_ReportsSkippedEntriesInsteadOfSwallowing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ap-backup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var zipPath = Path.Combine(dir, "backup.zip");
            var good = new Shortcut { Name = "Good One" };
            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry(LibraryBackup.ImportEntryFolder + "/Good One.autoportal").Open(), new UTF8Encoding(false)))
                    w.Write(ShortcutPackage.Serialize(good));
                using (var w = new StreamWriter(zip.CreateEntry(LibraryBackup.ImportEntryFolder + "/Damaged.autoportal").Open(), new UTF8Encoding(false)))
                    w.Write("{not valid json");
            }

            var result = LibraryBackup.ReadShortcutsDetailed(zipPath);
            Assert.Single(result.Shortcuts);
            Assert.Equal("Good One", result.Shortcuts[0].Name);
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal("Damaged.autoportal", skipped.EntryName);
            Assert.False(string.IsNullOrWhiteSpace(skipped.Reason));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ShortcutPackage_RejectsTruncatedAndMalformedJson()
    {
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse("{\"format\":\"autoportal.shortcut\",\"version\":1,\"shortcut\":{"));
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse("{\"format\":\"autoportal.shortcut\",\"version\":999999999999999,\"shortcut\":{}}"));
        Assert.Throws<LibraryException>(() => ShortcutPackage.Parse("{\"format\":\"autoportal.shortcut\",\"version\":1,\"shortcut\":{\"schemaVersion\":\"bad\"}}"));
    }

    [Fact]
    public void LaunchArguments_HandlesNullsMalformedQueriesAndControlChars()
    {
        Assert.False(LaunchArguments.IsLinkLaunch(null!));
        Assert.False(LaunchArguments.IsLinkLaunch(new string[] { null!, "--background" }));

        var empty = LaunchArguments.Parse(null!);
        Assert.True(empty.IsEmpty);

        var withNull = LaunchArguments.Parse(new string[] { null!, "--background" });
        Assert.True(withNull.Background);

        Assert.Empty(LaunchArguments.ParseQuery(null!));
        Assert.Empty(LaunchArguments.ParseQueryAll(null!));

        var malformed = LaunchArguments.ParseQuery("?name=%E0%A4%A&bad=%ZZ&empty=&keyonly");
        Assert.True(malformed.ContainsKey("name"));
        Assert.True(malformed.ContainsKey("keyonly"));

        Assert.NotNull(LaunchArguments.PickPathProblem("C:\\folder\\file\0name.txt"));
        Assert.NotNull(LaunchArguments.NewShortcutPathProblem("C:\\folder\\file\u0007.txt"));
    }

    [Fact]
    public void LaunchArguments_CapsHugeShareText()
    {
        var huge = new string('x', LaunchArguments.MaxShareText + 5000);
        var cmd = LaunchArguments.Parse(new[] { "--share-text", huge });
        Assert.NotNull(cmd.ShareText);
        Assert.Equal(LaunchArguments.MaxShareText, cmd.ShareText!.Length);
    }

    [Fact]
    public void SnippetExpander_HandlesNullsAndBadDateFormats()
    {
        Assert.Empty(SnippetExpander.FillInLabels(null!));
        Assert.Equal(("", null), SnippetExpander.Expand(null!, DateTimeOffset.UtcNow, null));
        Assert.Equal("", SnippetExpander.ApplyTypedCase(null!, ""));
        Assert.Equal("abc", SnippetExpander.ApplyTypedCase(null!, "abc"));
        Assert.Equal("", SnippetExpander.ApplyTypedCase("Ab", null!));

        var (result, cursor) = SnippetExpander.Expand("{date:%%%invalid%%%}{cursor}!", DateTimeOffset.UtcNow, null);
        Assert.Contains("%%%invalid%%%", result);
        Assert.Equal(1, cursor);
    }

    [Fact]
    public void CallerConsent_TryParsePair_HandlesNullAndMalformed()
    {
        Assert.False(CallerConsent.TryParsePair(null!, out _, out _));
        Assert.False(CallerConsent.TryParsePair("", out _, out _));
        Assert.False(CallerConsent.TryParsePair("/00000000-0000-0000-0000-000000000000", out _, out _));
        Assert.False(CallerConsent.TryParsePair("app/not-a-guid", out _, out _));
    }

    [Fact]
    public void SummarySegment_Parse_HandlesNullAndUnclosedBraces()
    {
        Assert.Empty(SummarySegment.Parse(null!));
        Assert.Empty(SummarySegment.Parse(""));
        var unclosed = SummarySegment.Parse("Open {brace without close");
        Assert.Single(unclosed);
        Assert.False(unclosed[0].IsToken);
    }

    [Fact]
    public void ConflictCopy_Is_HandlesNullAndHostileLongNames()
    {
        Assert.False(ConflictCopy.Is(null!));
        Assert.False(ConflictCopy.Is(""));

        var hostile = "automations (" + string.Concat(Enumerable.Repeat("conflict", 1000)) + ".json";
        Assert.False(ConflictCopy.Is(hostile));
    }

    [Fact]
    public void PluralAgreement_HandlesNulls()
    {
        Assert.Null(PluralAgreement.Singular(null!));
        Assert.Null(PluralAgreement.SingularLeadingUnit(null!));
        Assert.Null(PluralAgreement.Fix(null!));
    }

    [Fact]
    public void AppEvents_TryParse_RejectsOversizedAndDeeplyNestedPayloads()
    {
        var now = DateTimeOffset.UtcNow;
        var huge = "{\"k\":\"" + new string('a', AppEvents.MaxPayloadChars + 10) + "\"}";
        Assert.False(AppEvents.TryParse(new PipeRequest { Kind = "event", Name = "app.test", Input = huge }, now, out _, out var hugeProblem));
        Assert.NotNull(hugeProblem);

        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 20)) + "1" + new string('}', 20);
        Assert.False(AppEvents.TryParse(new PipeRequest { Kind = "event", Name = "app.test", Input = deep }, now, out _, out var deepProblem));
        Assert.NotNull(deepProblem);
    }
}
