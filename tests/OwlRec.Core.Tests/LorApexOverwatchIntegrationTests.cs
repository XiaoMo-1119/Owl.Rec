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
        Assert.Equal(RecordingMode.FullMatch, apex.RecordingMode);

        var ow2 = Assert.Single(settings.GameProfiles, g => g.GameId == "overwatch2");
        Assert.Equal("鬥陣特攻 2 (Overwatch 2)", ow2.DisplayName);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, ow2.RecordingMode);

        var lor = Assert.Single(settings.GameProfiles, g => g.GameId == "riot_lor");
        Assert.Equal("符文大地傳說 (LoR)", lor.DisplayName);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, lor.RecordingMode);
    }
}
