using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public class Cs2PubgR6IntegrationTests
{
    [Fact]
    public void Cs2EventParser_ParsesGsiEventsIgnoresSpectatorAndDetectsOcrFallback()
    {
        var parser = new Cs2EventParser();
        var t0 = DateTimeOffset.Parse("2026-12-07T00:00:00Z");

        // Warmup or initial live packet starts match cleanly
        var liveStart = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "live", "round": 0, "team_ct": { "score": 0 }, "team_t": { "score": 0 } },
              "round": { "phase": "live" },
              "player": { "steamid": "76561198000000001", "team": "CT", "state": { "round_kills": 0, "round_killhs": 0 }, "match_stats": { "kills": 0, "deaths": 0, "assists": 0, "mvps": 0 } }
            }
            """, t0);
        Assert.NotNull(liveStart.MatchStarted);
        Assert.Equal("cs2", liveStart.MatchStarted!.GameId);

        // Spectating another player must NOT record their kills/deaths as local events
        var spectating = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "live", "round": 1 },
              "round": { "phase": "live" },
              "player": { "steamid": "76561198999999999", "team": "CT", "state": { "round_kills": 3, "round_killhs": 2 }, "match_stats": { "kills": 10, "deaths": 1, "assists": 2, "mvps": 2 } }
            }
            """, t0.AddSeconds(10));
        Assert.Empty(spectating.NewEvents);

        // Local player gets headshot kill #1, then #2 (Double Kill), plus bomb planted
        var kill1 = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "live", "round": 1 },
              "round": { "phase": "live", "bomb": "planted" },
              "player": { "steamid": "76561198000000001", "team": "CT", "state": { "round_kills": 1, "round_killhs": 1 }, "match_stats": { "kills": 1, "deaths": 0, "assists": 0, "mvps": 0 } }
            }
            """, t0.AddSeconds(25));
        Assert.Contains(kill1.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "爆頭擊殺");
        Assert.Contains(kill1.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "安裝 C4");

        // Duplicate heartbeat on same state emits nothing
        var dup = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "live", "round": 1 },
              "round": { "phase": "live", "bomb": "planted" },
              "player": { "steamid": "76561198000000001", "team": "CT", "state": { "round_kills": 1, "round_killhs": 1 }, "match_stats": { "kills": 1, "deaths": 0, "assists": 0, "mvps": 0 } }
            }
            """, t0.AddSeconds(26));
        Assert.Empty(dup.NewEvents);

        // 5th round kill -> Kill +五殺 ACE, defused -> 拆除 C4, round win + MVP
        var roundEnd = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "live", "round": 1 },
              "round": { "phase": "over", "bomb": "defused", "win_team": "CT" },
              "player": { "steamid": "76561198000000001", "team": "CT", "state": { "round_kills": 5, "round_killhs": 2 }, "match_stats": { "kills": 5, "deaths": 0, "assists": 0, "mvps": 1 } }
            }
            """, t0.AddSeconds(50));
        Assert.Contains(roundEnd.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "五殺 ACE");
        Assert.Contains(roundEnd.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "拆除 C4");
        Assert.Contains(roundEnd.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "回合 MVP");
        Assert.Contains(roundEnd.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "回合勝利");

        // Match over -> Win
        var gameOver = parser.ParseGsiJson("""
            {
              "provider": { "steamid": "76561198000000001" },
              "map": { "name": "de_mirage", "mode": "competitive", "phase": "gameover", "round": 24, "team_ct": { "score": 13 }, "team_t": { "score": 11 } },
              "round": { "phase": "over", "win_team": "CT" },
              "player": { "steamid": "76561198000000001", "team": "CT", "state": { "round_kills": 0, "round_killhs": 0 }, "match_stats": { "kills": 24, "deaths": 12, "assists": 5, "mvps": 4 } }
            }
            """, t0.AddSeconds(1800));
        Assert.NotNull(gameOver.MatchEnded);
        Assert.Equal("Win", gameOver.MatchEnded!.Metadata?.Result);
        Assert.Contains(gameOver.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "對局勝利");

        // HUD OCR fallback sanity check
        var hudParser = new Cs2EventParser();
        var hudPlant = hudParser.ParseHudText("BOMB HAS BEEN PLANTED", t0.AddSeconds(60));
        Assert.Contains(hudPlant.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "安裝 C4");
    }

    [Theory]
    [InlineData(true, 0, null, false)]
    [InlineData(true, 5900, null, false)]
    [InlineData(true, 6000, null, true)]
    [InlineData(false, 0, null, true)]
    [InlineData(true, 60000, 5000, false)]
    [InlineData(true, 60000, 9999, false)]
    [InlineData(true, 60000, 10000, true)]
    public void Cs2HudOcrWaitsForGsiAndResumesWhenPacketsStop(
        bool listenerReady, int monitoringMilliseconds, int? lastPacketAgeMilliseconds, bool expected)
    {
        var packetAge = lastPacketAgeMilliseconds is { } age ? TimeSpan.FromMilliseconds(age) : (TimeSpan?)null;
        Assert.Equal(expected, Cs2Integration.ShouldScanHud(listenerReady,
            TimeSpan.FromMilliseconds(monitoringMilliseconds), packetAge));
    }

    [Fact]
    public void Cs2Integration_WritesOfficialGsiConfigInCsgoCfgDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_cs2cfg_{Guid.NewGuid():N}");
        try
        {
            var binDir = Path.Combine(root, "game", "bin", "win64");
            var cfgDir = Path.Combine(root, "game", "csgo", "cfg");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(cfgDir);
            var fakeExe = Path.Combine(binDir, "cs2.exe");
            File.WriteAllBytes(fakeExe, [0x4D, 0x5A]);

            Assert.True(Cs2Integration.TryEnsureGsiConfigFile(fakeExe));
            var cfgFile = Path.Combine(cfgDir, "gamestate_integration_owlrec.cfg");
            Assert.True(File.Exists(cfgFile));
            var content = File.ReadAllText(cfgFile);
            Assert.Contains($"http://127.0.0.1:{Cs2Integration.GsiPort}/", content);
            Assert.Contains(Cs2Integration.GsiToken, content);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PubgEventParser_EnforcesSelfPrecedenceChickenDinnerAndStreaks()
    {
        var parser = new PubgEventParser();
        var t0 = DateTimeOffset.Parse("2026-12-07T01:00:00Z");

        var knock = parser.ParseHudText("YOU KNOCKED OUT SHROUD_99", t0);
        Assert.Contains(knock.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "擊倒對手");

        var hsKill = parser.ParseHudText("HEADSHOT KILL · YOU KILLED SHROUD_99", t0.AddSeconds(10));
        Assert.Contains(hsKill.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "爆頭擊殺");

        var kill2 = parser.ParseHudText("你擊殺了 PLAYER_2", t0.AddSeconds(20));
        Assert.Contains(kill2.NewEvents, e => e.EventType == TimelineEventType.Multikill && e.Label == "雙殺");

        // Self-knocked must trigger Death, never enemy knock/kill
        var selfKnock = parser.ParseHudText("YOU WERE KNOCKED", t0.AddSeconds(40));
        Assert.Contains(selfKnock.NewEvents, e => e.EventType == TimelineEventType.Death && e.Label == "已被擊倒");
        Assert.DoesNotContain(selfKnock.NewEvents, e => e.EventType == TimelineEventType.Kill);

        // Winner banner triggers Chicken Dinner + MatchEnded(Win)
        var win = parser.ParseHudText("WINNER WINNER CHICKEN DINNER #1/100", t0.AddSeconds(120));
        Assert.Contains(win.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "大吉大利，今晚吃雞");
        Assert.Equal("Win", win.MatchEnded?.Metadata?.Result);

        // Lingering lose banner must be deduplicated
        var p2 = new PubgEventParser();
        var lose = p2.ParseHudText("BETTER LUCK NEXT TIME! 你已被淘汰", t0);
        Assert.Equal("Lose", lose.MatchEnded?.Metadata?.Result);
        Assert.Empty(p2.ParseHudText("BETTER LUCK NEXT TIME!", t0.AddSeconds(30)).NewEvents);
    }

    [Fact]
    public void R6EventParser_RequiresPersonalScorePopupsAndHandlesRoundsAndMatchEnd()
    {
        var parser = new R6EventParser();
        var t0 = DateTimeOffset.Parse("2026-12-07T02:00:00Z");

        // Generic feed text without personal score (+100) must NOT trigger local kills
        Assert.Empty(parser.ParseHudText("Ash killed Jager", t0).NewEvents);

        var hs = parser.ParseHudText("+100 KILL\n+20 HEADSHOT", t0.AddSeconds(10));
        Assert.Contains(hs.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "爆頭擊殺");

        var injure = parser.ParseHudText("+50 INJURE", t0.AddSeconds(20));
        Assert.Contains(injure.NewEvents, e => e.EventType == TimelineEventType.Kill && e.Label == "擊傷對手");

        var plant = parser.ParseHudText("DEFUSER PLANTED", t0.AddSeconds(30));
        Assert.Contains(plant.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "安裝拆彈器");

        var roundWon = parser.ParseHudText("ROUND 1 WON", t0.AddSeconds(45));
        Assert.Contains(roundWon.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "回合勝利");

        var victory = parser.ParseHudText("MATCH VICTORY", t0.AddSeconds(180));
        Assert.Contains(victory.NewEvents, e => e.EventType == TimelineEventType.Objective && e.Label == "對局勝利");
        Assert.Equal("Win", victory.MatchEnded?.Metadata?.Result);
    }

    [Fact]
    public async Task CanonicalResolutionAndExclusions_SupportCs2PubgAndR6Siege()
    {
        var settings = new AppSettings
        {
            GameProfiles =
            [
                new GameProfile { GameId = "steam_730", DisplayName = "CS2", ProcessNames = ["cs2"] },
                new GameProfile { GameId = "steam_578080", DisplayName = "PUBG", ProcessNames = ["TslGame"] },
                new GameProfile { GameId = "steam_359550", DisplayName = "R6", ProcessNames = ["RainbowSix_Vulkan"] },
            ]
        };

        settings.Normalize();

        Assert.Single(settings.GameProfiles, g => g.GameId == "cs2");
        Assert.Single(settings.GameProfiles, g => g.GameId == "pubg");
        var r6 = Assert.Single(settings.GameProfiles, g => g.GameId == "r6_siege");
        Assert.Contains("RainbowSix", r6.ProcessNames);
        Assert.Contains("RainbowSix_Vulkan", r6.ProcessNames);

        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess("TslGame_BE", null));
        Assert.True(GameDetectionManager.IsExcludedGenericFullscreenProcess("RainbowSix_BE", null));
        Assert.False(GameDetectionManager.IsExcludedGenericFullscreenProcess("cs2", null));
        Assert.False(GameDetectionManager.IsExcludedGenericFullscreenProcess("TslGame", null));

        var root = Path.Combine(Path.GetTempPath(), $"owlrec_fps3_{Guid.NewGuid():N}");
        try
        {
            await using var orchestrator = new OwlRecOrchestrator(new AppPaths(root));
            var cs2 = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(new GameProfile { GameId = "generic", DisplayName = "cs2", ProcessNames = ["cs2"] }, 11, "cs2", new IntPtr(1), @"D:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe"),
                out _);
            Assert.Equal("cs2", cs2.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(cs2));

            var pubg = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(new GameProfile { GameId = "generic", DisplayName = "TslGame", ProcessNames = ["TslGame"] }, 12, "TslGame", new IntPtr(2), @"D:\Steam\steamapps\common\PUBG\TslGame\Binaries\Win64\TslGame.exe"),
                out _);
            Assert.Equal("pubg", pubg.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(pubg));

            var r6Resolved = orchestrator.ResolveOrRegisterProfile(
                new ActiveGameProcess(new GameProfile { GameId = "generic", DisplayName = "RainbowSix_Vulkan", ProcessNames = ["RainbowSix_Vulkan"] }, 13, "RainbowSix_Vulkan", new IntPtr(3), @"D:\Steam\steamapps\common\Tom Clancy's Rainbow Six Siege\RainbowSix_Vulkan.exe"),
                out _);
            Assert.Equal("r6_siege", r6Resolved.GameId);
            Assert.True(GameProfile.SupportsAutoEvents(r6Resolved));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
