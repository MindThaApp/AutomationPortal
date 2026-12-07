using System.Globalization;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class ContentFormatTests
{
    private static T WithCulture<T>(string name, Func<T> body)
    {
        var old = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = new CultureInfo(name); return body(); }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Theory]
    [InlineData(0d, "0")]
    [InlineData(3d, "3")]
    [InlineData(-3d, "-3")]
    [InlineData(12.5, "12.5")]
    [InlineData(-0.25, "-0.25")]
    [InlineData(1e15, "1000000000000000")]
    [InlineData(1e20, "100000000000000000000")]
    public void Number_formats_plain_values_without_exponent(double input, string expected) =>
        Assert.Equal(expected, ContentFormat.Number(input));

    [Fact]
    public void Number_negative_zero_is_plain_zero() => Assert.Equal("0", ContentFormat.Number(-0.0));

    [Fact]
    public void Number_drops_floating_point_noise() => Assert.Equal("0.3", ContentFormat.Number(0.1 + 0.2));

    [Fact]
    public void Number_keeps_nan_and_infinities_readable()
    {
        Assert.Equal("NaN", ContentFormat.Number(double.NaN));
        Assert.Equal("Infinity", ContentFormat.Number(double.PositiveInfinity));
        Assert.Equal("-Infinity", ContentFormat.Number(double.NegativeInfinity));
    }

    [Fact]
    public void Number_ignores_the_current_culture() =>
        Assert.Equal("1234.5", WithCulture("de-DE", () => ContentFormat.Number(1234.5)));

    [Fact]
    public void Number_does_not_group_thousands() => Assert.Equal("1234567", ContentFormat.Number(1234567));

    [Theory]
    [InlineData(0L, "0 bytes")]
    [InlineData(1L, "1 byte")]
    [InlineData(2L, "2 bytes")]
    [InlineData(1023L, "1023 bytes")]
    [InlineData(-5L, "-5 bytes")]
    public void Size_below_one_kilobyte_is_spelled_in_bytes(long bytes, string expected) =>
        Assert.Equal(expected, ContentFormat.Size(bytes));

    [Theory]
    [InlineData(1024L, "1 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(2560L, "2.5 KB")]
    [InlineData(153600L, "150 KB")]
    [InlineData(1048576L, "1 MB")]
    [InlineData(1073741824L, "1 GB")]
    [InlineData(1099511627776L, "1 TB")]
    public void Size_picks_the_unit_and_one_decimal_below_100(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Fact]
    public void Size_stops_at_terabytes_for_huge_values()
    {
        Assert.Equal("1024 TB", WithCulture("en-US", () => ContentFormat.Size(1L << 50)));
        Assert.EndsWith(" TB", WithCulture("en-US", () => ContentFormat.Size(long.MaxValue)));
    }

    [Fact]
    public void Size_uses_the_current_culture_decimal_separator() =>
        Assert.Equal("1,5 KB", WithCulture("de-DE", () => ContentFormat.Size(1536)));

    [Fact]
    public void Date_is_local_short_date_and_time()
    {
        var local = new DateTimeOffset(2026, 2, 10, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 2, 10, 9, 0, 0)));
        Assert.Equal("2/10/2026 9:00 AM", WithCulture("en-US", () => ContentFormat.Date(local)));
    }

    [Fact]
    public void Date_converts_utc_input_to_local_time()
    {
        var utc = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var expected = utc.ToLocalTime().ToString("g", new CultureInfo("en-US"));
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Date(utc)));
    }

    [Fact]
    public void Truncate_keeps_short_text_and_text_exactly_at_the_limit()
    {
        Assert.Equal("abc", ContentFormat.Truncate("abc", 10));
        Assert.Equal("abc", ContentFormat.Truncate("abc", 3));
        Assert.Equal("", ContentFormat.Truncate("", 0));
    }

    [Fact]
    public void Truncate_replaces_the_last_allowed_character_with_an_ellipsis() =>
        Assert.Equal("abc\u2026", ContentFormat.Truncate("abcdef", 4));

    [Fact]
    public void Truncate_one_over_the_limit_still_fits_the_limit() =>
        Assert.Equal(5, ContentFormat.Truncate("abcdef", 5).Length);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-3)]
    public void Truncate_with_tiny_or_negative_limit_does_not_throw(int max) =>
        Assert.Equal("\u2026", ContentFormat.Truncate("abc", max));
}

public class FileKindsTests
{
    [Theory]
    [InlineData("jpg", "Image")]
    [InlineData("heic", "Image")]
    [InlineData("svg", "Image")]
    [InlineData("pdf", "PDF")]
    [InlineData("docx", "Document")]
    [InlineData("md", "Document")]
    [InlineData("csv", "Spreadsheet")]
    [InlineData("pptx", "Presentation")]
    [InlineData("flac", "Audio")]
    [InlineData("mkv", "Video")]
    [InlineData("7z", "Archive")]
    [InlineData("ps1", "Program")]
    public void Each_known_extension_maps_to_its_kind(string ext, string kind) =>
        Assert.Equal(kind, FileKinds.OfExtension(ext));

    [Theory]
    [InlineData(".PNG", "Image")]
    [InlineData("PdF", "PDF")]
    [InlineData(".Exe", "Program")]
    public void Extension_lookup_ignores_case_and_a_leading_dot(string ext, string kind) =>
        Assert.Equal(kind, FileKinds.OfExtension(ext));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("xyz")]
    [InlineData(" png")]
    public void Unknown_empty_or_null_extension_is_Other(string? ext) =>
        Assert.Equal("Other", FileKinds.OfExtension(ext));

    [Theory]
    [InlineData(@"C:\pics\holiday.JPG", "Image")]
    [InlineData(@"C:\docs\report.final.pdf", "PDF")]
    [InlineData(@"C:\backup\site.tar.gz", "Archive")]
    [InlineData(@"C:\a.b\README", "Other")]
    [InlineData(@"C:\work\.gitignore", "Other")]
    [InlineData(@"C:\work\file.", "Other")]
    [InlineData("noextension", "Other")]
    public void Of_classifies_by_the_last_extension_of_the_file_name(string path, string kind) =>
        Assert.Equal(kind, FileKinds.Of(path));

    [Fact]
    public void IsImage_is_true_only_for_images()
    {
        Assert.True(FileKinds.IsImage("a.webp"));
        Assert.False(FileKinds.IsImage("a.pdf"));
        Assert.False(FileKinds.IsImage("webp"));
    }
}
