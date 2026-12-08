using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class ReleaseBadgesTests
{
    [Theory]
    [InlineData("1.0.9", "1.0.9", true)]
    [InlineData("1.0.10", "1.0.9", true)]
    [InlineData("1.0.11", "1.0.9", false)]
    [InlineData("1.0.12", "1.0.9", false)]
    [InlineData("1.0.8", "1.0.9", false)]
    [InlineData("1.1.0", "1.0.9", false)]
    [InlineData("1.0.9", "nonsense", false)]
    public void A_new_tag_shows_for_the_release_that_added_the_feature_and_the_next_one(string current, string introduced, bool shown)
        => Assert.Equal(shown, ReleaseBadges.IsNew(Version.Parse(current), introduced));
}
