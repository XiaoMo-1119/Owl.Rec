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
}
