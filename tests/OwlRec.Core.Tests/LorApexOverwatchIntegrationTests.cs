using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class LorApexOverwatchIntegrationTests
{
    [Fact]
    public void LorEventParser_ParsesMatchStartLevelUpBoardSwingAndGameResult()
    {
        var parser = new LorEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T00:00:00Z");

        // Seed previous GameID so old results don't trigger falsely.
        parser.SeedLastGameResultJson("""{ "GameID": 10, "LocalPlayerWon": false }""");
        Assert.Null(parser.ParseGameResultJson("""{ "GameID": 10, "LocalPlayerWon": false }""", t0));

        parser.ParseDecklistJson("""{ "DeckCode": "CEAAAA", "CardsInDeck": { "01DE012": 3, "01DE002": 37 } }""");

        var frame1 = parser.ParsePositionalRectanglesJson("""
            {
              "PlayerName": "Kaice",
              "OpponentName": "RiotGene",
              "GameState": "InProgress",
              "Rectangles": [
                { "CardID": 1, "CardCode": "face", "LocalPlayer": true },
                { "CardID": 2, "CardCode": "01DE012", "LocalPlayer": true },
                { "CardID": 3, "CardCode": "01PZ001", "LocalPlayer": false },
                { "CardID": 4, "CardCode": "01PZ002", "LocalPlayer": false },
                { "CardID": 5, "CardCode": "01PZ003", "LocalPlayer": false },
                { "CardID": 6, "CardCode": "01PZ004", "LocalPlayer": false }
              ]
            }
            """, t0);
        Assert.NotNull(frame1?.MatchStarted);
        Assert.Equal("riot_lor", frame1!.MatchStarted!.GameId);
        Assert.Contains("RiotGene", frame1.MatchStarted.TitleHint);

        // Champion levels up (T2) + enemy board wiped from 4 down to 0
        var frame2 = parser.ParsePositionalRectanglesJson("""
            {
              "PlayerName": "Kaice",
              "OpponentName": "RiotGene",
              "GameState": "InProgress",
              "Rectangles": [
                { "CardID": 1, "CardCode": "face", "LocalPlayer": true },
                { "CardID": 2, "CardCode": "01DE012T2", "LocalPlayer": true },
                { "CardID": 7, "CardCode": "01DE013", "LocalPlayer": true },
                { "CardID": 8, "CardCode": "01DE014", "LocalPlayer": true }
              ]
            }
            """, t0.AddSeconds(60));
        Assert.Contains(frame2!.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "英雄升級");
        Assert.Contains(frame2.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "清場優勢");

        // Duplicate T2 same card should not emit again in the same match
        var frame3 = parser.ParsePositionalRectanglesJson("""
            {
              "PlayerName": "Kaice",
              "OpponentName": "RiotGene",
              "GameState": "InProgress",
              "Rectangles": [
                { "CardID": 2, "CardCode": "01DE012T2", "LocalPlayer": true }
              ]
            }
            """, t0.AddSeconds(70));
        Assert.DoesNotContain(frame3!.NewEvents, e => e.EventType == TimelineEventType.Multikill);

        // Menus transition triggers pending result
        parser.ParsePositionalRectanglesJson("""
            {
              "PlayerName": "Kaice",
              "OpponentName": "RiotGene",
              "GameState": "Menus",
              "Rectangles": []
            }
            """, t0.AddSeconds(240));
        Assert.True(parser.IsPendingResult);

        var resultFrame = parser.ParseGameResultJson("""{ "GameID": 11, "LocalPlayerWon": true }""", t0.AddSeconds(241));
        Assert.NotNull(resultFrame?.MatchEnded);
        Assert.Equal("Win", resultFrame!.MatchEnded!.Metadata?.Result);
        Assert.Contains(resultFrame.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "對局勝利");
    }

    [Fact]
    public void ApexEventParser_ParsesLiveApiAndHudOcrWithoutFalsePositives()
    {
        var parser = new ApexEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T01:00:00Z");

        var setup = parser.ParseLiveApiJsonLine("""
            { "category": "matchSetup", "eventDetails": { "localPlayerName": "XiaoMo", "map": "World's Edge", "playlistName": "Trios" } }
            """, t0);
        Assert.NotNull(setup.MatchStarted);

        // Other player's kill in custom lobby broadcast must NOT become a local highlight
        var otherKill = parser.ParseLiveApiJsonLine("""
            { "category": "playerKilled", "eventDetails": { "attackerName": "OtherSquad1", "victimName": "OtherVictim2" } }
            """, t0.AddSeconds(10));
        Assert.Empty(otherKill.NewEvents);

        // First kill via HUD OCR
        var kill1 = parser.ParseHudText("ELIMINATED WRAITH_99", t0.AddSeconds(30));
        Assert.Contains(kill1.NewEvents, e => e.EventType == TimelineEventType.Kill);

        // Cooldown suppresses duplicate frame right after
        var dup = parser.ParseHudText("ELIMINATED WRAITH_99", t0.AddSeconds(32));
        Assert.Empty(dup.NewEvents);

        // Rapid second kill triggers Kill + Double Kill streak
        var kill2 = parser.ParseHudText("擊殺對手 pathfinder", t0.AddSeconds(38));
        Assert.Contains(kill2.NewEvents, e => e.EventType == TimelineEventType.Kill);
        Assert.Contains(kill2.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "雙殺");

        // Self elimination / squad eliminated MUST trigger Death + MatchEnded(Lose), never Kill
        var squadLoss = parser.ParseHudText("SQUAD ELIMINATED", t0.AddSeconds(90));
        Assert.DoesNotContain(squadLoss.NewEvents, e => e.EventType == TimelineEventType.Kill);
        Assert.Contains(squadLoss.NewEvents, e => e.EventType == TimelineEventType.Death);
        Assert.Equal("Lose", squadLoss.MatchEnded?.Metadata?.Result);

        // Lingering loss banner after cooldown must not create a phantom second match
        var lingeringLoss = parser.ParseHudText("SQUAD ELIMINATED", t0.AddSeconds(120));
        Assert.Empty(lingeringLoss.NewEvents);
        Assert.Null(lingeringLoss.MatchEnded);

        // Next match Champion win
        parser.ParseLiveApiJsonLine("""{ "category": "matchSetup", "eventDetails": { "map": "Olympus" } }""", t0.AddSeconds(150));
        var win = parser.ParseHudText("YOU ARE THE APEX CHAMPIONS", t0.AddSeconds(180));
        Assert.Contains(win.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "APEX 冠軍");
        Assert.Equal("Win", win.MatchEnded?.Metadata?.Result);
    }

    [Fact]
    public void ApexCharacterSelectionRequiresTheLocalPlayer()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        parser.ParseLiveApiJsonLine("""{"category":"matchSetup","localPlayerName":"Self"}""", now);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"Teammate","character":"Lifeline"}}""", now);
        Assert.Null(parser.CharacterName);
        parser.ParseLiveApiJsonLine("""{"category":"observerSwitched","targetPlayerName":"Teammate"}""", now);
        Assert.Null(parser.CharacterName);
        parser.ParseLiveApiJsonLine("""{"category":"characterSelected","player":{"name":"Self","character":"Wraith"}}""", now);
        Assert.Equal("Wraith", parser.EndMatch(now.AddMinutes(1))?.Metadata?.CharacterName);
        Assert.Null(parser.CharacterName);
    }

    [Fact]
    public void ApexCanRecoverOwnLegendFromLiveApiSnapshots()
    {
        var parser = new ApexEventParser();
        var now = DateTimeOffset.UtcNow;
        parser.ParseLiveApiJsonLine("""
            {"category":"matchSetup"}
            """, now);
        parser.ParseLiveApiJsonLine("""
            {"category":"observerSwitched","player":{"name":"Self","character":"Lifeline"}}
            """, now);
        parser.ParseLiveApiJsonLine("""
            {"category":"playerKilled","attacker":{"name":"Self","character":"Wraith"},"victim":{"name":"Other","character":"Pathfinder"}}
            """, now);
        parser.ObserveOwnHudName("Other\nSelf");
        Assert.Null(parser.CharacterName);
        parser.ObserveOwnHudName("Self");
        Assert.Null(parser.CharacterName);
        parser.ObserveOwnHudName("Self");
        Assert.Equal("Wraith", parser.EndMatch(now.AddMinutes(1))?.Metadata?.CharacterName);
    }

    [Fact]
    public void OverwatchHudFindsDistinctEliminationsWithoutCountingAssistsOrKillCamAsKills()
    {
        var parser = new Overwatch2EventParser();
        var now = DateTimeOffset.UtcNow;
        Assert.Contains(parser.ParseHudText("擊殺 TRACER", now).NewEvents, ev => ev.EventType == TimelineEventType.Kill);
        Assert.Contains(parser.ParseHudText("ELIMINATED GENJI", now.AddSeconds(1)).NewEvents, ev => ev.EventType == TimelineEventType.Kill);
        Assert.Empty(parser.ParseHudText("ELIMINATED GENJI", now.AddSeconds(2)).NewEvents);
        var assist = Assert.Single(parser.ParseHudText("協助擊殺 MERCY", now.AddSeconds(3)).NewEvents);
        Assert.Equal(TimelineEventType.Assist, assist.EventType);
        Assert.Equal(TimelineEventType.Death,
            Assert.Single(parser.ParseHudText("KILLCAM\nELIMINATED SOLDIER", now.AddSeconds(4)).NewEvents).EventType);
    }

    [Fact]
    public void Overwatch2EventParser_ParsesWorkshopLogsAndHudOcrSafely()
    {
        var parser = new Overwatch2EventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T02:00:00Z");

        var wsStart = parser.ParseWorkshopLogLine("[00:00:01] MATCH START", t0);
        Assert.NotNull(wsStart.MatchStarted);
        Assert.Equal("overwatch2", wsStart.MatchStarted!.GameId);

        // ELIMINATED BY <enemy> MUST register as Death, NOT Kill!
        var death = parser.ParseHudText("ELIMINATED BY GENJI", t0.AddSeconds(20));
        Assert.Contains(death.NewEvents, e => e.EventType == TimelineEventType.Death);
        Assert.DoesNotContain(death.NewEvents, e => e.EventType == TimelineEventType.Kill);

        // Enemy elimination + multikill + POTG
        var elim = parser.ParseHudText("ELIMINATED TRACER", t0.AddSeconds(35));
        Assert.Contains(elim.NewEvents, e => e.EventType == TimelineEventType.Kill);

        var triple = parser.ParseHudText("TRIPLE KILL! 團滅", t0.AddSeconds(45));
        Assert.Contains(triple.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "三殺");
        Assert.Contains(triple.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "團滅 (Team Kill)");

        var zhSave = parser.ParseHudText("拯救隊友", t0.AddSeconds(60));
        Assert.Contains(zhSave.NewEvents, e => e.EventType == TimelineEventType.Assist);

        var victory = parser.ParseHudText("全場最佳 VICTORY", t0.AddSeconds(120));
        Assert.Equal("Win", victory.MatchEnded?.Metadata?.Result);

        // Lingering Victory screen after cooldown must NOT start & end a duplicate phantom match
        var lingeringVictory = parser.ParseHudText("VICTORY", t0.AddSeconds(150));
        Assert.Null(lingeringVictory.MatchStarted);
        Assert.Null(lingeringVictory.MatchEnded);
        Assert.Empty(lingeringVictory.NewEvents);
    }

    [Fact]
    public void OverwatchPreparationAndFinalScoreSeparateConsecutiveMatches()
    {
        var parser = new Overwatch2EventParser();
        var start = DateTimeOffset.UtcNow;
        Assert.Equal(start, parser.ParseHudText("PREPARE TO ATTACK", start).MatchStarted?.TimestampUtc);
        Assert.Null(parser.ParseHudText("ROUND VICTORY", start.AddMinutes(2)).MatchEnded);
        Assert.Null(parser.ParseHudText("PREPARE YOUR DEFENSES", start.AddMinutes(3)).MatchStarted);

        var result = parser.ParseHudText("VICTORY!", start.AddMinutes(5)).MatchEnded;
        Assert.Equal("Win", result?.Metadata?.Result);
        Assert.Equal(300, result?.GameTimeSeconds);
        Assert.Empty(parser.ParseHudText("PLAY OF THE GAME\nELIMINATED ANA", start.AddMinutes(5).AddSeconds(3)).NewEvents);
        Assert.Empty(parser.ParseHudText("ELIMINATED GENJI", start.AddMinutes(5).AddSeconds(8)).NewEvents);

        Assert.NotNull(parser.ParseHudText("準備防守", start.AddMinutes(7)).MatchStarted);
        Assert.Equal("Lose", parser.ParseHudText("戰敗", start.AddMinutes(12)).MatchEnded?.Metadata?.Result);
    }

    [Fact]
    public void AppSettings_NormalizesLorApexAndOw2ProfilesAndSupportsAutoEvents()
    {
        Assert.True(GameProfile.SupportsAutoEvents("riot_lor"));
        Assert.True(GameProfile.SupportsAutoEvents("apex_legends"));
        Assert.True(GameProfile.SupportsAutoEvents("overwatch2"));

        Assert.Equal("apex_legends", GameProfile.TryResolveCanonicalGame("r5apex_dx12")?.GameId);
        Assert.Equal("overwatch2", GameProfile.TryResolveCanonicalGame("Overwatch")?.GameId);
        Assert.Equal("riot_lor", GameProfile.TryResolveCanonicalGame("LoR")?.GameId);

        var settings = new AppSettings
        {
            GameProfiles =
            [
                new GameProfile
                {
                    GameId = "steam_1172470",
                    DisplayName = "Apex Legends",
                    ProcessNames = ["r5apex_dx12"],
                    RecordingMode = RecordingMode.FullMatch,
                    ModeConfirmed = true
                },
                new GameProfile
                {
                    GameId = "auto_overwatch",
                    DisplayName = "Overwatch",
                    ProcessNames = ["Overwatch"],
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    ModeConfirmed = true
                },
                new GameProfile
                {
                    GameId = "auto_lor",
                    DisplayName = "LoR",
                    ProcessNames = ["LoR"],
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    ModeConfirmed = true
                }
            ]
        };

        settings.Normalize();

        var apex = Assert.Single(settings.GameProfiles, g => g.GameId == "apex_legends");
        Assert.Contains("r5apex", apex.ProcessNames);
        Assert.Contains("r5apex_dx12", apex.ProcessNames);
        Assert.Equal(RecordingMode.ManualOnly, apex.RecordingMode);

        var ow2 = Assert.Single(settings.GameProfiles, g => g.GameId == "overwatch2");
        Assert.Equal("鬥陣特攻 2 (Overwatch 2)", ow2.DisplayName);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, ow2.RecordingMode);

        var lor = Assert.Single(settings.GameProfiles, g => g.GameId == "riot_lor");
        Assert.Equal("符文大地傳說 (LoR)", lor.DisplayName);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, lor.RecordingMode);
    }

    [Fact]
    public void ApexEventParser_HandlesTraditionalChineseHudAndSkipsPreMatchChampionBanner()
    {
        var parser = new ApexEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T02:00:00Z");

        // Pre-match champion introduction banner must NEVER trigger win/champion or kill events
        var preMatchEn = parser.ParseHudText("THIS IS YOUR CHAMPION", t0);
        Assert.Empty(preMatchEn.NewEvents);
        Assert.Null(preMatchEn.MatchEnded);

        var preMatchTw = parser.ParseHudText("目前冠軍小隊 捍衛者小隊", t0.AddSeconds(5));
        Assert.Empty(preMatchTw.NewEvents);
        Assert.Null(preMatchTw.MatchEnded);

        // Multi-line crop containing both intro banner line and valid combat line strips only intro line
        var mixedBannerAndKnock = parser.ParseHudText("CHAMPION SQUAD\n已擊倒 WRAITH_02", t0.AddSeconds(10));
        Assert.Contains(mixedBannerAndKnock.NewEvents, e => e.EventType == TimelineEventType.Kill);

        // Traditional Chinese knockdown / elimination / kill leader / victory / squad wiped
        var knocked = parser.ParseHudText("已擊倒 OCTANE_01", t0.AddSeconds(20));
        Assert.Contains(knocked.NewEvents, e => e.EventType == TimelineEventType.Kill);

        var elim = parser.ParseHudText("已淘汰 OCTANE_01", t0.AddSeconds(28));
        Assert.Contains(elim.NewEvents, e => e.EventType == TimelineEventType.Kill);

        var leader = parser.ParseHudText("成為新擊殺王 NEW KILL LEADER", t0.AddSeconds(40));
        Assert.Contains(leader.NewEvents, e => e.EventType == TimelineEventType.Objective);

        var champion = parser.ParseHudText("你是冠軍 YOU ARE THE CHAMPION", t0.AddSeconds(120));
        Assert.Contains(champion.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "APEX 冠軍");
        Assert.Equal("Win", champion.MatchEnded?.Metadata?.Result);
    }

    [Fact]
    public async Task Orchestrator_ResolveOrRegisterProfile_MapsApexOw2LorCanonically()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_canon_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRec.Core.Services.OwlRecOrchestrator(new OwlRec.Core.Storage.AppPaths(root));

            var apexIncoming = new GameProfile { GameId = "auto_r5apex_dx12", DisplayName = "r5apex_dx12", ProcessNames = ["r5apex_dx12"] };
            var apexResolved = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(apexIncoming, 1001, "r5apex_dx12", new IntPtr(1), @"D:\Games\Apex Legends\r5apex_dx12.exe"),
                out var apexAdded);
            Assert.True(apexAdded);
            Assert.Equal("apex_legends", apexResolved.GameId);
            Assert.Contains("r5apex", apexResolved.ProcessNames);
            Assert.Contains("r5apex_dx12", apexResolved.ProcessNames);
            Assert.True(GameProfile.SupportsAutoEvents(apexResolved));

            var ow2Incoming = new GameProfile { GameId = "auto_overwatch", DisplayName = "Overwatch", ProcessNames = ["Overwatch"] };
            var ow2Resolved = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(ow2Incoming, 1002, "Overwatch", new IntPtr(2), @"D:\Games\Overwatch\_retail_\Overwatch.exe"),
                out var ow2Added);
            Assert.True(ow2Added);
            Assert.Equal("overwatch2", ow2Resolved.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(ow2Resolved));

            var lorIncoming = new GameProfile { GameId = "auto_lor", DisplayName = "LoR", ProcessNames = ["LoR"] };
            var lorResolved = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(lorIncoming, 1003, "LoR", new IntPtr(3), @"D:\Riot Games\LoR\live\Game\LoR.exe"),
                out var lorAdded);
            Assert.True(lorAdded);
            Assert.Equal("riot_lor", lorResolved.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(lorResolved));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LeagueEventParser_DetectsTftGameModeWithoutEmittingLolEvents()
    {
        var parser = new LeagueEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T04:00:00Z");

        var tftJson = """
            {
              "gameData": { "gameMode": "TFT", "gameTime": 145.5 },
              "events": { "Events": [ { "EventID": 0, "EventName": "GameStart", "EventTime": 0.0 } ] }
            }
            """;

        var frame = parser.ParseAllGameData(tftJson, t0);
        Assert.True(frame.IsTftMode);
        Assert.False(frame.MatchActive);
        Assert.Empty(frame.NewEvents);
        Assert.Equal("TFT", frame.Metadata.GameMode);
    }

    [Fact]
    public void TftEventParser_ParseHudText_DetectsStagesCarouselAugmentsStarsAndPlacementWithDedup()
    {
        var parser = new TftEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-06T05:00:00Z");

        var stage = parser.ParseHudText("Stage 2-1", t0);
        var stageMarker = Assert.Single(stage);
        Assert.Equal(TimelineEventType.Objective, stageMarker.EventType);
        Assert.Equal("增幅裝置 (Stage 2-1)", stageMarker.Label);

        // Same stage repeated must be deduplicated
        Assert.Empty(parser.ParseHudText("2-1", t0.AddSeconds(2)));

        // Stage change triggers new event
        var stage2 = parser.ParseHudText("2-2", t0.AddSeconds(3));
        Assert.Contains(stage2, e => e.Label == "Stage 2-2");

        var carousel = parser.ParseHudText("共同選秀 CAROUSEL", t0.AddSeconds(10));
        Assert.Contains(carousel, e => e.EventType == TimelineEventType.Objective && e.Label == "選秀");

        // Explicit Augment banner inside the 30s cooldown from 2-1 is deduplicated
        Assert.Empty(parser.ParseHudText("選擇增幅裝置 AUGMENT", t0.AddSeconds(20)));

        // Explicit Augment banner outside the 30s cooldown triggers normally
        var augment = parser.ParseHudText("選擇增幅裝置 AUGMENT", t0.AddSeconds(35));
        Assert.Contains(augment, e => e.EventType == TimelineEventType.Objective && e.Label == "增幅裝置");

        parser.ParseLiveClientJson("""{"activePlayer":{"riotId":"Player#123"},"gameData":{"gameMode":"TFT","gameTime":45}}""", t0.AddSeconds(45));
        var star3 = parser.ParseHudText("Player#123 已將 Jinx 升至 ★★★", t0.AddSeconds(45));
        Assert.Contains(star3, e => e.EventType == TimelineEventType.Multikill && e.Label == "三星升級 · Jinx");

        var win = parser.ParseHudText("回合勝利 ROUND WIN", t0.AddSeconds(55));
        Assert.Contains(win, e => e.EventType == TimelineEventType.Kill && e.Label == "回合勝利");

        var placement = parser.ParseHudText("第 2 名", t0.AddSeconds(120));
        var ended = Assert.Single(placement);
        Assert.Equal(TimelineEventType.MissionEnd, ended.EventType);
        Assert.Equal("Win", ended.MetadataSnapshot?.Result);
        Assert.Contains("第 2 名", ended.Label);
    }

    [Fact]
    public void NormalizeAndDetection_KeepTftSeparateAndProbeLolWhenOnlyTftIsEnabled()
    {
        var settings = new AppSettings
        {
            GameProfiles =
            [
                new GameProfile
                {
                    GameId = "lol",
                    DisplayName = "英雄聯盟",
                    ProcessNames = ["League of Legends"],
                    ExecutablePath = @"D:\Riot Games\League of Legends\Game\League of Legends.exe",
                    RecordingMode = RecordingMode.Disabled,
                    ModeConfirmed = true
                },
                new GameProfile
                {
                    GameId = "tft",
                    DisplayName = "聯盟戰棋",
                    ProcessNames = ["TFTClient-Win64-Shipping"],
                    ExecutablePath = @"D:\Riot Games\League of Legends\Game\League of Legends.exe",
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    ModeConfirmed = true
                }
            ]
        };

        settings.Normalize();

        var lol = Assert.Single(settings.GameProfiles, g => g.GameId == "lol");
        var tft = Assert.Single(settings.GameProfiles, g => g.GameId == "tft");
        Assert.Equal(RecordingMode.Disabled, lol.RecordingMode);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, tft.RecordingMode);

        // Even when LoL is Disabled, League of Legends.exe must still be surfaced for TFT probing when TFT is enabled.
        int pendingPid = 0, pendingHits = 0;
        IReadOnlyList<GameDetectionManager.ProcessSnapshot> snapshots =
        [
            new(4242, "League of Legends", new IntPtr(99), @"D:\Riot Games\League of Legends\Game\League of Legends.exe")
        ];
        var detectedWithTftEnabled = GameDetectionManager.DetectFromSnapshots(
            settings, snapshots, sticky: null, new IntPtr(99), fgFullscreenPid: 4242, ref pendingPid, ref pendingHits);
        Assert.NotNull(detectedWithTftEnabled);
        Assert.Equal("lol", detectedWithTftEnabled!.Profile.GameId);

        // When BOTH LoL and TFT are Disabled, League of Legends.exe is ignored cleanly.
        tft.RecordingMode = RecordingMode.Disabled;
        var detectedBothDisabled = GameDetectionManager.DetectFromSnapshots(
            settings, snapshots, sticky: null, new IntPtr(99), fgFullscreenPid: 4242, ref pendingPid, ref pendingHits);
        Assert.Null(detectedBothDisabled);
    }
}
