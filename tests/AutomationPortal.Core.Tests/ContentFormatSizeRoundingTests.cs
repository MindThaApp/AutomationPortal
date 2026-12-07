using System.Globalization;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class ContentFormatSizeRoundingTests
{
    private static T WithCulture<T>(string name, Func<T> body)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name);
            return body();
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Theory]
    [InlineData(0L, "0 bytes")]
    [InlineData(1L, "1 byte")]
    [InlineData(2L, "2 bytes")]
    [InlineData(1023L, "1023 bytes")]
    [InlineData(-1L, "-1 bytes")]
    [InlineData(-5L, "-5 bytes")]
    [InlineData(-1024L, "-1024 bytes")]
    public void Size_below_kilobyte_and_negative_values_use_bytes(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData(1024L, "1 KB")]
    [InlineData(1L << 20, "1 MB")]
    [InlineData(1L << 30, "1 GB")]
    [InlineData(1L << 40, "1 TB")]
    public void Size_exact_powers_of_1024_format_as_one_of_unit(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData((1L << 20) - 1L, "1 MB")]
    [InlineData((1L << 30) - 1L, "1 GB")]
    [InlineData((1L << 40) - 1L, "1 TB")]
    public void Size_one_byte_below_unit_boundary_promotes_to_next_unit(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData((1023L << 10) + 511L, "1023 KB")]
    [InlineData((1023L << 10) + 512L, "1 MB")]
    [InlineData((1023L << 20) + (512L << 10) - 1L, "1023 MB")]
    [InlineData((1023L << 20) + (512L << 10), "1 GB")]
    [InlineData((1023L << 30) + (512L << 20) - 1L, "1023 GB")]
    [InlineData((1023L << 30) + (512L << 20), "1 TB")]
    public void Size_halfway_rounding_edges_promote_only_when_rounding_to_1024(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData((1023L << 40) + (511L << 30), "1023 TB")]
    [InlineData((1023L << 40) + (512L << 30), "1024 TB")]
    [InlineData((1L << 50) - 1L, "1024 TB")]
    [InlineData(1L << 50, "1024 TB")]
    [InlineData(long.MaxValue, "8388608 TB")]
    public void Size_large_terabyte_values_stay_in_TB(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(102399L, "100 KB")]
    [InlineData(102400L, "100 KB")]
    [InlineData(1023L << 10, "1023 KB")]
    [InlineData(1572864L, "1.5 MB")]
    public void Size_non_boundary_values_are_unchanged(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("en-US", () => ContentFormat.Size(bytes)));

    [Theory]
    [InlineData(1048575L, "1 MB")]
    [InlineData(1098974756864L, "1 TB")]
    [InlineData(1536L, "1,5 KB")]
    public void Size_respects_current_culture_without_breaking_promotion(long bytes, string expected) =>
        Assert.Equal(expected, WithCulture("de-DE", () => ContentFormat.Size(bytes)));
}
