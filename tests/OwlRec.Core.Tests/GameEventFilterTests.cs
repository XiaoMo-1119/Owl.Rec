using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class GameEventFilterTests
{
    [Theory]
    [InlineData("lol", false, true, false)]
    [InlineData("LOL", true, false, true)]
    [InlineData("tft", false, true, true)]
    [InlineData("cs2", true, false, false)]
    public void LeagueMultikillsFollowKillsWhileOtherGamesKeepTheirOwnSwitch(
        string game, bool kills, bool multikills, bool expected)
    {
        var profile = new GameProfile
        {
            GameId = game,
            EventFilter = new GameEventFilter { RecordKills = kills, RecordMultikills = multikills, RecordObjectives = false }
        };

        Assert.Equal(kills, profile.IsEventEnabled(TimelineEventType.Kill));
        Assert.Equal(expected, profile.IsEventEnabled(TimelineEventType.Multikill));
        Assert.False(profile.IsEventEnabled(TimelineEventType.Objective));
    }
}
