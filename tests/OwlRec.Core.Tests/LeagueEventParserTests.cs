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
        Assert.Equal(5, frame1.NewEvents.Count);
        Assert.Equal(TimelineEventType.Kill, frame1.NewEvents[0].EventType);
        Assert.Equal(812.4, frame1.NewEvents[0].GameTimeSeconds);
        Assert.Equal(now.AddSeconds(-433.1), frame1.NewEvents[0].TimestampUtc, TimeSpan.FromMilliseconds(1));
        Assert.Equal(TimelineEventType.Multikill, frame1.NewEvents[1].EventType);
        Assert.Equal("三殺", frame1.NewEvents[1].Label);
        Assert.Equal("搶下巴龍", frame1.NewEvents[2].Label);
        Assert.Equal(1102.0, frame1.NewEvents[2].GameTimeSeconds);
        Assert.Equal(TimelineEventType.Death, frame1.NewEvents[3].EventType);

        var victory = Assert.Single(frame1.NewEvents, ev => ev.EventType == TimelineEventType.Victory);
        Assert.Equal(1245.5, victory.GameTimeSeconds);
        Assert.Equal(now, victory.TimestampUtc);

        // Second poll with same fixture yields zero duplicate events
        var frame2 = parser.ParseAllGameData(SampleFixture, now.AddSeconds(1));
        Assert.Empty(frame2.NewEvents);
    }

    [Theory]
    [InlineData("Lose")]
    [InlineData("")]
    [InlineData("Unknown")]
    public void OtherResultsEndMatchWithoutVictory(string result)
    {
        var frame = new LeagueEventParser().ParseAllGameData(
            SampleFixture.Replace("Win", result, StringComparison.Ordinal), DateTimeOffset.UtcNow);
        Assert.True(frame.GameEnded);
        Assert.DoesNotContain(frame.NewEvents, ev => ev.EventType == TimelineEventType.Victory);
    }

    [Fact]
    public async Task MonitoringStopsAfterTheFinalSnapshotWithoutReplayingItsEvents()
    {
        var handler = new SnapshotHandler(SampleFixture);
        await using var integration = new LeagueOfLegendsIntegration(new HttpClient(handler));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var starts = 0;
        var ends = 0;
        var events = new List<DetectedGameEvent>();
        integration.MatchStarted += _ => starts++;
        integration.MatchEnded += _ => ends++;
        integration.GameEventDetected += events.Add;

        await integration.PollLoopAsync(0, null, timeout.Token);
        await integration.StopMonitoringAsync();

        Assert.Equal(1, handler.Requests);
        Assert.Equal(1, starts);
        Assert.Equal(1, ends);
        Assert.Equal(5, events.Count);
        Assert.All(events, ev => Assert.True(ev.SuppressNotification));
    }

    [Fact]
    public async Task MonitoringKeepsFreshEventsFromTheLastPollOfALiveMatch()
    {
        const string live = """
            {
              "gameData": { "gameMode": "CLASSIC", "gameTime": 1244.5 },
              "events": { "Events": [{ "EventID": 0, "EventName": "GameStart", "EventTime": 0.1 }] }
            }
            """;
        var end = SampleFixture.Replace("1150.2", "1245.0", StringComparison.Ordinal);
        var handler = new SnapshotHandler(live, end);
        await using var integration = new LeagueOfLegendsIntegration(new HttpClient(handler));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = new List<DetectedGameEvent>();
        integration.GameEventDetected += events.Add;

        await integration.PollLoopAsync(0, null, timeout.Token);

        Assert.Equal(2, handler.Requests);
        Assert.False(Assert.Single(events, ev => ev.EventType == TimelineEventType.Death).SuppressNotification);
    }

    private sealed class SnapshotHandler(params string[] frames) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var frame = frames[Math.Min(Requests++, frames.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(frame)
            });
        }
    }

    [Theory]
    [InlineData("Turret_TChaos_L1_P0_1017949901_0", "溫泉防禦塔")]
    [InlineData("Turret_OrderTurretShrine_A", "溫泉防禦塔")]
    [InlineData("Turret_T1_C_01_A", "防禦塔")]
    [InlineData("Minion_T100L1S12N0001", "小兵")]
    [InlineData("SRU_Baron12.1.1", "巴龍")]
    [InlineData("SRU_Dragon_Fire6.1.1", "飛龍")]
    [InlineData("SRU_RiftHerald1.1.1", "預示者")]
    [InlineData("SRU_Razorbeak3.1.1", "野怪")]
    [InlineData("Barracks_T1_R1", "兵營")]
    [InlineData("Enemy", "Enemy")]
    [InlineData("Player_99", "Player_99")]
    [InlineData("ChaosTurretMain", "ChaosTurretMain")]
    [InlineData("InhibitorFan", "InhibitorFan")]
    public void FormatEntityName_TranslatesInternalRiotIdsCleanly(string raw, string expected)
    {
        Assert.Equal(expected, LeagueEventParser.FormatEntityName(raw));
    }

    [Fact]
    public void ParsesNonChampionKillerAsFriendlyDeathLabel()
    {
        var json = """
        {
          "activePlayer": { "riotIdGameName": "Kaice" },
          "allPlayers": [],
          "gameData": { "gameMode": "CLASSIC", "gameTime": 21.0 },
          "events": {
            "Events": [
              { "EventID": 10, "EventName": "ChampionKill", "EventTime": 21.0, "KillerName": "Turret_TChaos_L1_P0_1017949901_0", "VictimName": "Kaice", "Assisters": [] }
            ]
          }
        }
        """;

        var parser = new LeagueEventParser();
        var frame = parser.ParseAllGameData(json, DateTimeOffset.UtcNow);
        var ev = Assert.Single(frame.NewEvents);
        Assert.Equal(TimelineEventType.Death, ev.EventType);
        Assert.Equal("陣亡 (溫泉防禦塔)", ev.Label);
    }
}
