using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class LeagueEventParserTests
{
    private const string SampleFixture = """
    {
      "activePlayer": {
        "riotId": "Kaice#TW2",
        "riotIdGameName": "Kaice",
        "summonerName": "Kaice#TW2"
      },
      "allPlayers": [
        {
          "championName": "吉茵珂絲",
          "rawChampionName": "game_character_displayname_Jinx",
          "riotId": "Kaice#TW2",
          "riotIdGameName": "Kaice",
          "scores": { "kills": 7, "deaths": 1, "assists": 4 }
        },
        {
          "championName": "拉克絲",
          "rawChampionName": "game_character_displayname_Lux",
          "riotId": "Enemy#TW2",
          "riotIdGameName": "Enemy",
          "scores": { "kills": 1, "deaths": 7, "assists": 2 }
        }
      ],
      "gameData": { "gameMode": "CLASSIC", "gameTime": 1245.5 },
      "events": {
        "Events": [
          { "EventID": 0, "EventName": "GameStart", "EventTime": 0.1 },
          { "EventID": 1, "EventName": "ChampionKill", "EventTime": 812.4, "KillerName": "Kaice", "VictimName": "Enemy", "Assisters": [] },
          { "EventID": 2, "EventName": "Multikill", "EventTime": 815.0, "KillerName": "Kaice", "KillStreak": 3 },
          { "EventID": 3, "EventName": "BaronKill", "EventTime": 1102.0, "KillerName": "Kaice", "Stolen": "True" },
          { "EventID": 4, "EventName": "ChampionKill", "EventTime": 1150.2, "KillerName": "Enemy", "VictimName": "Kaice", "Assisters": [] },
          { "EventID": 5, "EventName": "GameEnd", "EventTime": 1245.5, "Result": "Win" }
        ]
      }
    }
    """;

    [Fact]
    public void ParsesChampionIdGameTimeEventsAndDeduplicates()
    {
        var parser = new LeagueEventParser();
        var now = DateTimeOffset.UtcNow;

        var frame1 = parser.ParseAllGameData(SampleFixture, now);
        Assert.True(frame1.MatchActive);
        Assert.True(frame1.GameEnded);
        Assert.Equal("Win", frame1.GameEndResult);
        Assert.Equal("吉茵珂絲", frame1.Metadata.ChampionName);
        Assert.Equal("Jinx", frame1.Metadata.ChampionId);
        Assert.Equal(1245.5, frame1.Metadata.MatchDurationSeconds);
        Assert.Equal(7, frame1.Metadata.Kills);
        Assert.Equal(4, frame1.NewEvents.Count);
        Assert.Equal(TimelineEventType.Kill, frame1.NewEvents[0].EventType);
        Assert.Equal(812.4, frame1.NewEvents[0].GameTimeSeconds);
        Assert.Equal(TimelineEventType.Multikill, frame1.NewEvents[1].EventType);
        Assert.Equal("三殺", frame1.NewEvents[1].Label);
        Assert.Equal("搶下巴龍", frame1.NewEvents[2].Label);
        Assert.Equal(1102.0, frame1.NewEvents[2].GameTimeSeconds);
        Assert.Equal(TimelineEventType.Death, frame1.NewEvents[3].EventType);

        // Second poll with same fixture yields zero duplicate events
        var frame2 = parser.ParseAllGameData(SampleFixture, now.AddSeconds(1));
        Assert.Empty(frame2.NewEvents);
    }
}
