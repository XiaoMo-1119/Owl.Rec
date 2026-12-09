using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftCompFinalBoardTests
{
    private static readonly TftChampionInfo[] Champions =
    [
        new("DA_19_Ahri", "阿璃", 4, "zh_TW"),
        new("DA_Alune19", "亞露妮", 3, "zh_TW"),
        new("DA_Seraphine19_Indie", "瑟菈紛", 2, "zh_TW"),
        new("DA_Elise19", "伊莉絲", 3, "zh_TW")
    ];

    private static readonly TftTraitCatalogItem[] Traits =
    [
        new("DA_Jazz19", "爵士樂", "zh_TW", Aliases: ["Jazz"]),
        new("DA_Frontman19", "主唱", "zh_TW", Aliases: ["Frontman"])
    ];

    private static readonly TftFinalTrait[] SameTraits =
    [
        new("DA_Jazz19", "爵士樂", 3, 1, 4, 10, "left_bar"),
        new("DA_Frontman19", "主唱", 2, 1, 4, 10, "left_bar")
    ];

    private static TftCompCatalogEntry Guide(string id, string[] units, string tier = "A",
        bool emblem = false, int set = 19, string provider = "chokomkp") =>
        new(id, id, tier, set, units.Take(1).ToArray(),
            [new(StringComparer.OrdinalIgnoreCase) { ["Jazz"] = 3, ["Frontman"] = 2 }],
            [units], emblem, emblem ? "Jazz" : null, provider);

    private static TftFinalBoard ActualBoard(int? set = 19) => new(
        [new("DA_19_Ahri", 2, []), new("DA_Alune19", 3, []), new("DA_Seraphine19_Indie", 2, []), new("TFT19_Elise", 2, [])], set);

    private static TftShopRound[] MisleadingShop() =>
        [new("6-1", 100, 8, 15, 3, 1, 2, 10, true,
            [new(101, 10, 1, false, [new(1, "NotPlayed", 4, true), new(2, "Another", 4, true)])],
            [new("NotPlayed", 3, 4, 102, "event"), new("Another", 3, 4, 104, "shop")])];

    [Fact]
    public void ActualUnitsDisambiguateSameTraitGuidesAndBeatShopOrPartialBoard()
    {
        var misleading = Guide("bought-units", ["Ahri", "NotPlayed", "Another", "NeverPlayed"], "S");
        var partial = Guide("partial", ["Ahri", "Alune"], "S");
        var full = Guide("actual", ["阿璃", "Choko_Alune", "Seraphine", "伊莉絲"], "B");
        var result = TftCompMatcher.MatchBestComp(SameTraits, MisleadingShop(), [], [misleading, partial, full], Traits, Champions, ActualBoard());
        Assert.Equal("actual", result?.CompId);
        var noTraits = TftCompMatcher.MatchBestComp(null, MisleadingShop(), [], [misleading, partial, full], Traits, Champions, ActualBoard());
        Assert.Equal("actual", noTraits?.CompId);
    }

    [Fact]
    public void ShopOnlyCannotIdentifyCompAndPastPurchasesDoNotChangeTraitBasedMatch()
    {
        var a = Guide("a", ["Ahri", "Alune", "Elise"], "S");
        var b = Guide("b", ["Ahri", "NotPlayed", "Another"]);
        Assert.Null(TftCompMatcher.MatchBestComp([], MisleadingShop(), [], [b], Traits, Champions));
        Assert.Equal(
            TftCompMatcher.MatchBestComp(SameTraits, [], [], [a, b], Traits, Champions),
            TftCompMatcher.MatchBestComp(SameTraits, MisleadingShop(), [], [a, b], Traits, Champions));
    }

    [Fact]
    public void RankableBoardUsesSetAndRejectsUnrelatedGuideEvenWithIdenticalTraits()
    {
        var oldGuide = Guide("wrong-set", ["Ahri", "Alune", "Seraphine", "Elise"], set: 18);
        var unrelated = Guide("unrelated", ["Ahri", "NotPlayed", "Another"]);
        var result = TftCompMatcher.MatchBestComp(SameTraits, [], [], [oldGuide, unrelated], Traits, Champions, ActualBoard(set: null));
        Assert.Equal("traits", result?.Source);
        Assert.Null(TftCompMatcher.MatchBestComp(null, [], [], [oldGuide], Traits, Champions, ActualBoard()));
    }

    [Fact]
    public void DuplicatesDoNotRaiseOverlapAndEquippedEmblemIsPreferredOverAnAugment()
    {
        var units = new[] { "Ahri", "Alune", "Seraphine", "Elise" };
        var baseGuide = Guide("base", units);
        var emblemGuide = Guide("emblem", units, emblem: true);
        var augment = new TftAugmentRound("2-1", 5, [], new("Jazz Crest", null, 5, Category: "emblem"));
        var actual = ActualBoard();
        var repeated = actual with { Units = [.. actual.Units, new("DA_19_Ahri", 1, [])] };
        var b = TftCompMatcher.MatchBestComp(SameTraits, [], [augment], [emblemGuide, baseGuide], Traits, Champions, actual);
        Assert.Equal("base", b?.CompId);
        Assert.Equal(b, TftCompMatcher.MatchBestComp(SameTraits, [], [augment], [emblemGuide, baseGuide], Traits, Champions, repeated));
        var equipped = actual with { Units = [actual.Units[0] with { ItemIds = ["DA_Jazz19_Emblem", "DA_Jazz19_Emblem"] }, .. actual.Units.Skip(1)] };
        Assert.Equal("emblem", TftCompMatcher.MatchBestComp(SameTraits, [], [], [baseGuide, emblemGuide], Traits, Champions, equipped)?.CompId);
    }

    [Fact]
    public void BoardOnlyIsEvidenceAndBothProvidersUseItIndependently()
    {
        var review = new TftAugmentReview("Ready", [], MisleadingShop(), []);
        Assert.False(TftCompSources.HasCompEvidence(review));
        Assert.True(TftCompSources.HasCompEvidence(review, ActualBoard()));
        var mismatched = Guide("bought", ["NotPlayed", "Another"]);
        var matching = Guide("actually-played", ["Alune", "Ahri", "Seraphine", "Elise"]);
        var academy = matching with { Source = "tftacademy", Id = "academy" };
        var result = TftPluginCompAnalysis.MatchReview(review,
            [new("chokomkp", "live", [mismatched, matching]), new("tftacademy", "cached", [academy])],
            Traits, Champions, ActualBoard());
        Assert.Equal(["actually-played", "academy"], result.CompProviderReviews!.Select(r => r.Match?.CompId));
        Assert.Empty(result.FinalTraits!);
    }
}
