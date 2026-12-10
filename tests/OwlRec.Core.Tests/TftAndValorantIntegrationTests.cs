using System.Globalization;
using System.Text;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftAndValorantIntegrationTests
{
    private const string StandaloneEntered = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    private const string StandaloneLeft = "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?listen";
    private const long StandaloneGameId = 4_535_342_565;

    private static string StandaloneTeamBuilder(long gameId = StandaloneGameId) =>
        $$"""
        RGIOPRms: Received RMS message ID '' for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '{"gameId":{{gameId}},"queueId":1100,"phaseName":"CHAMPION_SELECT","championSelectState":{"localPlayerCellId":0,"isSpectating":false,"cells":{"alliedTeam":[{"cellId":3,"puuid":"other-player"},{"cellId":0,"puuid":"local-player"}],"enemyTeam":[]} } }'
        """;

    private static string StandaloneStats(int rank, int health, long gameId = StandaloneGameId,
        int queueId = 1100, int partnerGroup = 0, int otherHealth = 45) =>
        $$"""
        {"gameId":{{gameId}},"queueId":{{queueId}},"statsBlock":{"players":[
            {"PUUID":"other-player","health":{{otherHealth}},"ffaStanding":{{(rank == 1 ? 2 : 1)}}},
            {"PUUID":"local-player","health":{{health}},"ffaStanding":{{rank}},"partnerGroupId":{{partnerGroup}}}
        ]} }
        """;

    [Theory]
    [InlineData(5, 0, "Lose")]
    [InlineData(6, -1, "Lose")]
    [InlineData(7, -3, "Lose")]
    [InlineData(8, -10, "Lose")]
    [InlineData(4, -5, "Win")]
    public async Task StandaloneTft_SavesWhenTheLocalPlayerIsEliminatedBeforeLeaving(int rank, int health, string result)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var starts = new List<MatchInfo>();
        var events = new List<DetectedGameEvent>();
        var ends = new List<MatchResultInfo>();
        integration.MatchStarted += starts.Add;
        integration.GameEventDetected += events.Add;
        integration.MatchEnded += ends.Add;
        var now = DateTimeOffset.Parse("2026-12-07T17:00:00Z");

        integration.ProcessStandaloneLogLine(StandaloneTeamBuilder(), now.AddSeconds(-1));
        integration.ProcessStandaloneLogLine(StandaloneEntered, now);

        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health, gameId: StandaloneGameId - 1), now.AddMinutes(1));
        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health, queueId: 1090), now.AddMinutes(2));
        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health), now.AddSeconds(-1));
        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, 20, otherHealth: -7), now.AddMinutes(3));
        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health, partnerGroup: 1), now.AddMinutes(4));
        integration.ProcessStandaloneStatsSnapshot("{\"gameId\":", now.AddMinutes(5));
        Assert.Empty(ends);

        var eliminatedAt = now.AddMinutes(12);
        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health), eliminatedAt);
        var end = Assert.Single(ends);
        Assert.Equal(result, end.Metadata?.Result);
        Assert.Equal("聯盟戰棋 對局", end.TitleHint);
        Assert.Equal(eliminatedAt, end.TimestampUtc);
        Assert.Equal(TimelineEventType.MissionEnd, Assert.Single(events).EventType);

        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(rank, health), eliminatedAt.AddSeconds(2));
        integration.ProcessStandaloneLogLine(StandaloneEntered, eliminatedAt.AddSeconds(3)); // Reconnect or enter spectator view.
        Assert.Single(starts);
        integration.ProcessStandaloneLogLine(StandaloneLeft, eliminatedAt.AddMinutes(1));
        Assert.Single(ends);

        integration.ProcessStandaloneLogLine(StandaloneTeamBuilder(StandaloneGameId + 1), now.AddMinutes(14));
        integration.ProcessStandaloneLogLine(StandaloneEntered, now.AddMinutes(15));
        Assert.Equal(2, starts.Count);
        Assert.Null(integration.LastMatchResult);
    }

    [Fact]
    public async Task StandaloneTft_FirstPlaceRequiresAllOpponentsToBeEliminated()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var ends = new List<MatchResultInfo>();
        integration.MatchEnded += ends.Add;
        var now = DateTimeOffset.UtcNow;
        integration.ProcessStandaloneLogLine(StandaloneTeamBuilder(), now);
        integration.ProcessStandaloneLogLine(StandaloneEntered, now);

        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(1, 28), now.AddMinutes(10));
        Assert.Empty(ends);

        integration.ProcessStandaloneStatsSnapshot(StandaloneStats(1, 28, otherHealth: -6), now.AddMinutes(25));
        Assert.Equal("Win", Assert.Single(ends).Metadata?.Result);
    }

    [Theory]
    [InlineData("YOU WERE ELIMINATED · 8TH PLACE", "第 8 名")]
    [InlineData("第七名\n繼續觀戰", "第 7 名")]
    [InlineData("你已被淘汰", "對局結束")]
    public void TftHud_OnlyPersonalMatchResultsEndStandaloneRecording(string hudText, string expected)
    {
        var parser = new TftEventParser();
        var now = DateTimeOffset.UtcNow;
        const int banner = TftEventParser.RegionCenterBanner;
        Assert.DoesNotContain(parser.ParseHudRegion(banner, "DEFEAT · ROUND LOSS", now, requireMatchResultContext: true),
            ev => ev.EventType == TimelineEventType.MissionEnd);
        Assert.Empty(parser.ParseHudRegion(banner, "4TH · another player", now, requireMatchResultContext: true));
        var result = Assert.Single(parser.ParseHudRegion(banner, hudText, now, requireMatchResultContext: true));
        Assert.Equal(TimelineEventType.MissionEnd, result.EventType);
        Assert.Equal(expected, result.Label);
    }

    [Fact]
    public async Task StandaloneTft_FinalizesTwoMatchesWhenReturningToTheSameClient()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var starts = new List<MatchInfo>();
        var ends = new List<MatchResultInfo>();
        integration.MatchStarted += starts.Add;
        integration.MatchEnded += ends.Add;
        var now = DateTimeOffset.Parse("2026-12-07T17:00:03Z");

        integration.ProcessStandaloneLogLine("LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?listen", now);
        Assert.Empty(starts);
        Assert.Empty(ends);

        const string entered = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
        integration.ProcessStandaloneLogLine($"[2026.12.07-17.00.00:000][437]{entered}", now);
        integration.ProcessStandaloneLogLine(entered, now.AddMinutes(2));
        Assert.Equal(3, Assert.Single(starts).GameTimeSeconds);

        integration.ProcessStandaloneLogLine("TFT: [Client] TFTLobbySubsystem_123: Successfully left game", now.AddMinutes(15));
        integration.ProcessStandaloneLogLine("LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?listen", now.AddMinutes(15));
        Assert.Equal(903, Assert.Single(ends).GameTimeSeconds);

        integration.ProcessStandaloneLogLine(entered, now.AddMinutes(17));
        Assert.Equal(2, starts.Count);
        integration.ProcessStandaloneLogLine("TFT: Error: [Client] TFTLobbySubsystem_123: Failed to leave in-progress game", now.AddMinutes(36));
        Assert.Single(ends);
        integration.ProcessStandaloneLogLine("LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?listen", now.AddMinutes(36));
        Assert.Equal(2, ends.Count);
        Assert.Equal(1140, ends[1].GameTimeSeconds);
        Assert.Same(ends[1], integration.LastMatchResult);

        await integration.StopMonitoringAsync();
        Assert.Equal(2, ends.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneTft_RestoresOnlyTheCurrentMatchFromAnExistingLog(bool inMatch)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var starts = new List<MatchInfo>();
        var ends = new List<MatchResultInfo>();
        integration.MatchStarted += starts.Add;
        integration.MatchEnded += ends.Add;

        var tail = new RiotLogTail(Environment.ProcessId);
        var file = Path.GetTempFileName();
        const string enter = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
        const string leave = "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?listen";
        string WithTime(double offset, string message) =>
            $"[{tail.ProcessStartUtc.AddSeconds(offset).ToString("yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture)}][  0]{message}";

        try
        {
            var history = new List<string> { WithTime(-60, enter), WithTime(-1, enter), WithTime(-0.5, leave) };
            if (inMatch)
            {
                history.Add(WithTime(-0.25, StandaloneTeamBuilder()));
                history.Add(WithTime(0, enter));
            }
            await File.WriteAllLinesAsync(file, history);
            File.SetCreationTimeUtc(file, tail.ProcessStartUtc.UtcDateTime.AddDays(-1));

            await integration.RestoreStandaloneMatchAsync(new FileInfo(file), tail, CancellationToken.None);

            Assert.Equal(inMatch ? 1 : 0, starts.Count);
            Assert.Empty(ends);
            if (inMatch)
            {
                integration.ProcessStandaloneStatsSnapshot(StandaloneStats(8, -4), DateTimeOffset.UtcNow);
                Assert.Equal("Lose", Assert.Single(ends).Metadata?.Result);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Tft_IgnoresStaleLiveSnapshotsAfterLocalPlacementAndStartsNextMatch()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var starts = new List<MatchInfo>();
        var ends = new List<MatchResultInfo>();
        integration.MatchStarted += starts.Add;
        integration.MatchEnded += ends.Add;
        var now = DateTimeOffset.Parse("2026-12-07T17:00:00Z");

        integration.ProcessLiveClientSnapshot("""{"gameData":{"gameMode":"TFT","gameTime":900}}""", now);
        integration.ProcessLogLine("Final placement: 8", now.AddSeconds(1));
        integration.ProcessLiveClientSnapshot("""{"gameData":{"gameMode":"TFT","gameTime":902}}""", now.AddSeconds(2));
        Assert.Single(starts);
        Assert.Equal("Lose", Assert.Single(ends).Metadata?.Result);

        integration.ProcessLiveClientSnapshot("""{"gameData":{"gameMode":"TFT","gameTime":2}}""", now.AddMinutes(1));
        Assert.Equal(2, starts.Count);
        Assert.Single(ends);
        Assert.Null(integration.LastMatchResult);
    }

    [Fact]
    public async Task Tft_CombinesCarouselBannerAndStageIntoOneMarkerAcrossSources()
    {
        await using var integration = new TeamfightTacticsIntegration();
        var markers = new List<DetectedGameEvent>();
        integration.GameEventDetected += markers.Add;
        var now = DateTimeOffset.Parse("2026-12-07T17:00:00Z");

        integration.ProcessLogLine("Carousel", now);
        integration.ProcessLogLine("Stage 2-4", now.AddSeconds(1));
        integration.ProcessLogLine("Round 2-4", now.AddSeconds(2));
        integration.ProcessLogLine("Carousel", now.AddSeconds(3));
        await integration.StopMonitoringAsync();

        Assert.Equal("選秀 (Stage 2-4)", Assert.Single(markers).Label);
    }

    [Theory]
    [InlineData("2-1")]
    [InlineData("3-2")]
    [InlineData("4-2")]
    public async Task Tft_CombinesAugmentBannerAndStageIntoOneMarker(string stage)
    {
        var now = DateTimeOffset.Parse("2026-12-07T17:00:00Z");
        var parser = new TftEventParser();
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, stage, now, elapsedSeconds: 500));
        var ocrMarkers = parser.ParseHudRegion(TftEventParser.RegionStage, stage, now.AddSeconds(1), elapsedSeconds: 501);
        Assert.Equal($"增幅裝置 (Stage {stage})", Assert.Single(ocrMarkers).Label);
        Assert.Empty(parser.ParseHudText("選擇增幅裝置", now.AddSeconds(40)));
        Assert.Null(parser.ParseLogLine($"Stage {stage}", now.AddSeconds(41)));

        await using var integration = new TeamfightTacticsIntegration();
        var markers = new List<DetectedGameEvent>();
        integration.GameEventDetected += markers.Add;
        integration.ProcessLogLine("Augment", now);
        integration.ProcessLogLine($"Stage {stage}", now.AddSeconds(1));
        integration.ProcessLogLine($"Round {stage}", now.AddSeconds(2));
        integration.ProcessLogLine("Augment", now.AddSeconds(3));
        await integration.StopMonitoringAsync();

        Assert.Equal($"增幅裝置 (Stage {stage})", Assert.Single(markers).Label);
    }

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
        Assert.Equal("增幅裝置 (Stage 2-1)", stage?.Label);

        var augment = parser.ParseLogLine("Player chose Augment Prismatic", t0.AddSeconds(50));
        Assert.Equal(TimelineEventType.Objective, augment?.EventType);
        Assert.Equal("增幅裝置", augment?.Label);

        var twoStar = parser.ParseLogLine("Kaice#TW1 upgraded unit to 2-star", t0.AddSeconds(180));
        Assert.Equal(TimelineEventType.Multikill, twoStar?.EventType);
        Assert.Equal("二星升級", twoStar?.Label);

        var twoStarZh = parser.ParseLogLine("Kaice#TW1 已合成兩星英雄", t0.AddSeconds(190));
        Assert.Equal(TimelineEventType.Multikill, twoStarZh?.EventType);
        Assert.Equal("二星升級", twoStarZh?.Label);

        var threeStar = parser.ParseLogLine("Kaice#TW1 upgraded unit to 3-star", t0.AddSeconds(300));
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
    public void TftEventParser_ValidatesMonotonicStagesEmitsCarouselLevelUpAndRoundOutcome()
    {
        var parser = new TftEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T00:00:00Z");

        // False Stage 4-6 at match start (00:00) must be rejected even if repeated twice
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, "4-6", t0, elapsedSeconds: 0));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, "4-6", t0.AddSeconds(1), elapsedSeconds: 1));

        // The confirmed opening round gets one combined objective marker.
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, "1-1", t0.AddSeconds(2), elapsedSeconds: 2));
        var s11 = parser.ParseHudRegion(TftEventParser.RegionStage, "1-1", t0.AddSeconds(3), elapsedSeconds: 3);
        Assert.Equal("選秀 (Stage 1-1)", Assert.Single(s11).Label);

        // Live Client API: initial Lv.3 + 100 HP baseline, then Level Up to Lv.4
        var lv3Json = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "level": 3, "championStats": { "currentHealth": 100.0 } },
              "gameData": { "gameMode": "TFT", "gameTime": 25.0 },
              "events": { "Events": [ { "EventID": 1, "EventName": "GameStart", "EventTime": 0.0 } ] }
            }
            """;
        var frameLv3 = parser.ParseLiveClientJson(lv3Json, t0.AddSeconds(25));
        Assert.NotNull(frameLv3);
        Assert.Empty(frameLv3!.Events ?? []);

        var lv4Json = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "level": 4, "championStats": { "currentHealth": 100.0 } },
              "gameData": { "gameMode": "TFT", "gameTime": 115.0 }
            }
            """;
        var frameLv4 = parser.ParseLiveClientJson(lv4Json, t0.AddSeconds(115));
        Assert.Contains(frameLv4!.Events!, e => e.EventType == TimelineEventType.Assist && e.Label == "升級 (Lv.4)");

        // Advance Stage 1-1 -> 1-3 -> 2-1 -> 2-2 -> 2-3 -> 2-4 cleanly with 2-frame confirmation
        parser.ParseHudRegion(TftEventParser.RegionStage, "1-3", t0.AddSeconds(65), elapsedSeconds: 65);
        Assert.Contains(parser.ParseHudRegion(TftEventParser.RegionStage, "1-3", t0.AddSeconds(66), elapsedSeconds: 66),
            e => e.Label == "Stage 1-3");

        parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(130), elapsedSeconds: 130);
        Assert.Contains(parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(131), elapsedSeconds: 131),
            e => e.Label == "增幅裝置 (Stage 2-1)");

        // Survive Stage 2-1 with 100 HP -> transitioning to 2-2 emits Round Win!
        parser.ParseHudRegion(TftEventParser.RegionStage, "2-2", t0.AddSeconds(185), elapsedSeconds: 185);
        var s22 = parser.ParseHudRegion(TftEventParser.RegionStage, "2-2", t0.AddSeconds(186), elapsedSeconds: 186);
        Assert.Contains(s22, e => e.EventType == TimelineEventType.Kill && e.Label == "回合勝利");
        Assert.Contains(s22, e => e.EventType == TimelineEventType.Objective && e.Label == "Stage 2-2");

        // HP drops in Stage 2-2 -> Round Loss!
        var hpDropJson = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "level": 4, "championStats": { "currentHealth": 92.0 } },
              "gameData": { "gameMode": "TFT", "gameTime": 225.0 }
            }
            """;
        var frameLoss = parser.ParseLiveClientJson(hpDropJson, t0.AddSeconds(225));
        Assert.Contains(frameLoss!.Events!, e => e.EventType == TimelineEventType.Death && e.Label == "回合失利 (-8 HP)");

        // Advance 2-2 -> 2-3 -> 2-4 (Stage 2-4 emits Carousel)
        parser.ParseHudRegion(TftEventParser.RegionStage, "2-3", t0.AddSeconds(240), elapsedSeconds: 240);
        var s23 = parser.ParseHudRegion(TftEventParser.RegionStage, "2-3", t0.AddSeconds(241), elapsedSeconds: 241);
        Assert.DoesNotContain(s23, e => e.Label == "回合勝利");

        parser.ParseHudRegion(TftEventParser.RegionStage, "2-4", t0.AddSeconds(300), elapsedSeconds: 300);
        var s24 = parser.ParseHudRegion(TftEventParser.RegionStage, "2-4", t0.AddSeconds(301), elapsedSeconds: 301);
        Assert.Contains(s24, e => e.EventType == TimelineEventType.Objective && e.Label == "選秀 (Stage 2-4)");
        Assert.DoesNotContain(s24, e => e.Label == "Stage 2-4");
        Assert.Null(parser.ParseLogLine("Stage 2-4", t0.AddSeconds(302)));

        // Backwards stage jump 2-4 -> 2-1 must be rejected!
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(310), elapsedSeconds: 310));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(311), elapsedSeconds: 311));

        // Bottom-left HUD Level Up (Lv. 5) with 2-frame confirmation + feed 2★/3★ detection
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionLevelHud, "Lv. 5", t0.AddSeconds(320)));
        var hudLv5 = parser.ParseHudRegion(TftEventParser.RegionLevelHud, "Lv. 5", t0.AddSeconds(321));
        Assert.Contains(hudLv5, e => e.EventType == TimelineEventType.Assist && e.Label == "升級 (Lv.5)");

        var star2 = parser.ParseHudRegion(TftEventParser.RegionRightFeed, "Kaice#TW1 已將 吉茵珂絲 升至 2星", t0.AddSeconds(330));
        Assert.Contains(star2, e => e.EventType == TimelineEventType.Multikill && e.Label == "二星升級 · 吉茵珂絲");

        var star3 = parser.ParseHudRegion(TftEventParser.RegionChatFeed, "Kaice#TW1 合成 3★ 英雄！", t0.AddSeconds(345));
        Assert.Contains(star3, e => e.EventType == TimelineEventType.Multikill && e.Label == "三星升級");
    }

    [Fact]
    public void TftStarUpgradesRequireTheLocalPlayerOnTheSameLine()
    {
        var extras = new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras();
        var parser = new TftEventParser(() => extras);
        var time = DateTimeOffset.UtcNow;
        const string snapshot = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "riotIdGameName": "Kaice" },
              "allPlayers": [ { "riotId": "Kaice#TW1" }, { "riotId": "OtherKaice#TW2" } ],
              "gameData": { "gameMode": "TFT", "gameTime": 180 }
            }
            """;
        parser.ParseLiveClientJson(snapshot, time);

        Assert.Null(parser.ParseLogLine("000180.000| ALWAYS| OtherKaice#TW2 upgraded unit to 3-star", time));
        Assert.Null(parser.ParseLogLine("Kaice#TW2 upgraded unit to 3-star", time));
        Assert.Null(parser.ParseLogLine("upgraded unit to 2-star", time));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionRightFeed, "Kaice\nOtherKaice 已合成三星英雄", time));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionChatFeed, "OtherKaice: Kaice 已合成三星英雄", time));
        Assert.Empty(parser.ParseHudText("Kaice 已將 吉茵珂絲 升至 ★★★★", time));
        Assert.Empty(parser.ParseHudText("Kaice 已合成 1星 英雄  OtherKaice 已合成 3星 英雄", time));
        Assert.Empty(parser.ParseHudText("Kaice 已將 Jinx OtherKaice 已合成三星英雄", time));

        var events = parser.ParseHudRegion(TftEventParser.RegionRightFeed,
            "OtherKaice 已合成三星英雄\nKaice 已將 Jinx 升至 2星", time);
        var detected = Assert.Single(events);
        Assert.Equal("二星升級 · Jinx", detected.Label);
        Assert.Equal(new TftOwnedUpgradeObservation("Jinx", 2, "ownedHudFeed"), detected.TftOwnedUpgrade);
        Assert.Null(parser.ParseLogLine("Kaice#TW1 upgraded Jinx to 2-star", time.AddSeconds(1)));
        var ownLog = parser.ParseLogLine("Kaice#TW1 upgraded Lux to 2-star", time.AddSeconds(1));
        Assert.Equal("二星升級 · Lux", ownLog?.Label);
        Assert.Equal(new TftOwnedUpgradeObservation("Lux", 2, "ownedLog"), ownLog?.TftOwnedUpgrade);
        var chat = parser.ParseHudRegion(TftEventParser.RegionChatFeed, "Kaice#TW1 upgraded Garen to 2-star", time.AddSeconds(1));
        Assert.Null(Assert.Single(chat).TftOwnedUpgrade);
        var g = Assert.Single(parser.ParseHudRegion(TftEventParser.RegionRightFeed,
            "Kaice#TW1 upgraded Garen to 2-star", time.AddSeconds(2)));
        Assert.Equal(new TftOwnedUpgradeObservation("Garen", 2, "ownedHudFeed"), g.TftOwnedUpgrade);
        Assert.True(g.SuppressNotification);
        var three = parser.ParseLogLine("Kaice#TW1 upgraded Lux to 3-star", time.AddSeconds(3));
        Assert.Equal(new TftOwnedUpgradeObservation("Lux", 3, "ownedLog"), three?.TftOwnedUpgrade);
        Assert.Equal("三星升級", parser.ParseLogLine("000181.000| ALWAYS| Kaice # TW1 upgraded unit to a 3-star", time.AddSeconds(1))?.Label);
    }

    [Fact]
    public void TftStarUpgradesIgnoreAmbiguousNamesAndForgetThePreviousMatchOwner()
    {
        var parser = new TftEventParser();
        var time = DateTimeOffset.UtcNow;
        const string snapshot = """
            {
              "activePlayer": { "riotId": "Kaice#TW1" },
              "allPlayers": [ { "riotId": "Kaice#TW1" }, { "riotId": "Kaice#TW2" } ],
              "gameData": { "gameMode": "TFT", "gameTime": 180 }
            }
            """;
        var ownUpgrade = "Kaice#TW1 已将 吉茵珂丝 升为 2星";

        Assert.Empty(parser.ParseHudText(ownUpgrade, time));
        parser.ParseLiveClientJson(snapshot, time);
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionChatFeed, "Kaice 已合成兩星英雄", time));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionRightFeed, "Kaice#TW2 已合成兩星英雄", time));
        Assert.Equal("二星升級 · 吉茵珂丝", Assert.Single(parser.ParseHudText(ownUpgrade, time)).Label);

        parser.ParseLiveClientJson("""{"gameData":{"gameMode":"TFT","gameTime":1}}""", time.AddSeconds(20));
        Assert.Null(parser.ParseLogLine(ownUpgrade, time.AddSeconds(21)));
    }

    [Fact]
    public void TftEventParser_SupportsAllPlayersLevelFallbackAugmentStagesAndScoreboardHp()
    {
        var parser = new TftEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T02:00:00Z");

        // activePlayer omits level and currentHealth, while allPlayers includes level
        var startJson = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "riotIdGameName": "Kaice" },
              "allPlayers": [
                { "riotId": "Enemy#01", "riotIdGameName": "Enemy", "level": 4 },
                { "riotId": "Kaice#TW1", "riotIdGameName": "Kaice", "level": 3 }
              ],
              "gameData": { "gameMode": "TFT", "gameTime": 20.0 }
            }
            """;
        var frame1 = parser.ParseLiveClientJson(startJson, t0);
        Assert.Empty(frame1!.Events!);

        // Scoreboard HP baseline (2 frames)
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionScoreboard, "Enemy 100\nKaice 100", t0.AddSeconds(21), elapsedSeconds: 21));
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionScoreboard, "Enemy 100\nKaice 100", t0.AddSeconds(22), elapsedSeconds: 22));

        // allPlayers level increases 3 -> 4
        var lv4Json = """
            {
              "activePlayer": { "riotId": "Kaice#TW1", "riotIdGameName": "Kaice" },
              "allPlayers": [
                { "riotId": "Kaice#TW1", "riotIdGameName": "Kaice", "level": 4 }
              ],
              "gameData": { "gameMode": "TFT", "gameTime": 95.0 }
            }
            """;
        var frame2 = parser.ParseLiveClientJson(lv4Json, t0.AddSeconds(95));
        Assert.Contains(frame2!.Events!, e => e.EventType == TimelineEventType.Assist && e.Label == "升級 (Lv.4)");

        // Stage 1-1 -> 1-3 -> 2-1 automatically emits deterministic Augment (Stage 2-1)
        parser.ParseHudRegion(TftEventParser.RegionStage, "1-1", t0.AddSeconds(10), elapsedSeconds: 10);
        parser.ParseHudRegion(TftEventParser.RegionStage, "1-1", t0.AddSeconds(11), elapsedSeconds: 11);
        parser.ParseHudRegion(TftEventParser.RegionStage, "1-3", t0.AddSeconds(65), elapsedSeconds: 65);
        parser.ParseHudRegion(TftEventParser.RegionStage, "1-3", t0.AddSeconds(66), elapsedSeconds: 66);
        parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(120), elapsedSeconds: 120);
        var s21 = parser.ParseHudRegion(TftEventParser.RegionStage, "2-1", t0.AddSeconds(121), elapsedSeconds: 121);
        Assert.Contains(s21, e => e.EventType == TimelineEventType.Objective && e.Label == "增幅裝置 (Stage 2-1)");

        // Scoreboard HP drops 100 -> 86 (2-frame confirmation) -> emits Round Loss (-14 HP)
        Assert.Empty(parser.ParseHudRegion(TftEventParser.RegionScoreboard, "Kaice 86", t0.AddSeconds(150), elapsedSeconds: 150));
        var sbLoss = parser.ParseHudRegion(TftEventParser.RegionScoreboard, "Kaice 86", t0.AddSeconds(151), elapsedSeconds: 151);
        Assert.Contains(sbLoss, e => e.EventType == TimelineEventType.Death && e.Label == "回合失利 (-14 HP)");
    }

    [Fact]
    public void ValorantRoleUsesSuccessfulLocalLockAndClearsForTheNextMatch()
    {
        var parser = new ValorantEventParser();
        var now = DateTimeOffset.UtcNow;
        const string url = "/pregame/v1/matches/3a65129a-1111-2222-3333-1e10f565aabb/lock/add6443a-41bd-e414-f6ad-e58d267f4e95";
        parser.ObserveAgentLock($"{url} status: 403");
        Assert.Null(parser.StartMatchFromLog("Haven", now)?.Metadata?.CharacterName);
        parser.EndMatch(now.AddSeconds(30));
        parser.ObserveAgentLock($"Response Code: 200 POST {url}");
        Assert.Null(parser.ParseShooterLogLine($"{url} status: 200", now));
        Assert.Equal("Jett", parser.StartMatchFromLog("Haven", now.AddMinutes(1))?.Metadata?.CharacterName);
        Assert.Equal("Jett", parser.EndMatch(now.AddMinutes(2))?.Metadata?.CharacterName);
        Assert.Null(parser.StartMatchFromLog("Ascent", now.AddMinutes(3))?.Metadata?.CharacterName);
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
        Assert.Contains(r1!.NewEvents, e => e.EventType == TimelineEventType.ValorantRoundWin && e.Label == "回合勝利 (1-0)");

        // Reach Overtime (12-12)
        var ot = parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 12, 12), puuid, t0.AddSeconds(900));
        Assert.Contains(ot!.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label.Contains("延長賽"));
        Assert.Contains(ot.NewEvents, e => e.EventType == TimelineEventType.ValorantRoundLoss);
        Assert.DoesNotContain(ot.NewEvents, e => e.EventType is TimelineEventType.Kill or TimelineEventType.Death or TimelineEventType.Assist or TimelineEventType.Multikill);

        // Win final round (14-12) and return to MENUS -> Victory
        parser.ParsePresencesJson(BuildPresencePayload("INGAME", "/Game/Maps/Triad/Triad", "competitive", 14, 12), puuid, t0.AddSeconds(1020));
        var end = parser.ParsePresencesJson(BuildPresencePayload("MENUS", "", "competitive", 14, 12), puuid, t0.AddSeconds(1030));
        Assert.NotNull(end?.MatchEnded);
        Assert.Equal("Win", end!.MatchEnded!.Metadata?.Result);
        Assert.Contains("Haven", end.MatchEnded.TitleHint);
        Assert.Contains("14-12", end.MatchEnded.TitleHint);
        Assert.Null(end.MatchEnded.Metadata?.Kills);
        Assert.Null(end.MatchEnded.Metadata?.Deaths);
        Assert.Null(end.MatchEnded.Metadata?.Assists);
        var filter = new GameEventFilter { RecordKills = false, RecordDeaths = true };
        Assert.False(filter.IsEnabled(TimelineEventType.ValorantRoundWin));
        Assert.True(filter.IsEnabled(TimelineEventType.ValorantRoundLoss));

        // Passive ShooterGame.log fallback
        var logMap = parser.ParseShooterLogLine("LogLoad: LoadMap: /Game/Maps/Infinity/Infinity", t0.AddSeconds(2000));
        Assert.NotNull(logMap);
        Assert.Equal(TimelineEventType.MissionStart, logMap!.EventType);
        Assert.Equal("Abyss", logMap.Label);
    }
}
