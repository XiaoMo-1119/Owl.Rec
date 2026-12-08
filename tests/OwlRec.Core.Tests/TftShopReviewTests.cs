using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopReviewTests
{
    private static readonly TftChampionInfo[] SampleChampions =
    [
        new("TFT13_Ekko", "艾克", 4, "zh_TW"),
        new("TFT13_Caitlyn", "凱特琳", 5, "zh_TW"),
        new("TFT13_Vi", "菲艾", 4, "zh_TW"),
        new("TFT13_Jinx", "吉茵珂絲", 5, "zh_TW"),
        new("TFT13_Powder", "爆爆", 1, "zh_TW"),
        new("TFT13_Ekko", "艾克", 4, "zh_CN"),
        new("TFT13_Caitlyn", "凯特琳", 5, "zh_CN"),
        new("TFT13_Ekko", "Ekko", 4, "en_US"),
        new("TFT13_Caitlyn", "Caitlyn", 5, "en_US"),
    ];

    [Fact]
    public void MatchesChampionsAcrossLocalesWithCostSuffixAndOcrNoise()
    {
        var (twChamp, twCost) = TftShopReviewer.MatchChampion("凱特琳 5", SampleChampions);
        Assert.NotNull(twChamp);
        Assert.Equal("凱特琳", twChamp.Name);
        Assert.Equal(5, twCost);

        var (enChamp, enCost) = TftShopReviewer.MatchChampion("Caitlyn 5", SampleChampions);
        Assert.NotNull(enChamp);
        Assert.Equal("Caitlyn", enChamp.Name);
        Assert.Equal(5, enCost);

        var (fuzzyChamp, _) = TftShopReviewer.MatchChampion("吉茵珂絲 5", SampleChampions);
        Assert.NotNull(fuzzyChamp);
        Assert.Equal("吉茵珂絲", fuzzyChamp.Name);
    }

    [Fact]
    public void TracksRollsFreeRollsRollDownAndTwoStarHitsPerRound()
    {
        var now = DateTimeOffset.UtcNow;
        var events = new List<TimelineEvent>
        {
            new("e1", "clip1", TimelineEventType.Objective, "Stage 4-1", 100, now),
            new("e2", "clip1", TimelineEventType.Objective, "增幅裝置 (Stage 4-2)", 150, now),
            new("e3", "clip1", TimelineEventType.Multikill, "二星升級 · 艾克", 172, now),
            new("e4", "clip1", TimelineEventType.Objective, "Stage 4-3", 210, now),
        };

        var frames = new List<TftShopReviewer.ObservedShopFrame>
        {
            // Stage 4-1: initial shop, buy 1 Caitlyn, no rerolls
            new(105, 50, 8, [
                new(1, "凱特琳", 5, true),
                new(2, "艾克", 4, false),
            ]),

            // Stage 4-2: Roll-Down! Initial + 4 rerolls (1 free + 3 paid) + hit 2-star Caitlyn (3 copies) + event 2-star Ekko
            new(155, 54, 8, [
                new(1, "凱特琳", 5, true),
                new(2, "爆爆", 1, false),
            ]),
            // Roll 1 (paid 2g + bought 5g Caitlyn => gold 54 -> 47)
            new(160, 47, 8, [
                new(1, "菲艾", 4, false),
                new(2, "艾克", 4, true),
            ]),
            // Roll 2 (free roll: bought 4g Ekko => gold 47 -> 43, rerollDelta = 0 => free!)
            new(165, 43, 8, [
                new(1, "凱特琳", 5, true), // 3rd Caitlyn => 2-star Caitlyn from shop!
                new(2, "爆爆", 1, false),
            ]),
            // Roll 3 (paid 2g + bought 5g Caitlyn => gold 43 -> 36)
            new(170, 36, 8, [
                new(1, "菲艾", 4, false),
            ]),
            // Roll 4 (paid 2g => gold 36 -> 34)
            new(175, 34, 8, [
                new(1, "吉茵珂絲", 5, false),
            ]),
        };

        var costMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [TftAugmentText.Normalize("艾克")] = 4,
            [TftAugmentText.Normalize("凱特琳")] = 5,
        };

        var rounds = TftShopReviewer.BuildShopRounds(frames, events, costMap);

        Assert.Equal(2, rounds.Count);

        var r41 = rounds[0];
        Assert.Equal("4-1", r41.Stage);
        Assert.Equal(0, r41.RollCount);
        Assert.False(r41.IsRollDown);

        var r42 = rounds[1];
        Assert.Equal("4-2", r42.Stage);
        Assert.Equal(8, r42.Level);
        Assert.Equal(54, r42.StartGold);
        Assert.Equal(34, r42.EndGold);
        Assert.Equal(4, r42.RollCount);
        Assert.Equal(6, r42.RollGoldSpent); // 3 paid rolls * 2g (1 free roll = 0g)
        Assert.True(r42.IsRollDown);
        Assert.True(r42.Snapshots[2].IsFreeRoll);
        Assert.False(r42.Snapshots[1].IsFreeRoll);

        // Both 2-star hits (shop 3-copy Caitlyn + live event Ekko) attributed to Stage 4-2!
        Assert.Contains(r42.StarHits, h => h.UnitName == "凱特琳" && h.StarLevel == 2 && h.Source == "shop");
        Assert.Contains(r42.StarHits, h => h.UnitName == "艾克" && h.StarLevel == 2 && h.Source == "event");
    }

    [Fact]
    public void LiveStarUpgradeParserPreservesChampionName()
    {
        var parser = new TftEventParser();
        var now = DateTimeOffset.UtcNow;

        // Seed active player name via live API payload
        var json = """
        {
          "activePlayer": { "riotId": "MofuMofu#TW2", "riotIdGameName": "MofuMofu", "level": 8 },
          "allPlayers": [
            { "riotId": "MofuMofu#TW2", "riotIdGameName": "MofuMofu", "level": 8 }
          ],
          "gameData": { "gameTime": 600 }
        }
        """;
        parser.ParseLiveClientJson(json, now);

        var events = parser.ParseHudText("MofuMofu 將 凱特琳 升級為 2★", now.AddSeconds(2));
        var upgrade = Assert.Single(events, e => e.EventType == TimelineEventType.Multikill);
        Assert.Contains("二星升級", upgrade.Label);
        Assert.Contains("凱特琳", upgrade.Label);
    }

    [Fact]
    public void InfersBuyXpFromHudCounterAndGoldDropsAndTracksLevelUp()
    {
        var now = DateTimeOffset.UtcNow;
        var events = new List<TimelineEvent>
        {
            new("e1", "clip1", TimelineEventType.Objective, "Stage 4-1", 100, now),
            new("e2", "clip1", TimelineEventType.Assist, "升級 (Lv.8)", 118, now),
        };

        var frames = new List<TftShopReviewer.ObservedShopFrame>
        {
            // Initial shop at Lv.7 (28/40 XP, 50g)
            new(104, 50, 7, [
                new(1, "艾克", 4, false, "TFT13_Ekko.png"),
                new(2, "菲艾", 4, false, "TFT13_Vi.png"),
            ], XpCur: 28, XpMax: 40),

            // XP-only update: player clicked Buy XP 3 times (+12 XP -> Lv.8 0/68, 50g -> 38g), shop unchanged
            new(112, 38, 8, [], XpCur: 0, XpMax: 68, IsXpOnlyUpdate: true),

            // Another XP-only update without XP OCR, inferred from -8g drop (38g -> 30g = 2 XP buys)
            new(120, 30, 8, [], XpCur: null, XpMax: null, IsXpOnlyUpdate: true),
        };

        var rounds = TftShopReviewer.BuildShopRounds(frames, events);
        var r41 = Assert.Single(rounds);

        Assert.Equal("4-1", r41.Stage);
        Assert.Equal(7, r41.StartLevel);
        Assert.Equal(8, r41.EndLevel);
        Assert.Equal(0, r41.RollCount);
        Assert.Equal(5, r41.XpBuyCount);
        Assert.Equal(20, r41.XpGoldSpent);
        Assert.Single(r41.Snapshots);
        Assert.Equal("TFT13_Ekko.png", r41.Snapshots[0].Cards[0].ImageFile);
    }

    [Fact]
    public void CrossChecksClickHintAgainstBorderlineLeftTotemAndMasksBaselineIcons()
    {
        // Borderline left totem (votes=2, score=0.60, margin=0.12) must NOT override an exact Win32 click hint
        var click = new TftAugmentClickHint(Slot: 2, OffsetSeconds: 120.0, TimestampUtc: DateTimeOffset.UtcNow);
        var weakTotem = new TftAugmentReviewer.LeftTotemMatchResult(Slot: 0, Votes: 2, PeakScore: 0.60, PeakMargin: 0.12);
        Assert.Equal(2, TftAugmentReviewer.ResolveFinalSelectionSlot(weakTotem, click));

        // Overwhelming left totem (votes>=3, score>=0.72, margin>=0.18) can override a stray click hint
        var strongTotem = new TftAugmentReviewer.LeftTotemMatchResult(Slot: 0, Votes: 4, PeakScore: 0.80, PeakMargin: 0.25);
        Assert.Equal(0, TftAugmentReviewer.ResolveFinalSelectionSlot(strongTotem, click));

        // Baseline masking: an identical icon present in both baselineFrame and afterFrame is ignored
        const int w = 120;
        const int h = 80;
        var after = new byte[w * h];
        var baseline = new byte[w * h];
        Array.Fill(after, (byte)15);
        Array.Fill(baseline, (byte)15);

        // Paint a bright cross inside a dark totem box at (40, 40) in BOTH baseline and after
        for (var y = 30; y <= 50; y++)
        {
            after[y * w + 40] = 220;
            baseline[y * w + 40] = 220;
        }
        for (var x = 30; x <= 50; x++)
        {
            after[40 * w + x] = 220;
            baseline[40 * w + x] = 220;
        }

        var tpl = TftAugmentReviewer.ReadIcon(after, 40, 40, 32, 0, 0, w, h);
        var templates = new float[]?[] { tpl, null, null };

        var scoresWithBaseline = TftAugmentReviewer.MatchLeftTotemFrame(after, w, h, templates, null, baseline);
        Assert.True(scoresWithBaseline[0] < 0.05, $"Expected baseline-masked icon to be skipped, got {scoresWithBaseline[0]}");
    }

    [Fact]
    public void ReadableSidebarWinsOverConflictingShopAndEmblemEvidence()
    {
        var traits = new TftTraitCatalogItem[]
        {
            new("TFT13_Scrap", "拾荒者", "zh_TW", "TFT13_Scrap.png", null, [new(2, 1), new(4, 2), new(6, 3)]),
            new("TFT13_Enforcer", "執法者", "zh_TW", "TFT13_Enforcer.png", null, [new(2, 1), new(4, 2), new(6, 3)]),
            new("TFT13_Ambusher", "伏擊者", "zh_TW", "TFT13_Ambusher.png", null, [new(2, 1), new(4, 3)]),
        };

        var champions = new TftChampionInfo[]
        {
            new("TFT13_Ekko", "艾克", 4, "zh_TW", "TFT13_Ekko.png", ["拾荒者", "伏擊者"]),
            new("TFT13_Powder", "爆爆", 1, "zh_TW", "TFT13_Powder.png", ["拾荒者", "伏擊者"]),
            new("TFT13_Caitlyn", "凱特琳", 5, "zh_TW", "TFT13_Caitlyn.png", ["執法者"]),
            new("TFT13_Vi", "菲艾", 4, "zh_TW", "TFT13_Vi.png", ["執法者"]),
        };

        var augmentRounds = new TftAugmentRound[]
        {
            new("3-2", 600, [], new TftAugmentChoice("執法者之徽", "獲得 1 個執法者紋章", 605, null, "emblem"))
        };

        var shopRounds = new TftShopRound[]
        {
            new("5-1", 1200, 8, 30, 10, 2, 4, 20, false,
            [
                new(1205, 20, 0, false,
                [
                    new(1, "艾克", 4, true),
                    new(2, "爆爆", 1, true),
                    new(3, "凱特琳", 5, true),
                    new(4, "菲艾", 4, true),
                ])
            ],
            [
                new("艾克", 2, 4, 1210, "shop")
            ])
        };

        var leftBar = new[] { new TftTraitsReviewer.LeftBarTraitObservation(traits[0].Name, 1, 1210) };
        var result = TftTraitsReviewer.CombineFinalTraits(leftBar, augmentRounds, shopRounds, champions, traits, 1220);
        var row = Assert.Single(result);
        Assert.Equal(traits[0].ApiName, row.ApiName);
        Assert.Equal(1, row.Count);
        Assert.Equal(0, row.ActiveStyle);
        Assert.Equal("left_bar", row.Source);
        Assert.Equal(result.ToArray(), TftCompMatcher.SupplementDeducedTraits(result, augmentRounds, shopRounds, champions, traits, 1220).ToArray());

        // A purchase (or emblem in inventory) alone is not final-board evidence.
        Assert.Empty(TftTraitsReviewer.CombineFinalTraits([], augmentRounds, shopRounds, champions, traits, 1220));

        var recent = shopRounds[0] with { StarHits = [new(champions[0].Name, 2, 4, 1210, "event"),
            new(champions[1].Name, 2, 1, 1215, "event"), new(champions[0].Name, 3, 4, 1218, "event")] };
        var shopOnly = recent with { StarHits = recent.StarHits.Select(h => h with { Source = "shop" }).ToArray() };
        Assert.Empty(TftTraitsReviewer.CombineFinalTraits([], augmentRounds, [shopOnly], champions, traits, 1220));
        var uncertain = new[] { leftBar[0], leftBar[0] with { Count = 4, OffsetSeconds = 1215 } };
        var fallback = TftTraitsReviewer.CombineFinalTraits(uncertain, augmentRounds, [recent], champions, traits, 1220);
        Assert.Equal(2, fallback.Count);
        Assert.All(fallback, t => { Assert.Equal("deduced", t.Source); Assert.Equal(2, t.Count); });
        Assert.Equal(fallback.ToArray(), TftCompMatcher.SupplementDeducedTraits([], augmentRounds, [recent], champions, traits, 1220).ToArray());
        var clip = new ClipRecord { DurationSeconds = 1500, Events = [
            new("e", "clip", TimelineEventType.MissionEnd, "end", 1220, DateTimeOffset.UnixEpoch)] };
        Assert.Equal(fallback.ToArray(), TftCompMatcher.SupplementDeducedTraits([], augmentRounds, [recent], champions, traits, HostTraitEvidence.FinalBoardAnchor(clip)).ToArray());
        Assert.Empty(TftTraitsReviewer.CombineFinalTraits([], augmentRounds, [recent], champions, traits, 1500));
    }

    [Fact]
    public void GameDetectionPrefersWindowedPidOverHeadlessBootstrapperWithSameProcessName()
    {
        var settings = new AppSettings();
        settings.GameProfiles.Add(new GameProfile
        {
            GameId = "custom_multi",
            DisplayName = "MultiProc Game",
            ProcessNames = ["GameClient"],
            RecordingMode = RecordingMode.FullGame,
            ModeConfirmed = true
        });

        var snapshots = new List<GameDetectionManager.ProcessSnapshot>
        {
            new(1001, "GameClient", IntPtr.Zero), // Headless helper / bootstrapper
            new(2002, "GameClient", IntPtr.Zero), // Actual game window PID
        };

        var pendingPid = 0;
        var pendingHits = 0;
        var detected = GameDetectionManager.DetectFromSnapshots(
            settings,
            snapshots,
            sticky: null,
            fgHwnd: IntPtr.Zero,
            fgFullscreenPid: null,
            ref pendingPid,
            ref pendingHits,
            resolveExecutablePath: _ => @"C:\Games\MultiProc\GameClient.exe",
            resolveWindowHandle: pid => pid == 2002 ? new IntPtr(0x12345) : IntPtr.Zero);

        Assert.NotNull(detected);
        Assert.Equal(2002, detected.ProcessId);
        Assert.Equal(new IntPtr(0x12345), detected.MainWindowHandle);
    }
}
