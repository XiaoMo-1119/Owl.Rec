using System.Text.Json;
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

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
