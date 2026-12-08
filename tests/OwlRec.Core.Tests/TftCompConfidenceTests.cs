using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftCompConfidenceTests
{
    // Reproduce only the visible trait vector, not the player's unretrieved roster.
    private static readonly TftFinalTrait[] ScreenshotTraits =
    [
        new("Swiftstriker", "迅捷先鋒", 3, 2, 4, 100, "left_bar"),
        new("Rock", "搖滾樂", 3, 1, 4, 100, "left_bar"),
        new("Pentakill", "殺五社", 3, 1, 5, 100, "left_bar"),
        new("Frontman", "主唱", 2, 1, 4, 100, "left_bar"),
        new("Arcanist", "奧術大師", 2, 1, 4, 100, "left_bar"),
        new("Jazz", "爵士樂", 2, 1, 3, 100, "left_bar"),
        new("Juggernaut", "重裝戰士", 2, 1, 4, 100, "left_bar"),
        new("RNB", "R&B", 1, 1, 2, 100, "left_bar")
    ];

    private static readonly string[] SyntheticKayleUnits =
        ["Kayle", "Olaf", "Yorick", "Swain", "Galio", "Mel", "Locke", "Smeech"];
    private static readonly TftCompCatalogEntry Kayle = new("kayle-fixture", "迅捷凱爾", "A", 19, ["Kayle"],
        [ScreenshotTraits.ToDictionary(t => t.ApiName, t => t.Count)], [SyntheticKayleUnits], false, null, "chokomkp");
    private static readonly TftCompCatalogEntry Sax = new("set-19-sad-sax", "Sad Sax", "C", 19, ["Bard"],
        [ScreenshotTraits.ToDictionary(t => t.ApiName, t => t.Count)],
        [["Bard", "Amumu", "Olaf", "Yorick", "Swain", "Galio", "Mel", "Locke"]], false, null, "tftacademy");

    private static TftFinalBoard Board(params string[] units) =>
        new(units.Select(u => new TftBoardUnit("DA_" + u + "19", 2, [])).ToArray(), 19);

    [Fact]
    public void EvenAnExactTraitVectorDoesNotNameACarryWithoutFinalRoster()
    {
        var deduced = new TftFinalTrait("Unknown", "Unknown", 9, 4, 10, 100, "deduced");
        var result = TftPluginCompAnalysis.MatchReview(
            new TftAugmentReview("Ready", [], null, [.. ScreenshotTraits, deduced]),
            [new("tftacademy", "cached", [Sax]), new("chokomkp", "cached", [Kayle])],
            [], []);

        Assert.All(result.CompProviderReviews!, provider =>
        {
            Assert.Equal("cached", provider.Status);
            Assert.Null(provider.Match);
        });
        Assert.Equal("traits", result.DetectedComp?.Source);
        Assert.StartsWith("3 迅捷先鋒", result.DetectedComp?.Name);
        Assert.DoesNotContain("Unknown", result.DetectedComp!.Name);
    }

    [Fact]
    public void UnsupportedGuideCoreIsRejectedDespiteSixSharedUnitsAndIdenticalTraits()
    {
        var board = Board(SyntheticKayleUnits);
        var result = TftPluginCompAnalysis.MatchReview(new TftAugmentReview("Ready", [], null, ScreenshotTraits),
            [new("tftacademy", "cached", [Sax]), new("chokomkp", "cached", [Kayle])], [], [], board);
        Assert.Null(result.CompProviderReviews![0].Match);
        Assert.Equal(Kayle.Id, result.CompProviderReviews[1].Match?.CompId);
        Assert.Equal(Kayle.Id, result.DetectedComp?.CompId);
        var clip = new ClipRecord { GameId = "tft", Title = "TFT", Metadata = new() { TftFinalBoard = board } };
        Assert.Equal("迅捷凱爾", TftCompMatcher.TryBuildAutoCompTitle(clip, result.DetectedComp, ScreenshotTraits));
    }

    [Fact]
    public void PublishedJazzKayleFixtureDoesNotIdentifySadSaxFromFourSharedUnitsIncludingBard()
    {
        // Published catalog lineups, not a reconstruction of a person's match.
        string[] jazzKayle = ["Olaf", "Camille", "Galio", "Bard", "Swain", "Kayle", "Yorick", "Mel"];
        string[] sadSax = ["Jax", "Galio", "KSante", "Swain", "Amumu", "Bard", "Mel"];
        Assert.Equal(4, jazzKayle.Intersect(sadSax).Count());
        var sax = Sax with
        {
            BoardUnits = [sadSax],
            BoardTraitMaps = [new() { ["EDM"] = 1, ["Bodyguard"] = 2, ["Swiftstriker"] = 2, ["Jazz"] = 2,
                ["Frontman"] = 2, ["Heartsteel"] = 1, ["Rock"] = 1, ["Arcanist"] = 2, ["Emo"] = 1, ["RNB"] = 1 }]
        };
        var kayle = Kayle with
        {
            Id = "s19_too_fast_kayle__fx_omx4g51y0",
            Name = "迅捷凱爾 · 爵士凱爾",
            CoreUnits = ["Kayle", "Olaf", "Yorick"],
            BoardUnits = [jazzKayle],
            BoardTraitMaps = [new() { ["Pentakill"] = 3, ["Rock"] = 3, ["Juggernaut"] = 2, ["Slayer"] = 1,
                ["Jazz"] = 2, ["Frontman"] = 2, ["Swiftstriker"] = 2, ["Arcanist"] = 2, ["RNB"] = 1 }]
        };
        var result = TftPluginCompAnalysis.MatchReview(new TftAugmentReview("Ready", [], null, ScreenshotTraits),
            [new("tftacademy", "cached", [sax]), new("chokomkp", "cached", [kayle])], [], [], Board(jazzKayle));
        Assert.Null(result.CompProviderReviews![0].Match);
        Assert.Equal(kayle.Id, result.CompProviderReviews[1].Match?.CompId);
        Assert.Equal(kayle.Id, result.DetectedComp?.CompId);
    }

    [Fact]
    public void DisjointSupportedGuideCoresKeepBothLinksButNeverRename()
    {
        var board = Board([.. SyntheticKayleUnits, "Bard"]);
        var review = new TftAugmentReview("Ready", [], null, ScreenshotTraits);
        var clip = new ClipRecord { GameId = "tft", Title = "TFT", Metadata = new() { TftFinalBoard = board } };
        var catalog = new TftCompCatalogResult("tftacademy", "live", [Sax]);
        var result = TftPluginCompAnalysis.MatchReview(review,
            [catalog, new("chokomkp", "cached", [Kayle])], [], [], board);
        Assert.Equal([Sax.Id, Kayle.Id], result.CompProviderReviews!.Select(c => c.Match!.CompId));
        Assert.Equal("traits", result.DetectedComp?.Source);
        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(clip, result.DetectedComp, ScreenshotTraits));

        var academyKayle = Sax with { Id = "academy-kayle-fixture", CoreUnits = ["DA_Kayle19"] };
        var consistent = TftPluginCompAnalysis.MatchReview(review,
            [catalog with { Entries = [academyKayle] }, new("chokomkp", "cached", [Kayle])], [], [], board);
        Assert.Equal(Kayle.Id, consistent.DetectedComp?.CompId);
        Assert.Equal("迅捷凱爾", TftCompMatcher.TryBuildAutoCompTitle(clip, consistent.DetectedComp, ScreenshotTraits));
    }
}
