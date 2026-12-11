using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftCompRefreshTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("owl_comp_refresh_");
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-09T06:00:00Z");

    [Fact]
    public async Task ConditionalRequestsCoalesceAndVerificationSurvivesRestart()
    {
        var change = new DateTimeOffset(2026, 12, 8, 22, 0, 0, TimeSpan.Zero);
        var handler = new ScriptedHandler((r, n, _) =>
        {
            Assert.True(r.Headers.CacheControl!.NoCache);
            if (n == 1)
            {
                var res = Body("""{"ids":["one","two","three","four"]}""");
                res.Headers.ETag = new EntityTagHeaderValue("\"fixture\"");
                res.Content.Headers.LastModified = change;
                return Task.FromResult(res);
            }
            Assert.Equal("\"fixture\"", Assert.Single(r.Headers.IfNoneMatch).Tag);
            Assert.Equal(change, r.Headers.IfModifiedSince);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });

        using var http = new HttpClient(handler);
        var cache = new TftCompRefreshCache(http, () => _now);
        var initial = await Load(cache, TftCompSources.Academy);
        Assert.Equal("live", initial.Status);
        Assert.Equal(_now, initial.CheckedAtUtc);
        Assert.Equal(_now, initial.VerifiedAtUtc);

        _now += TimeSpan.FromSeconds(30);
        Assert.Equal("cached", (await Load(cache, TftCompSources.Academy)).Status);
        Assert.Equal(1, handler.Calls);

        _now += TimeSpan.FromSeconds(40);
        cache = new TftCompRefreshCache(http, () => _now);
        var requests = Enumerable.Range(0, 4).Select(_ => Load(cache, TftCompSources.Academy)).ToArray();
        var verified = await Task.WhenAll(requests);
        Assert.Equal(2, handler.Calls);
        Assert.Single(verified, s => s.Status == "live");
        Assert.All(verified, s =>
        {
            Assert.Equal(4, s.Entries.Length);
            Assert.Equal(_now, s.VerifiedAtUtc);
        });
        _now += TimeSpan.FromMinutes(10);
        Assert.Equal("cached", (await Load(cache, TftCompSources.Academy, manual: false)).Status);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("{bad json")]
    [InlineData("{\"ids\":[\"one\",\"two\",\"three\",\"four\"],\"partial\":true}")]
    [InlineData("{\"ids\":[\"one\"]}")]
    [InlineData("{\"ids\":[\"old\"],\"set\":18}")]
    public async Task InvalidPartialReducedOrWrongSetDoesNotReplaceHealthyBundle(string badPayload)
    {
        using var http = new HttpClient(new ScriptedHandler((_, n, _) => Task.FromResult(Body(n == 1
            ? """{"ids":["one","two","three","four"]}""" : badPayload))));
        var cache = new TftCompRefreshCache(http, () => _now);
        var live = await Load(cache, TftCompSources.Academy);
        _now += TimeSpan.FromMinutes(2);
        var failed = await Load(cache, TftCompSources.Academy);

        Assert.Equal("stale", failed.Status);
        Assert.Equal(live.Entries.Select(e => e.Id), failed.Entries.Select(e => e.Id));
        Assert.Equal(_now, failed.CheckedAtUtc);
        Assert.Equal(live.VerifiedAtUtc, failed.VerifiedAtUtc);

        var restarted = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Academy);
        Assert.Equal("stale", restarted.Status);
        Assert.Equal(live.VerifiedAtUtc, restarted.VerifiedAtUtc);
        Assert.Equal(4, restarted.Entries.Length);
    }

    [Fact]
    public async Task OldParsedAcademySnapshotNeedsFullBodyButStillWorksOffline()
    {
        var v3 = Path.Combine(_root.FullName, "comps-s19-tftacademy-v3.json");
        await File.WriteAllTextAsync(v3, JsonSerializer.Serialize(new
        {
            provider = TftCompSources.Academy, set = 19,
            entries = Parse(TftCompSources.Academy, """{"ids":["old"]}"""),
            verifiedAtUtc = _now, retryAtUtc = _now.AddMinutes(1),
            eTag = "\"old-parse\"", lastModifiedUtc = _now.AddHours(-1)
        }, OwlJsonOptions.Default));
        var handler = new ScriptedHandler((request, n, _) =>
        {
            Assert.Empty(request.Headers.IfNoneMatch);
            Assert.Null(request.Headers.IfModifiedSince);
            return Task.FromResult(n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Body("""{"ids":["old","set-19-pentakayle"]}"""));
        });
        using var http = new HttpClient(handler);
        var fallback = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Academy, manual: false);
        Assert.Equal("stale", fallback.Status);
        Assert.Equal("old", Assert.Single(fallback.Entries).Id);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("stale", (await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Academy)).Status);
        Assert.Equal(1, handler.Calls);
        _now += TimeSpan.FromMinutes(3);
        var refreshed = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Academy);
        Assert.Equal("live", refreshed.Status);
        Assert.Contains(refreshed.Entries, e => e.Id == "set-19-pentakayle");
    }

    [Fact]
    public async Task CompleteChokoPublicationMayReplaceLargerLegacySnapshot()
    {
        var v3 = Path.Combine(_root.FullName, "comps-s19-chokomkp-v3.json");
        var old = ParseChoko(ChokoBundle(177));
        // Existing v1.0.10 snapshots have no provider publication timestamp.
        await File.WriteAllTextAsync(v3, JsonSerializer.Serialize(new
        {
            provider = TftCompSources.Choko, set = 19, entries = old,
            verifiedAtUtc = _now.AddMinutes(-20), failed = true
        }, OwlJsonOptions.Default));
        using var http = new HttpClient(new ScriptedHandler((_, _, _) => Task.FromResult(Body(ChokoBundle(130)))));
        var refreshed = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Choko);
        Assert.Equal("live", refreshed.Status);
        Assert.Equal(130, refreshed.Entries.Length);
        Assert.Equal(_now, refreshed.VerifiedAtUtc);

        var restarted = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Choko);
        Assert.Equal("cached", restarted.Status);
        Assert.Equal(130, restarted.Entries.Length);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("cursor")]
    [InlineData("schema")]
    [InlineData("wrong-set")]
    [InlineData("broken-board")]
    [InlineData("duplicate")]
    [InlineData("same-publication")]
    [InlineData("older-publication")]
    [InlineData("short-body")]
    [InlineData("bad-json")]
    [InlineData("empty")]
    public async Task ChokoRejectsIncompleteInvalidOrOlderPublications(string variant)
    {
        using var http = new HttpClient(new ScriptedHandler((_, n, _) =>
        {
            if (n == 1) return Task.FromResult(Body(ChokoBundle(4)));
            var complete = ChokoBundle(2, publishedAt: "2026-12-09T05:00:00+00:00");
            var response = Body(variant switch
            {
                "partial" => complete.Insert(1, "\"partial\":true,"),
                "cursor" => complete.Insert(1, "\"nextCursor\":\"more\","),
                "schema" => complete.Replace("site@1", "site@2"),
                "wrong-set" => complete.Replace("\"set\":19", "\"set\":18"),
                "broken-board" => complete.Replace("\"plant\":\"idol\"", "\"key\":\"unknown\""),
                "duplicate" => complete.Replace("s19_fixture_1", "s19_fixture_0"),
                "same-publication" => ChokoBundle(2),
                "older-publication" => ChokoBundle(2, publishedAt: "2026-12-09T03:00:00+00:00"),
                "bad-json" => complete[..^1],
                "empty" => ChokoBundle(0),
                _ => complete
            });
            if (variant == "short-body") response.Content.Headers.ContentLength += 10;
            return Task.FromResult(response);
        }));
        var live = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Choko);
        Assert.Equal("live", live.Status);
        _now += TimeSpan.FromMinutes(2);
        // The publication timestamp must survive a restart.
        var fallback = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Choko);
        Assert.Equal("stale", fallback.Status);
        Assert.Equal(live.Entries.Select(e => e.Id), fallback.Entries.Select(e => e.Id));
        Assert.Equal(live.VerifiedAtUtc, fallback.VerifiedAtUtc);
    }

    [Fact]
    public async Task RetryAfterAndMinimumIntervalAreSourceIndependent()
    {
        var attempts = 0;
        using var http = new HttpClient(new ScriptedHandler((r, _, _) =>
        {
            if (r.RequestUri!.Host == "tftacademy.com" && ++attempts == 1)
            {
                var res = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                res.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
                return Task.FromResult(res);
            }
            return Task.FromResult(Body(r.RequestUri!.Host == "tftacademy.com"
                ? """{"ids":["valid"]}""" : ChokoBundle(1)));
        }));
        var cache = new TftCompRefreshCache(http, () => _now);
        var denied = await Load(cache, TftCompSources.Academy);
        Assert.Equal("unavailable", denied.Status);
        Assert.Null(denied.VerifiedAtUtc);
        Assert.Equal("live", (await Load(cache, TftCompSources.Choko)).Status);
        _now += TimeSpan.FromMinutes(9);
        cache = new TftCompRefreshCache(http, () => _now);
        Assert.Equal("unavailable", (await Load(cache, TftCompSources.Academy)).Status);
        Assert.Equal(1, attempts);
        _now += TimeSpan.FromMinutes(2);
        Assert.Equal("live", (await Load(cache, TftCompSources.Academy)).Status);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task ChangedCompleteResponseReplacesOnlyThatSourcesCatalog()
    {
        using var http = new HttpClient(new ScriptedHandler((r, n, _) => Task.FromResult(Body(
            r.RequestUri!.Host == "tftacademy.com"
                ? n == 1 ? """{"ids":["academy-old"]}""" : """{"ids":["academy-new"]}"""
                : ChokoBundle(1)))));
        var cache = new TftCompRefreshCache(http, () => _now);
        Assert.Equal("academy-old", Assert.Single((await Load(cache, TftCompSources.Academy)).Entries).Id);
        Assert.Equal("s19_fixture_0", Assert.Single((await Load(cache, TftCompSources.Choko)).Entries).Id);
        _now += TimeSpan.FromMinutes(1);
        var updated = await Load(cache, TftCompSources.Academy);
        Assert.Equal("live", updated.Status);
        Assert.Equal("academy-new", Assert.Single(updated.Entries).Id);
        var restart = new TftCompRefreshCache(http, () => _now);
        Assert.Equal("s19_fixture_0", Assert.Single((await Load(restart, TftCompSources.Choko, manual: false)).Entries).Id);
        Assert.Equal("academy-new", Assert.Single((await Load(restart, TftCompSources.Academy, manual: false)).Entries).Id);
    }

    [Fact]
    public async Task CallerCancellationDoesNotPublishOrPersistADownload()
    {
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(new ScriptedHandler((_, _, _) =>
        {
            cts.Cancel();
            return Task.FromResult(Body("""{"ids":["canceled"]}"""));
        }));
        var cache = new TftCompRefreshCache(http, () => _now);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.LoadAsync(_root.FullName, TftCompSources.Academy,
            json => Parse(TftCompSources.Academy, json), true, cts.Token));
        Assert.Empty(_root.GetFiles());
    }

    [Fact]
    public async Task TimeoutDoesNotInventVerificationForMigratedCache()
    {
        var v2 = Path.Combine(_root.FullName, "comps-s19-tftacademy-v2.json");
        await File.WriteAllTextAsync(v2,
            JsonSerializer.Serialize(Parse(TftCompSources.Academy, """{"ids":["legacy"]}"""), OwlJsonOptions.Default));
        using var http = new HttpClient(new ScriptedHandler((_, _, _) =>
            throw new TaskCanceledException("Timed out without cancellation by caller.")));
        var cache = new TftCompRefreshCache(http, () => _now);
        var result = await Load(cache, TftCompSources.Academy);
        Assert.Equal("stale", result.Status);
        Assert.Equal("legacy", Assert.Single(result.Entries).Id);
        Assert.Null(result.VerifiedAtUtc);
        Assert.Equal(_now, result.CheckedAtUtc);
        Assert.True(File.Exists(v2));
    }

    [Fact]
    public async Task Unsolicited304CannotCreateOrMarkCacheFresh()
    {
        using var http = new HttpClient(new ScriptedHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified))));
        var result = await Load(new TftCompRefreshCache(http, () => _now), TftCompSources.Academy);
        Assert.Equal("unavailable", result.Status);
        Assert.Null(result.VerifiedAtUtc);
        Assert.Empty(result.Entries);
    }

    private Task<TftCompCatalogResult> Load(TftCompRefreshCache cache, string provider, bool manual = true) =>
        cache.LoadAsync(_root.FullName, provider,
            json => provider == TftCompSources.Choko ? ParseChoko(json) : Parse(provider, json), manual, default);

    private static TftCompCatalogEntry[] ParseChoko(string json) =>
        TftAugmentCatalog.ParseChokoMkpSiteDataJson(json)?.Comps.ToArray() ?? [];

    private static string ChokoBundle(int count, string publishedAt = "2026-12-09T04:00:00+00:00")
    {
        var comps = string.Join(",", Enumerable.Range(0, count).Select(i => $$$$"""
            {"id":"s19_fixture_{{{{i}}}}","name":"Fixture {{{{i}}}}","boards":{"lv8":{"units":[{"key":"Jax"},{"plant":"idol"}]}}}
            """));
        return $$"""
            {"schema":"choko-lab/site@1","patch":{"set":19},"times":{"publishedAt":"{{publishedAt}}"},
             "gamedata":{"champions":[{"key":"Jax","traits":["Bodyguard"]}],"traits":[{"key":"Bodyguard"}]},
             "comps":[{{comps}}]}
            """;
    }

    private static HttpResponseMessage Body(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
    };

    private static TftCompCatalogEntry[] Parse(string provider, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var set = doc.RootElement.TryGetProperty("set", out var value) ? value.GetInt32() : 19;
        return doc.RootElement.GetProperty("ids").EnumerateArray()
            .Select(id =>
            {
                var key = id.GetString()!;
                return new TftCompCatalogEntry(key, key, "A", set, ["Jax"],
                    [new() { ["Bodyguard"] = 2 }], [["Jax"]], false, null, provider);
            }).ToArray();
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, Interlocked.Increment(ref _calls), cancellationToken);
    }

    public void Dispose() => _root.Delete(true);
}
