using System.Text.Json;
using System.Collections.Concurrent;
using System.Net;
using OwlRec.Core.Games;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftCachedBoardArtTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "owl-board-art-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+kFFsAAAAASUVORK5CYII=");
    private const string Id = "DA_Annie19";
    private string Plugin => Path.Combine(_root, "Plugins", "tft-augments");
    private string Cache => Path.Combine(_root, "cache");
    private TftAugmentCatalog Catalog(bool useCache = true) =>
        new(Path.Combine(Plugin, "catalog-19.1.json"), userCacheDir: Cache, allowUserCache: useCache);

    private void Seed(string? image = null)
    {
        Directory.CreateDirectory(Plugin);
        File.WriteAllText(Path.Combine(Plugin, "catalog-19.1.json"), "[]");
        File.WriteAllText(Path.Combine(Plugin, "champions-19.1.json"), JsonSerializer.Serialize(new[]
        { new TftChampionInfo(Id, "Annie", 3, "en_US", image ?? Id + "_Splash.png") }));
    }
    private static void Save(string dir, string file, byte[] data)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, file), data);
    }

    [Fact]
    public async Task KnownExactIdCanUseAlreadyCachedSetPortraitOrAuthorizedSplashOnly()
    {
        Seed();
        var oldDir = Path.Combine(Plugin, "champ-icons");
        var squareDir = Path.Combine(Cache, "planner-portraits-16.23.1");
        var splash = Png.Concat(new byte[] { 7 }).ToArray(); // distinct fixture, same PNG
        Save(oldDir, Id + "_Splash.png", splash);
        var c = Catalog();
        Assert.Equal(splash, await c.CachedBoardPortraitAsync(Id, 19, default));
        Save(squareDir, Id + ".png", Png);
        Assert.Equal(Png, await c.CachedBoardPortraitAsync(Id, 19, default));
        Assert.Equal(splash, await Catalog(false).CachedBoardPortraitAsync(Id, 19, default));
        Assert.Null(await c.CachedBoardPortraitAsync(Id, 18, default));
        Assert.Null(await c.CachedBoardPortraitAsync(Id, null, default));
        Assert.Null(await c.CachedBoardPortraitAsync("Annie", 19, default));
        Assert.Null(await c.CachedBoardPortraitAsync("../" + Id, 19, default));
        Save(squareDir, "DA_Bard19.png", Png);
        Assert.Null(await c.CachedBoardPortraitAsync("DA_Bard19", 19, default));
        File.Delete(Path.Combine(Plugin, "catalog-19.1.json"));
        Assert.Null(await c.CachedBoardPortraitAsync(Id, 19, default));
    }

    [Fact]
    public async Task ColdMissDoesNotCreateCacheDirectoriesOrGuessFromForeignFilename()
    {
        Seed("DA_Bard19.png");
        Save(Path.Combine(Plugin, "champ-icons"), "DA_Bard19.png", Png);
        var c = Catalog();
        Assert.Null(await c.CachedBoardPortraitAsync(Id, 19, default));
        Assert.Null(await c.CachedBoardTraitAsync("trait.png", default));
        Assert.False(Directory.Exists(Cache));
        var dir = Path.Combine(Cache, "trait-icons");
        Save(dir, "trait.png", Png);
        Assert.Equal(Png, await c.CachedBoardTraitAsync("trait.png", default));
        Save(dir, "not-image.png", new byte[500]);
        Assert.Null(await c.CachedBoardTraitAsync("not-image.png", default));
        Assert.Null(await c.CachedBoardTraitAsync("../trait.png", default));
        Assert.Null(await c.CachedBoardTraitAsync("C:\\secret.png", default));
        Assert.Null(await c.CachedBoardTraitAsync("trait.png\n", default));
        Assert.Null(await Catalog(false).CachedBoardTraitAsync("trait.png", default));
        File.Delete(Path.Combine(Plugin, "catalog-19.1.json"));
        Assert.Null(await c.CachedBoardTraitAsync("trait.png", default));
    }

    [Fact]
    public async Task SavedBoardWarmsOnlyPinnedOfficialSquareAndReportsExactNewId()
    {
        Seed();
        var legacySplash = Png.Concat(new byte[] { 7 }).ToArray();
        Save(Path.Combine(Plugin, "champ-icons"), Id + "_Splash.png", legacySplash);
        var c = Catalog();
        var paths = new ConcurrentBag<string>();
        using var client = new HttpClient(new CdnStub(uri =>
        {
            Assert.Equal("ddragon.leagueoflegends.com", uri.Host);
            paths.Add(uri.AbsolutePath);
            if (uri.AbsolutePath.EndsWith("/tft-champion.json", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"type":"tft-champion","version":"16.24.1","data":{
                           "DA_Annie19":{"id":"DA_Annie19","image":{"group":"tft-champion","icon":"DA_Annie19.png"}},
                           "DA_Bard19":{"id":"DA_Bard19","image":{"group":"tft-champion","icon":"DA_Annie19.png"}},
                           "DA_18_Kayle":{"id":"DA_18_Kayle","image":{"group":"tft-champion","icon":"DA_18_Kayle.png"}}}}
                        """),
                };
            }
            Assert.EndsWith("/img/tft-champion/DA_Annie19.png", uri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) };
        }));
        Assert.Equal(legacySplash, await c.CachedBoardPortraitAsync(Id, 19, default));
        Assert.Empty(await c.WarmBoardPortraitsAsync([Id], () => false, default, client));
        Assert.Empty(await Catalog(false).WarmBoardPortraitsAsync([Id], () => true, default, client));
        Assert.Empty(paths);
        Assert.Equal(new[] { Id }, await c.WarmBoardPortraitsAsync([Id, Id, "DA_Bard19", "DA_18_Kayle", "../unknown"], () => true, default, client));
        Assert.Equal(2, paths.Count);
        Assert.All(paths, path => Assert.StartsWith("/cdn/16.24.1/", path));
        Assert.Equal(Png, await c.CachedBoardPortraitAsync(Id, 19, default));
        Assert.Null(await c.CachedBoardPortraitAsync("DA_Bard19", 19, default));
        Assert.Null(await c.CachedBoardPortraitAsync("DA_18_Kayle", 19, default));
        Assert.Null(await c.CachedBoardPortraitAsync(Id, 18, default));
        Assert.Empty(await c.WarmBoardPortraitsAsync([Id], () => true, default, client));
        Assert.Equal(2, paths.Count);
        File.Delete(Path.Combine(Plugin, "catalog-19.1.json"));
        Assert.Null(await c.CachedBoardPortraitAsync(Id, 19, default));
    }

    [Theory]
    [InlineData(null, false, false, true)]
    [InlineData("tft", false, false, false)]
    [InlineData("tft", true, false, true)]
    [InlineData("tft", true, true, false)]
    [InlineData("lol", true, false, false)]
    [InlineData(null, true, true, false)]
    public void OnlyExplicitTftReviewCanWarmInTheLobbyAndNeverWhileRecording(
        string? gameId, bool poppedOpen, bool active, bool expected) =>
        Assert.Equal(expected, TftBoardArtWarmPolicy.CanRun(gameId, poppedOpen, active));

    private sealed class CdnStub(Func<Uri, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(response(request.RequestUri!));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
