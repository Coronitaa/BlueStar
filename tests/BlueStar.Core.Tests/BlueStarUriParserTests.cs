using BlueStar.Core.Helpers;
using FluentAssertions;
using Xunit;

namespace BlueStar.Core.Tests;

public sealed class BlueStarUriParserTests
{
    [Theory]
    [InlineData("bluestar://explore/730", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("bluestar://explore/730/", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("BLUESTAR://EXPLORE/1091500", BlueStarLinkAction.ExploreGame, 1091500u)]
    [InlineData("bluestar://explore?appId=413150", BlueStarLinkAction.ExploreGame, 413150u)]
    [InlineData("bluestar://explore?appid=413150", BlueStarLinkAction.ExploreGame, 413150u)]
    [InlineData("bluestar://app/730", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("bluestar://game/730", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("bluestar://open/730", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("bluestar://730", BlueStarLinkAction.ExploreGame, 730u)]
    [InlineData("bluestar://instance/730", BlueStarLinkAction.InstanceOrExploreGame, 730u)]
    [InlineData("bluestar://library/1245620", BlueStarLinkAction.InstanceOrExploreGame, 1245620u)]
    [InlineData("\"bluestar://explore/730\"", BlueStarLinkAction.ExploreGame, 730u)]
    public void TryParse_ValidLinks_ReturnExpectedTarget(string raw, BlueStarLinkAction expectedAction, uint expectedAppId)
    {
        BlueStarUriParser.IsBlueStarUri(raw).Should().BeTrue();
        var parsed = BlueStarUriParser.TryParse(raw);
        parsed.Should().NotBeNull();
        parsed!.Action.Should().Be(expectedAction);
        parsed.AppId.Should().Be(expectedAppId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/explore/730")]
    [InlineData("nxm://skyrim/mods/1/files/2?key=abc&expires=123")]
    [InlineData("bluestar://explore/0")]
    [InlineData("bluestar://explore/-5")]
    [InlineData("bluestar://explore/abc")]
    [InlineData("bluestar://explore/")]
    [InlineData("bluestar://unknown/730")]
    public void TryParse_InvalidLinks_ReturnNull(string raw)
    {
        BlueStarUriParser.TryParse(raw).Should().BeNull();
    }
}
