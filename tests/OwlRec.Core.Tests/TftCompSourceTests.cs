using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public class TftCompSourceTests
{
    private const string PublicGuide = """
        {"title":"Ahri Alune","compSlug":"set-19-ahri-alune","set":19,"isPublic":true,"tier":"A",
        "mainChampion":{"apiName":"DA_19_Ahri"},"finalComp":[{"apiName":"DA_19_Ahri","items":["DA_Jazz19_Emblem"]},
        {"apiName":"DA_19_Ahri"},{"apiName":"DA_Alune19"}]}
        """;
    private static TftChampionInfo[] Champions => [
        new("Choko_Ahri", "Ahri", 4, "en_US", null, ["KDA"]),
        new("DA_Alune19", "Alune", 4, "en_US", null, ["Jazz"])];
    private static TftCompCatalogEntry[] Parse(string guide) =>
        TftCompSources.ParseAcademy("{\"guides\":[" + guide + "]}", Champions);

    [Fact]
    public void AcademyUsesOnlyResolvedPublishedFinalBoards()
    {
        var comp = Assert.Single(Parse(PublicGuide));
        Assert.Equal("tftacademy", comp.Source);
        Assert.Equal("https://tftacademy.com/tierlist/comps/set-19-ahri-alune", comp.Url);
        Assert.Equal(2, Assert.Single(comp.BoardUnits).Count);
        Assert.Equal("Choko_Ahri", Assert.Single(comp.CoreUnits));
        Assert.Equal(1, comp.BoardTraitMaps[0]["KDA"]);
        Assert.Equal(2, comp.BoardTraitMaps[0]["Jazz"]);
        Assert.Equal("Jazz", comp.RequiredEmblemTrait);
    }

    [Fact]
    public void AcademyBoardCanActuallyMatchObservedHudTraits()
    {
        var comp = Assert.Single(Parse(PublicGuide));
        var observed = comp.BoardTraitMaps[0].Select(p => new TftFinalTrait(p.Key, p.Key, p.Value, 1, null, 5, "left_bar")).ToArray();
        var match = TftCompMatcher.MatchBestComp(observed, [], [], [comp], [], Champions);
        Assert.NotNull(match);
        Assert.Equal("tftacademy", match.Source);
        Assert.Equal(comp.Id, match.CompId);
    }

    [Theory]
    [InlineData("\"isPublic\":true", "\"isPublic\":false")]
    [InlineData("\"isPublic\":true", "\"other\":true")]
    [InlineData("\"set\":19", "\"set\":18")]
    [InlineData("finalComp", "earlyComp")]
    [InlineData("DA_Alune19", "DA_Unresolved19")]
    [InlineData("set-19-ahri-alune", "//example.org")]
    public void AcademyRejectsIncompleteWrongSetOrNonPublicGuide(string before, string after) =>
        Assert.Empty(Parse(PublicGuide.Replace(before, after)));

    [Fact]
    public async Task SourcesAreExplicitAndCacheCannotCrossContaminateOrBePoisoned()
    {
        var root = Directory.CreateTempSubdirectory("owl-provider-");
        try
        {
            var a = Parse(PublicGuide);
            var c = a.Select(e => e with { Id = "choko-sample", Source = "chokomkp" }).ToArray();
            var calls = new List<string>();
            Task<TftCompCatalogEntry[]> Fetch(string p, CancellationToken _) {
                calls.Add(p); return Task.FromResult(p == "tftacademy" ? a : c);
            }
            var original = JsonSerializer.Serialize(c, OwlJsonOptions.Default);
            var legacy = Path.Combine(root.FullName, "comps-v1.json");
            await File.WriteAllTextAsync(legacy, original);
            var fromLegacy = await TftCompSources.LoadAsync(root.FullName, null, Fetch, default);
            Assert.Equal(("chokomkp", "cached"), (fromLegacy.Provider, fromLegacy.Status));
            Assert.Empty(calls);
            var academy = await TftCompSources.LoadAsync(root.FullName, "tftacademy", Fetch, default);
            Assert.Equal(("tftacademy", "live"), (academy.Provider, academy.Status));
            Assert.Equal("tftacademy", Assert.Single(calls));
            Assert.Equal("cached", (await TftCompSources.LoadAsync(root.FullName, "tftacademy", Fetch, default)).Status);
            Assert.Single(calls);
            var path = Assert.Single(root.GetFiles("*tftacademy*")).FullName;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
            var lastGood = await File.ReadAllTextAsync(path);
            var stale = await TftCompSources.LoadAsync(root.FullName, "tftacademy",
                (_, _) => Task.FromResult(new[] { a[0] with { BoardTraitMaps = [], BoardUnits = [] } }), default);
            Assert.Equal("stale", stale.Status);
            Assert.Equal(a[0].Name, Assert.Single(stale.Entries).Name);
            Assert.Equal(lastGood, await File.ReadAllTextAsync(path));
            Assert.Equal(original, await File.ReadAllTextAsync(legacy));
            File.Delete(path);
            var unavailable = await TftCompSources.LoadAsync(root.FullName, "tftacademy",
                (_, _) => Task.FromResult(c), default);
            Assert.Equal("unavailable", unavailable.Status);
            Assert.Empty(unavailable.Entries);
            Assert.False(File.Exists(path));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CancellationNotConvertedIntoFallback() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TftCompSources.LoadAsync(Path.GetTempPath(),
            "chokomkp", (_, _) => Task.FromResult(Array.Empty<TftCompCatalogEntry>()), new CancellationToken(true)));

    [Fact]
    public void SavedSourceAndReviewStatusSurviveJsonRoundTrip()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}", OwlJsonOptions.Default)!;
        Assert.Equal("chokomkp", settings.TftCompSource);
        settings.TftCompSource = "tftacademy";
        Assert.Equal("tftacademy", JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(settings, OwlJsonOptions.Default), OwlJsonOptions.Default)!.TftCompSource);
        var result = new TftAugmentReview("Ready", []) { CompCatalogProvider = "tftacademy", CompCatalogStatus = "stale" };
        var restored = JsonSerializer.Deserialize<TftAugmentReview>(JsonSerializer.Serialize(result, OwlJsonOptions.Default), OwlJsonOptions.Default)!;
        Assert.Equal("tftacademy", restored.CompCatalogProvider);
        Assert.Equal("stale", restored.CompCatalogStatus);
    }
}
