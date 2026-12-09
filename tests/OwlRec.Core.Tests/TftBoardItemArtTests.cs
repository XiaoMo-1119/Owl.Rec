using System.Collections.Concurrent;
using System.Net;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftBoardItemArtTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "owl-board-item-" + Guid.NewGuid().ToString("N"));
    private string Install => Path.Combine(_root, "Plugins", "tft-augments", "catalog-19.1.json");
    private string Cache => Path.Combine(_root, "cache");
    private const string Valid = "DA_InfinityEdge";
    private const string Missing = "TFT_Item_InfinityEdge";
    private const string BadArt = "DA_Jazz19_Emblem";
    private const string Slow = "DA_GargoyleStoneplate_Radiant";
    private const string NotFound = "DA_ArchangelsStaff";
    private const string Index = """
        {"type":"tft-item","data":{
          "DA_InfinityEdge":{"id":"DA_InfinityEdge","image":{"full":"DA_InfinityEdge.png","group":"tft-item"}},
          "DA_Jazz19_Emblem":{"id":"DA_Jazz19_Emblem","image":{"full":"DA_Jazz19_Emblem.png","group":"tft-item"}},
          "DA_GargoyleStoneplate_Radiant":{"id":"DA_GargoyleStoneplate_Radiant","image":{"full":"DA_GargoyleStoneplate_Radiant.png","group":"tft-item"}},
          "DA_ArchangelsStaff":{"id":"DA_ArchangelsStaff","image":{"full":"DA_ArchangelsStaff.png","group":"tft-item"}},
          "DA_Ambiguous":{"id":"DA_Ambiguous","image":{"full":"Other.png","group":"tft-item"}},
          "DA_Other":{"id":"DA_Other","image":{"full":"DA_Other.png","group":"tft-champion"}}
        }}
        """;
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+kFFsAAAAASUVORK5CYII=");

    [Fact]
    public async Task ColdRouteDoesNoNetworkAndWarmsOnlyRequestedOfficialExactIds()
    {
        using var server = new StaticDataDragon();
        using var client = new HttpClient(server);
        var catalog = new TftAugmentCatalog(Install, userCacheDir: Cache, allowUserCache: true);
        Assert.Null(await catalog.CachedBoardItemAsync(Valid, 19, default));
        Assert.False(await catalog.WarmBoardItemArtAsync([Valid], () => true, default, client));
        Assert.Empty(server.Requests);
        Assert.False(Directory.Exists(Cache));

        Directory.CreateDirectory(Path.GetDirectoryName(Install)!);
        File.WriteAllText(Install, "[]");
        Assert.False(await catalog.WarmBoardItemArtAsync([Valid], () => false, default, client));
        Assert.Null(await catalog.CachedBoardItemAsync(Valid, 19, default));
        Assert.Empty(server.Requests);

        Assert.True(await catalog.WarmBoardItemArtAsync([Valid, Valid, Missing, BadArt, "../anything", "DA_Ambiguous", "DA_Other"],
            () => true, default, client));
        const string baseUrl = "https://ddragon.leagueoflegends.com/cdn/" + TftAugmentCatalog.BoardItemArtBuild;
        Assert.Equal(new[] { baseUrl + "/data/en_US/tft-item.json", baseUrl + "/img/tft-item/DA_InfinityEdge.png",
            baseUrl + "/img/tft-item/DA_Jazz19_Emblem.png" }, server.Requests.Order(StringComparer.Ordinal));
        Assert.Equal(Png, await catalog.CachedBoardItemAsync(Valid, 19, default));
        Assert.Null(await catalog.CachedBoardItemAsync(Valid, 18, default));
        Assert.Null(await catalog.CachedBoardItemAsync(Valid, null, default));
        Assert.Null(await catalog.CachedBoardItemAsync(Valid.ToLowerInvariant(), 19, default));
        Assert.Null(await catalog.CachedBoardItemAsync(Missing, 19, default));
        Assert.Null(await catalog.CachedBoardItemAsync(BadArt, 19, default));
        Assert.Null(await catalog.CachedBoardItemAsync("../" + Valid, 19, default));
        Assert.False(await catalog.WarmBoardItemArtAsync([Valid], () => true, default, client));
        Assert.Equal(3, server.Requests.Count);
        Assert.Equal(Png, await new TftAugmentCatalog(Install, userCacheDir: Cache, allowUserCache: true)
            .CachedBoardItemAsync(Valid, 19, default));
        Assert.Null(await new TftAugmentCatalog(Install, userCacheDir: Cache, allowUserCache: false)
            .CachedBoardItemAsync(Valid, 19, default));
        File.Delete(Install);
        Assert.Null(await catalog.CachedBoardItemAsync(Valid, 19, default));
    }

    [Fact]
    public async Task SlowExactIconLoadsAndNotifiesIndependentlyOfTheRest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var server = new StaticDataDragon(async (id, _, ct) =>
        {
            if (id != Slow) return null;
            await Task.Delay(TimeSpan.FromSeconds(5.4), ct); // Real CDN regression was observed at 5.5 seconds.
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) };
        });
        using var client = new HttpClient(server);
        Directory.CreateDirectory(Path.GetDirectoryName(Install)!);
        File.WriteAllText(Install, "[]");
        var catalog = new TftAugmentCatalog(Install, userCacheDir: Cache, allowUserCache: true);
        var committed = new ConcurrentQueue<string>();
        var earlyItem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = catalog.WarmBoardItemArtAsync([Valid, Slow], () => true, timeout.Token, client, id =>
        {
            committed.Enqueue(id);
            if (id == Valid) earlyItem.TrySetResult();
        }, requestedByReview: true);

        await earlyItem.Task.WaitAsync(timeout.Token);
        Assert.Equal(Png, await catalog.CachedBoardItemAsync(Valid, 19, timeout.Token));
        Assert.False(work.IsCompleted);
        Assert.Null(await catalog.CachedBoardItemAsync(Slow, 19, timeout.Token));
        Assert.True(await work);
        Assert.Equal(new[] { Valid, Slow }, committed);
        Assert.Equal(1, server.Requests.Count(url => url.EndsWith(Slow + ".png", StringComparison.Ordinal)));
        Assert.Equal(Png, await catalog.CachedBoardItemAsync(Slow, 19, timeout.Token));
    }

    [Fact]
    public async Task OnlyTransientFailureRetriesOnceAndPermanentPlaceholdersAreNotNotified()
    {
        using var server = new StaticDataDragon((id, attempt, _) =>
            Task.FromResult<HttpResponseMessage?>(id == Valid && attempt == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : id == Slow ? new HttpResponseMessage(HttpStatusCode.GatewayTimeout) : null));
        using var client = new HttpClient(server);
        Directory.CreateDirectory(Path.GetDirectoryName(Install)!);
        File.WriteAllText(Install, "[]");
        var catalog = new TftAugmentCatalog(Install, userCacheDir: Cache, allowUserCache: true);
        var ready = new ConcurrentQueue<string>();
        Assert.True(await catalog.WarmBoardItemArtAsync([Valid, Slow, NotFound, Missing], () => true, default, client, ready.Enqueue));

        Assert.Equal(new[] { Valid }, ready);
        Assert.Equal(2, server.Requests.Count(url => url.EndsWith(Valid + ".png", StringComparison.Ordinal)));
        Assert.Equal(2, server.Requests.Count(url => url.EndsWith(Slow + ".png", StringComparison.Ordinal)));
        Assert.Equal(1, server.Requests.Count(url => url.EndsWith(NotFound + ".png", StringComparison.Ordinal)));
        Assert.DoesNotContain(server.Requests, url => url.EndsWith(Missing + ".png", StringComparison.Ordinal));
        Assert.Null(await catalog.CachedBoardItemAsync(NotFound, 19, default));
        Assert.Null(await catalog.CachedBoardItemAsync(Slow, 19, default));
    }

    [Fact]
    public async Task UpgradeBackfillSelectsOnlyDistinctSet19ArchivedItems()
    {
        Directory.CreateDirectory(_root);
        var db = Path.Combine(_root, "proof.db");
        var repo = new SqliteClipRepository(db);
        ClipRecord Clip(string id, string game, int? set, TftBoardUnit unit) => new()
        {
            Id = id, GameId = game, FilePath = id + ".mp4", CreatedAtUtc = DateTimeOffset.UtcNow,
            Metadata = new() { TftFinalBoard = new TftFinalBoard([unit], set) }
        };
        await repo.InsertClipAsync(Clip("exact", "tft", 19, new("DA_Bard19", 2, [Valid, Valid])));
        await repo.InsertClipAsync(Clip("older", "tft", 18, new("TFT18_Someone", 1, ["DA_Old"])));
        await repo.InsertClipAsync(Clip("foreign", "lol", 19, new("DA_Bard19", 2, ["DA_Foreign"])));
        await repo.InsertClipAsync(Clip("unknown", "tft", null, new("SomeUnit", 1, ["DA_Unknown"])));
        await repo.InsertClipAsync(Clip("gone", "tft", 19, new("DA_Bard19", 2, ["DA_Trash"])));
        Assert.True(await repo.SoftDeleteClipAsync("gone", DateTimeOffset.UtcNow));
        Assert.Equal(new[] { Valid }, await repo.GetRecentTftBoardItemIdsAsync(default));

        await repo.InsertClipAsync(Clip("opened", "tft", 19, new("DA_Alune19", 2, ["DA_BlueBuff"])));
        var opened = await repo.GetRecentTftBoardArtIdsAsync(default, "opened");
        Assert.Equal(new[] { "DA_Alune19" }, opened.Champions);
        Assert.Equal(new[] { "DA_BlueBuff" }, opened.Items);
        var unavailable = await repo.GetRecentTftBoardArtIdsAsync(default, "gone");
        Assert.Empty(unavailable.Champions);
        Assert.Empty(unavailable.Items);
    }

    private sealed class StaticDataDragon(
        Func<string, int, CancellationToken, Task<HttpResponseMessage?>>? simulate = null) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Requests { get; } = new();
        private readonly ConcurrentDictionary<string, int> _attempts = new(StringComparer.Ordinal);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Enqueue(request.RequestUri!.AbsoluteUri);
            var id = Path.GetFileNameWithoutExtension(request.RequestUri.AbsolutePath);
            var attempt = _attempts.AddOrUpdate(id, 1, (_, previous) => previous + 1);
            if (simulate is not null && await simulate(id, attempt, ct) is { } response) return response;
            HttpContent? content = request.RequestUri.AbsolutePath.EndsWith("tft-item.json", StringComparison.Ordinal)
                ? new StringContent(Index) : request.RequestUri.AbsolutePath.EndsWith(Valid + ".png", StringComparison.Ordinal)
                ? new ByteArrayContent(Png) : request.RequestUri.AbsolutePath.EndsWith(BadArt + ".png", StringComparison.Ordinal)
                ? new ByteArrayContent(new byte[44]) : null;
            return content is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    public void Dispose()
    {
        using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "proof.db"), Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
        }.ToString());
        SqliteConnection.ClearPool(pool);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
