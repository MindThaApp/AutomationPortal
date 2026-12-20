using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class BuildStampTests
{
    [Fact]
    public void A_known_commit_and_date_are_shown_together()
        => Assert.Equal("dc656bea · 2026-12-20", BuildStamp.Describe("dc656bea", "2026-12-20"));

    [Theory]
    [InlineData(null, "2026-12-20", "2026-12-20")]
    [InlineData("dc656bea", null, "dc656bea")]
    [InlineData("unknown", "not a date", "")]
    [InlineData("", "2026-13-45", "")]
    [InlineData("DC656BEA ", " 2026-12-20", "dc656bea · 2026-12-20")]
    public void Anything_missing_or_malformed_is_left_out(string? commit, string? date, string expected)
        => Assert.Equal(expected, BuildStamp.Describe(commit, date));

    [Fact]
    public void A_store_build_line_never_changes()
        => Assert.Equal("Version 1.3.8", BuildStamp.AboutLine("Version 1.3.8", false, "Personal build", "dc656bea", "2026-12-20"));

    [Fact]
    public void A_personal_build_line_says_so_and_adds_the_stamp()
    {
        Assert.Equal("Version 1.3.8 · Personal build · dc656bea · 2026-12-20",
            BuildStamp.AboutLine("Version 1.3.8", true, "Personal build", "dc656bea", "2026-12-20"));
        Assert.Equal("Version 1.3.8 · Personal build",
            BuildStamp.AboutLine("Version 1.3.8", true, "Personal build", null, null));
    }
}
