using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class GameEventFilterTests
{
    [Fact]
    public void VictoryIsEnabledForOldSettingsAndIndependentOfMonsters()
    {
        var filter = System.Text.Json.JsonSerializer.Deserialize<GameEventFilter>("{}")!;
        filter.RecordObjectives = false;
        Assert.True(filter.IsEnabled(TimelineEventType.Victory));
        filter.RecordVictory = false;
        filter.RecordObjectives = true;
        Assert.False(filter.IsEnabled(TimelineEventType.Victory));
        Assert.True(filter.IsEnabled(TimelineEventType.Objective));
    }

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
