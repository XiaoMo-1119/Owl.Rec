using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftUniqueTraitOcrTests
{
    private const string DiscoId = "DA_Nunu19_UniqueTrait";
    private const string HypeManId = "DA_Teemo19_UniqueTrait";

    private static readonly TftTraitCatalogItem[] Catalog =
    [
        new(DiscoId, "迪斯可", "zh_TW", "disco.png", null, [new(1, 3)], ["迪斯科", "Disco"]),
        new(HypeManId, "熱潮製造者", "zh_TW", "hypeman.png", null, [new(1, 3)], ["气氛大王", "Hype Man", "HypeMan"]),
        new(DiscoId, "Disco", "en_US", "disco.png", null, [new(1, 3)], ["迪斯可", "迪斯科"]),
        new(HypeManId, "Hype Man", "en_US", "hypeman.png", null, [new(1, 3)], ["熱潮製造者", "气氛大王"]),
        new("Hitmaker19", "金曲製造機", "zh_TW", null, null, [new(2, 1), new(4, 3)], ["Hitmaker"]),
    ];

    private static IReadOnlyList<TftFinalTrait> Finish(IReadOnlyList<TftTraitsReviewer.LeftBarTraitObservation> rows) =>
        TftTraitsReviewer.CombineFinalTraits(rows, Catalog);

    [Fact]
    public void ExactLocalizedUniqueNamesSurviveWithoutAnInventedCountOrTier()
    {
        var traits = Finish(TftTraitsReviewer.ParseLeftBarOcrText("迪 斯 可\n熱 潮 製 造 者\n金曲製造機", Catalog, 1190));
        Assert.Equal(3, traits.Count);
        Assert.Contains(traits, t => t.ApiName == DiscoId);
        Assert.Contains(traits, t => t.ApiName == HypeManId);
        Assert.All(traits, t =>
        {
            Assert.Equal(0, t.Count);
            Assert.Equal(0, t.ActiveStyle);
            Assert.Null(t.NextBreakpoint);
            Assert.Equal("left_bar_name", t.Source);
        });
        Assert.Null(TftCompMatcher.MatchBestComp(traits, [], [], [], Catalog, []));
        var unrelatedShop = new TftShopRound("4-2", 1190, null, null, null, 0, 0, 0, false, [], []);
        Assert.Equal(traits.ToArray(), TftCompMatcher.SupplementDeducedTraits(traits, [], [unrelatedShop], [], Catalog, 1200).ToArray());

        var reportedVariant = Assert.Single(Finish(TftTraitsReviewer.ParseLeftBarOcrText("熱潮製作者", Catalog, 1190)));
        Assert.Equal((HypeManId, 0, 0), (reportedVariant.ApiName, reportedVariant.Count, reportedVariant.ActiveStyle));
    }

    [Fact]
    public void LanguageAndContrastPassesMergeByIdAndPreferTheReadNumber()
    {
        var localeTw = Catalog.Where(t => t.Locale == "zh_TW").ToArray();
        var localeEn = Catalog.Where(t => t.Locale == "en_US").ToArray();
        var tw = TftTraitsReviewer.ParseLeftBarOcrText("迪斯可\n4 金曲製造機", localeTw, 1190);
        var en = TftTraitsReviewer.ParseLeftBarOcrText("1 Disco\nHype Man", localeEn, 1190);
        var merged = Finish(TftTraitsReviewer.MergeFrameObservations([.. tw, .. en]));
        Assert.Equal(3, merged.Count);
        var disco = Assert.Single(merged, t => t.ApiName == DiscoId);
        Assert.Equal((1, 3, "left_bar"), (disco.Count, disco.ActiveStyle, disco.Source));
        Assert.Equal("迪斯可", disco.Name);
        var hype = Assert.Single(merged, t => t.ApiName == HypeManId);
        Assert.Equal((0, 0, "left_bar_name"), (hype.Count, hype.ActiveStyle, hype.Source));
        Assert.Contains(merged, t => t.ApiName == "Hitmaker19" && t.Count == 4 && t.ActiveStyle == 3);
    }

    [Fact]
    public void ContradictoryReadingIsNotGuessedAndNameOnlyNeedsAnUnambiguousExactMatch()
    {
        var one = TftTraitsReviewer.ParseLeftBarOcrText("1 迪斯可", Catalog, 1190);
        var two = TftTraitsReviewer.ParseLeftBarOcrText("2 Disco", Catalog, 1190);
        var conflicted = Assert.Single(Finish(TftTraitsReviewer.MergeFrameObservations([.. one, .. two])));
        Assert.Equal((0, 0, "left_bar_name"), (conflicted.Count, conflicted.ActiveStyle, conflicted.Source));

        var floatingNumber = Assert.Single(Finish(TftTraitsReviewer.ParseLeftBarOcrText("4\n迪斯可", Catalog, 1190)));
        Assert.Equal((0, 0), (floatingNumber.Count, floatingNumber.ActiveStyle));

        Assert.Empty(TftTraitsReviewer.ParseLeftBarOcrText("Disc", Catalog, 1190));
        Assert.Empty(TftTraitsReviewer.ParseLeftBarOcrText("迪斯可組合", Catalog, 1190));
        var sharedAlias = new TftTraitCatalogItem("OtherId", "Disco", "en_US", null, null, [new(1, 3)]);
        Assert.Empty(TftTraitsReviewer.ParseLeftBarOcrText("Disco", [.. Catalog, sharedAlias], 1190));
    }
}
