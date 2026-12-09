using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftChokoGuideUrlTests
{
    private const string Before = "https://www.chokomkp.com/?s=19";
    private const string After = Before + "#c-s19-edm-jax-reroll";

    [Theory]
    [InlineData("s19_edm_jax_reroll", 19, After)]
    [InlineData("s19_vayne__tr_Heartsteel", 19, Before + "#c-s19-vayne-tr-Heartsteel")]
    [InlineData("xayah", 18, "https://www.chokomkp.com/?s=18#c-xayah")]
    [InlineData(null, 19, Before)]
    [InlineData("https://other.example/guide", 19, Before)]
    public void OfficialHashWithSafeFallback(string? id, int set, string expected) =>
        Assert.Equal(expected, TftChokoGuideUrl.Build(id, set));

    [Fact]
    public void ChokoCatalogUsesThePublicSetAndCompId()
    {
        var json = """
        {"patch":{"set":19},"gamedata":{"champions":[{"key":"Jax","traits":["Bodyguard"]}]},
         "comps":[{"id":"s19_edm_jax_reroll","name":"Jax","boards":{"lv8":{"units":[{"key":"Jax"}]}}}]}
        """;
        var data = TftAugmentCatalog.ParseChokoMkpSiteDataJson(json, "https://www.chokomkp.com/data/site-data.json");
        Assert.Equal(After, Assert.Single(data!.Comps).Url);
    }

    [Theory]
    [InlineData("https://www.chokomkp.com/?s=19", false)]
    [InlineData("https://chokomkp.com/s19/", true)]
    [InlineData("https://www.chokomkp.com/", true)]
    public void PreviouslySavedMatchesDisplayWithFixedLinkButKeepIdentity(string oldUrl, bool structured)
    {
        var old = new TftDetectedComp("Jax", "A", 0.77, "chokomkp", "s19_edm_jax_reroll", oldUrl);
        var review = new TftAugmentReview("Ready", [], DetectedComp: old)
        {
            CompProviderReviews = structured ? [new("chokomkp", "cached", old)] : null
        };
        var screen = TftCompSources.ForDisplay(review, "chokomkp");
        Assert.Equal(old with { Url = After }, screen.DetectedComp);
        var row = Assert.Single(screen.CompProviderReviews!);
        Assert.Equal(old with { Url = After }, row.Match);
        Assert.Equal("cached", row.Status);
        Assert.Equal(oldUrl, review.DetectedComp!.Url);
    }

    [Fact]
    public async Task ExistingCachedChokoEntriesAreFixedWithoutRedownloadingOrRewriting()
    {
        var temp = Directory.CreateTempSubdirectory("owl-choko-link-");
        try
        {
            var fixture = new TftCompCatalogEntry("s19_edm_jax_reroll", "Jax", "A", 19, ["Jax"],
                [new() { ["Bodyguard"] = 1 }], [["Jax"]], false, null, "chokomkp", Before);
            var path = Path.Combine(temp.FullName, "comps-s19-chokomkp-v2.json");
            var json = JsonSerializer.Serialize(new[] { fixture }, OwlJsonOptions.Default);
            await File.WriteAllTextAsync(path, json);
            var loaded = await TftCompSources.LoadAsync(temp.FullName, "chokomkp",
                (_, _) => throw new Exception("a fresh cache should not issue a web request"), default);
            Assert.Equal("cached", loaded.Status);
            var entry = Assert.Single(loaded.Entries);
            Assert.Equal(After, entry.Url);
            Assert.Equal(fixture.Name, entry.Name);
            Assert.Equal(json, await File.ReadAllTextAsync(path));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void DoesNotRewriteAcademyMatch()
    {
        var match = new TftDetectedComp("A", "S", .8, "tftacademy", "set-19-test", "https://tftacademy.com/tierlist/comps/set-19-test");
        Assert.Same(match, TftChokoGuideUrl.Repair(match));
    }
}
