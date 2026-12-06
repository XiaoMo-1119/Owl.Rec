using System.Text;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftAndValorantIntegrationTests
{
    [Fact]
    public void TftEventParser_ParsesLiveClientStartEndAndLogEvents()
    {
        var parser = new TftEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T00:00:00Z");

        var startJson = """
            {
              "activePlayer": { "riotId": "Kaice#TW1" },
              "gameData": { "gameMode": "TFT", "gameTime": 12.5 },
              "events": { "Events": [ { "EventID": 1, "EventName": "GameStart", "EventTime": 0.0 } ] }
            }
            """;

        var frameStart = parser.ParseLiveClientJson(startJson, t0);
        Assert.NotNull(frameStart);
        Assert.Equal("Kaice#TW1", frameStart!.PlayerName);
        Assert.NotNull(frameStart.MatchStarted);
        Assert.Equal("tft", frameStart.MatchStarted!.GameId);

        var stage = parser.ParseLogLine("Stage 2-1 planning phase started", t0.AddSeconds(45));
        Assert.Equal(TimelineEventType.Objective, stage?.EventType);
        Assert.Equal("Stage 2-1", stage?.Label);

        var augment = parser.ParseLogLine("Player chose Augment Prismatic", t0.AddSeconds(50));
        Assert.Equal(TimelineEventType.Objective, augment?.EventType);
        Assert.Equal("增幅裝置", augment?.Label);

        var twoStar = parser.ParseLogLine("Upgraded unit to 2-star", t0.AddSeconds(180));
        Assert.Equal(TimelineEventType.Multikill, twoStar?.EventType);
        Assert.Equal("二星升級", twoStar?.Label);

        var twoStarZh = parser.ParseLogLine("英雄已合成兩星", t0.AddSeconds(190));
        Assert.Equal(TimelineEventType.Multikill, twoStarZh?.EventType);
        Assert.Equal("二星升級", twoStarZh?.Label);

        var threeStar = parser.ParseLogLine("Upgraded unit to 3-star", t0.AddSeconds(300));
        Assert.Equal(TimelineEventType.Multikill, threeStar?.EventType);
        Assert.Equal("三星升級", threeStar?.Label);

        var roundWin = parser.ParseLogLine("Round Won against opponent", t0.AddSeconds(320));
        Assert.Equal(TimelineEventType.Kill, roundWin?.EventType);

        var roundLoss = parser.ParseLogLine("Lost the round", t0.AddSeconds(360));
        Assert.Equal(TimelineEventType.Death, roundLoss?.EventType);

        var topFour = parser.ParseLogLine("Final placement: 2", t0.AddSeconds(1800));
        Assert.Equal(TimelineEventType.MissionEnd, topFour?.EventType);
        Assert.Equal("Win", topFour?.MetadataSnapshot?.Result);

        var bottomFour = parser.ParseLogLine("Final rank: 6", t0.AddSeconds(1820));
        Assert.Equal("Lose", bottomFour?.MetadataSnapshot?.Result);

        var endJson = """
            {
              "gameData": { "gameMode": "TFT", "gameTime": 1825.0 },
              "events": { "Events": [ { "EventID": 2, "EventName": "GameEnd", "EventTime": 1825.0, "Result": "Win" } ] }
            }
            """;
        var frameEnd = parser.ParseLiveClientJson(endJson, t0.AddSeconds(1825));
        Assert.NotNull(frameEnd?.MatchEnded);
        Assert.Equal("Win", frameEnd!.MatchEnded!.Metadata?.Result);
    }

    [Fact]
    public void ValorantEventParser_ParsesLockfilePresenceRoundsOvertimeAndMatchEnd()
    {
        Assert.True(ValorantEventParser.TryParseLockfileContent("Riot Client:1234:54321:secretpass:https", out var port, out var pass, out var proto));
        Assert.Equal("54321", port);
        Assert.Equal("secretpass", pass);
        Assert.Equal("https", proto);
        Assert.False(ValorantEventParser.TryParseLockfileContent("invalid", out _, out _, out _));

        var parser = new ValorantEventParser();
        var puuid = "self-puuid-1";
        var t0 = DateTimeOffset.Parse("2026-12-06T01:00:00Z");

        string BuildPresencePayload(string state, string map, string queue, int ally, int enemy)
        {
            var inner = $$"""
                {
                  "matchPresenceData": {
                    "sessionLoopState": "{{state}}",
                    "matchMap": "{{map}}",
                    "queueId": "{{queue}}"
                  },
                  "partyPresenceData": {
                    "partyOwnerMatchScoreAllyTeam": {{ally}},
                    "partyOwnerMatchScoreEnemyTeam": {{enemy}}
                  }
                }
                """;
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(inner));
            return $$"""
                {
                  "presences": [
                    { "product": "valorant", "puuid": "{{puuid}}", "private": "{{b64}}" }
                  ]
                }
                """;
        }

        // Menus before match -> idle
        var menus = parser.ParsePresencesJson(BuildPresencePayload("MENUS", "", "competitive", 0, 0), puuid, t0);
        Assert.NotNull(menus);
        Assert.Null(menus!.MatchStarted);
        Assert.Null(menus.MatchEnded);

        // Enter INGAME on Triad (Haven) 0-0 -> MatchStarted
        var start = parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 0, 0), puuid, t0.AddSeconds(5));
        Assert.NotNull(start?.MatchStarted);
        Assert.Equal("Haven", start!.MatchStarted!.Metadata?.MissionName);

        // Win a round (1-0)
        var r1 = parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 1, 0), puuid, t0.AddSeconds(95));
        Assert.Contains(r1!.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "回合勝利 (1-0)");

        // Reach Overtime (12-12)
        var ot = parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 12, 12), puuid, t0.AddSeconds(900));
        Assert.Contains(ot!.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label.Contains("延長賽"));

        // Win final round (14-12) and return to MENUS -> Victory
        parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 14, 12), puuid, t0.AddSeconds(1020));
        var end = parser.ParsePresencesJson(BuildPresencePayload("MENUS", "", "competitive", 14, 12), puuid, t0.AddSeconds(1030));
        Assert.NotNull(end?.MatchEnded);
        Assert.Equal("Win", end!.MatchEnded!.Metadata?.Result);
        Assert.Contains("Haven", end.MatchEnded.TitleHint);

        // Passive ShooterGame.log fallback
        var logMap = parser.ParseShooterLogLine("LogLoad: LoadMap: /Game/Maps/Infinity/Infinity", t0.AddSeconds(2000));
        Assert.NotNull(logMap);
        Assert.Equal(TimelineEventType.MissionStart, logMap!.EventType);
        Assert.Equal("Abyss", logMap.Label);
    }
}
