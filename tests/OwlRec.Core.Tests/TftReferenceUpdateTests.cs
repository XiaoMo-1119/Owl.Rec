using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftReferenceUpdateTests
{
    private const string Patch = "16.24";
    [Fact]
    public async Task HostSettingsCheckAndReplayUseSameSignedPackWithoutReplacingTheInstalledModule()
    {
        using var area = new Area();
        using var feed = new Feed();
        using var http = new HttpClient(feed);
        var paths = new AppPaths(Path.Combine(area.Dir, "data"), Path.Combine(area.Dir, "unused"), Path.Combine(area.Dir, "Helper"));
        Directory.CreateDirectory(paths.TftAugmentPluginDir);
        var dll = File.ReadAllBytes(typeof(Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
        var sha = Convert.ToHexString(SHA256.HashData(dll));
        File.WriteAllBytes(paths.TftAugmentPluginDllPath, dll);
        File.WriteAllBytes(paths.TftAugmentPluginManifestPath, JsonSerializer.SerializeToUtf8Bytes(
            new TftPluginManifest("2.10.21", Path.GetFileName(paths.TftAugmentPluginDllPath), dll.Length, sha, null), OwlJsonOptions.Default));
        File.WriteAllText(paths.TftAugmentCatalogPath, "[]");
        var repo = new SqliteClipRepository(paths.DatabasePath);
        var choice = new TftAugmentChoice("Recorded", "Recorded description", 42) { CatalogId = "DA_A" };
        foreach (var (id, patch) in new[] { ("exact", Patch), ("legacy", (string?)null) })
        {
            await repo.InsertClipAsync(new ClipRecord { Id = id, GameId = "tft", Metadata = new()
            {
                TftFinalBoard = new([new("DA_C", 2, [])], 19) { GamePatch = patch }
            } });
            await repo.QueueTftAugmentReviewAsync(id);
            await repo.SaveTftAugmentReviewAsync(id, new("Ready", [new("3-2", 35,
                [new(1, choice, [new("Recorded", null, 40)])], choice)]), default);
        }
        var catalog = new TftAugmentCatalog(paths.TftAugmentCatalogPath, paths.LegacyTftAugmentCatalogPath, paths.TftCacheDir,
            http, "2.10.21", true, sha);
        var helperUpdater = new TftReviewToolUpdater(catalog, area.Dir, http, []); // separate native channel stays offline
        var idle = true;
        await using var host = new OwlRecOrchestrator(paths, catalog, helperUpdater, _ => idle, referenceFeed: http, referenceTestPublicKey: feed.Key);
        var changes = new List<(int, string, int)>();
        host.TftReferenceChanged += (s, p, r) => changes.Add((s, p, r));
        Assert.Null(await host.GetTftReferenceDataStatusAsync());
        host.ActivateInstalledTftPlugin();
        host.CurrentSettings.Language = "en";
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.Null(await host.GetTftReferenceAsync(19, Patch)); // view/cache-only, no HTTP
        var missing = Assert.IsType<TftReferenceDataStatus>(await host.GetTftReferenceDataStatusAsync());
        Assert.Equal("missing", missing.State);
        Assert.Empty(missing.Revisions);
        Assert.Empty(feed.Requests);
        for (var revision = 1; revision <= 2; revision++)
        {
            feed.Set(revision);
            await host.CheckTftReviewToolUpdateAsync(); // same method as the real Settings button
            await host.ReferenceWork;
            var pack = await host.GetTftReferenceAsync(19, Patch);
            Assert.NotNull(pack);
            Assert.Equal(revision, pack.Revision);
            var summary = Assert.IsType<TftReferenceDataStatus>(await host.GetTftReferenceDataStatusAsync());
            Assert.Equal("updated", summary.State);
            Assert.Equal(new(19, Patch, revision), Assert.Single(summary.Revisions));
            Assert.Equal($"Trait {revision}", Assert.Single(pack.Traits).Locales["en"].Description);
            Assert.Equal($"Champion {revision}", Assert.Single(pack.Champions).Locales["zh-TW"].Name);
            var round = Assert.Single((await host.GetEnrichedTftAugmentReviewAsync("exact"))!.Rounds);
            Assert.Equal($"Augment {revision}", round.Selected!.Name);
            Assert.Equal($"Details {revision}", round.Selected.Description);
            Assert.Equal(42, round.Selected.OffsetSeconds);
            Assert.Equal("Recorded", Assert.Single(Assert.Single(round.Slots).Replacements).Name); // missing stable ID
            Assert.Equal("Recorded", Assert.Single((await repo.GetTftAugmentReviewAsync("exact"))!.Rounds).Selected!.Name);
            Assert.Equal("Recorded", Assert.Single((await host.GetEnrichedTftAugmentReviewAsync("legacy"))!.Rounds).Selected!.Name);
            Assert.Null(await host.GetTftReferenceAsync(19, null));
            Assert.Null(await host.GetTftReferenceAsync(19, "16.23"));
        }
        Assert.Equal([(19, Patch, 1), (19, Patch, 2)], changes);
        var before = feed.Requests.Count;
        idle = false;
        await host.CheckTftReviewToolUpdateAsync();
        await host.ReferenceWork;
        var deferred = Assert.IsType<TftReferenceDataStatus>(await host.GetTftReferenceDataStatusAsync());
        Assert.Equal("deferred", deferred.State);
        Assert.Equal(new(19, Patch, 2), Assert.Single(deferred.Revisions));
        Assert.Equal(before, feed.Requests.Count);

        idle = true;
        feed.Set(3, "signature");
        await host.CheckTftReviewToolUpdateAsync();
        await host.ReferenceWork;
        var rejected = Assert.IsType<TftReferenceDataStatus>(await host.GetTftReferenceDataStatusAsync());
        Assert.Equal("unavailable", rejected.State);
        Assert.Equal(new(19, Patch, 2), Assert.Single(rejected.Revisions));
        Assert.Equal([(19, Patch, 1), (19, Patch, 2)], changes);
        Assert.All(feed.Requests, u => Assert.StartsWith(TftReferenceStore.Feed + "sets/19/patches/16.24/", u));
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths.TftAugmentPluginDllPath))));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("unknown-field")]
    [InlineData("markup")]
    [InlineData("body-digest")]
    [InlineData("wrong-scope")]
    [InlineData("oversized")]
    [InlineData("redirect")]
    [InlineData("same-revision")]
    [InlineData("older")]
    public async Task RejectAndKeepLastVerifiedThroughOfflineRestart(string fault)
    {
        using var area = new Area();
        using var feed = new Feed();
        using var http = new HttpClient(feed);
        TftReferenceStore Make() => new(area.Dir, () => true, http, feed.Key);
        var store = Make();
        feed.Set(4);
        Assert.Equal(TftReferenceUpdate.Updated, await store.RefreshAsync(19, Patch, () => true, default));
        feed.Set(fault == "older" ? 3 : fault == "same-revision" ? 4 : 5, fault);
        Assert.Equal(TftReferenceUpdate.Rejected, await store.RefreshAsync(19, Patch, () => true, default));
        var requests = feed.Requests.Count;
        Assert.Equal(4, Make().Get(19, Patch)?.Revision); // reopen from disk; no source, key or locale guessing
        Assert.Equal(requests, feed.Requests.Count);
        Assert.Empty(Directory.EnumerateFiles(area.Dir, ".incoming-*"));
        Assert.Empty(Directory.EnumerateFiles(area.Dir, "*.dll"));
    }

    [Fact]
    public async Task ACorruptedLocalEnvelopeCanSelfRepairAtTheSignedFloorWithoutReinstalling()
    {
        using var area = new Area(); using var feed = new Feed(); using var http = new HttpClient(feed);
        TftReferenceStore Make() => new(area.Dir, () => true, http, feed.Key);
        feed.Set(8);
        Assert.Equal(TftReferenceUpdate.Updated, await Make().RefreshAsync(19, Patch, () => true, default));
        File.WriteAllBytes(Assert.Single(Directory.EnumerateFiles(area.Dir, "*.owldata")), [0, 10]);
        // The independently signed floor survives damage to either the body or header.
        Assert.Null(Make().Get(19, Patch));
        feed.Set(7);
        Assert.Equal(TftReferenceUpdate.Rejected, await Make().RefreshAsync(19, Patch, () => true, default));
        feed.Set(8);
        Assert.Equal(TftReferenceUpdate.Updated, await Make().RefreshAsync(19, Patch, () => true, default));
        Assert.Equal(8, Make().Get(19, Patch)!.Revision);
    }

    [Fact]
    public async Task NoConsentOrAmbiguousScopeNoNetworkAndInstallRacePublishesNothing()
    {
        using var area = new Area();
        using var feed = new Feed();
        using var http = new HttpClient(feed);
        bool consent = false;
        var store = new TftReferenceStore(Path.Combine(area.Dir, "cache"), () => consent, http, feed.Key);
        Assert.Equal(TftReferenceUpdate.Unavailable, await store.RefreshAsync(19, Patch, () => true, default));
        consent = true;
        Assert.Equal(TftReferenceUpdate.Unavailable, await store.RefreshAsync(19, "../16.24", () => true, default));
        Assert.Equal(TftReferenceUpdate.Deferred, await store.RefreshAsync(19, Patch, () => false, default));
        Assert.Empty(feed.Requests);
        feed.Set(1);
        feed.OnPayload = () => consent = false;
        Assert.Equal(TftReferenceUpdate.Deferred, await store.RefreshAsync(19, Patch, () => true, default));
        Assert.Null(store.Get(19, Patch));
        Assert.False(Directory.Exists(Path.Combine(area.Dir, "cache")));
    }

    [Theory]
    [InlineData("""{"gameVersion":"16.24.1.7091"}""", "{}", Patch)]
    [InlineData("{}", """{"game_version":"19.1.0.6056524"}""", "19.1")]
    [InlineData("""{"gameVersion":"16.24.1"}""", """{"gameVersion":"19.1"}""", null)]
    [InlineData("""{"gameVersion":"16.24oops"}""", "{}", null)]
    [InlineData("""{"gameVersion":"016.24"}""", "{}", null)]
    [InlineData("""{"gameVersion":"rls-19.1.0.6110175.Set19.Shipping.live.windows.client"}""", "{}", "19.1")]
    [InlineData("""{"gameVersion":"rls-19.1.0.6110175.Set18.Shipping.live.windows.client"}""", "{}", null)]
    [InlineData("""{"gameVersion":"rls-19.1.0.6110175.Set19.Shipping.pbe.windows.client"}""", "{}", null)]
    [InlineData("""{"setCoreName":"TFTSet19","version":"16.24"}""", "{}", null)]
    public void PatchOnlyFromExplicitUnambiguousRecordedVersion(string root, string stats, string? expected)
    {
        using var a = JsonDocument.Parse(root);
        using var b = JsonDocument.Parse(stats);
        Assert.Equal(expected, RecordedTftGamePatch.Read(a.RootElement, b.RootElement, 19));
    }

    internal sealed class Feed : HttpMessageHandler
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public byte[] Key => _key.ExportSubjectPublicKeyInfo();
        public List<string> Requests { get; } = [];
        public Action? OnPayload { get; set; }
        private byte[] _manifest = [], _sig = [], _body = [];
        private string _fault = "";
        public void Set(int rev, string fault = "")
        {
            _fault = fault;
            static object I18n(object v) => new Dictionary<string, object> { ["en"] = v, ["zh-TW"] = v, ["zh-CN"] = v };
            _body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, channel = TftReferenceProtocol.Channel, setNumber = 19, gamePatch = Patch, revision = rev,
                traits = new[] { new { id = "DA_T", locales = I18n(new { description = $"Trait {rev}", breakpoints = new[] { 2, 4 } }) } },
                champions = new[] { new { id = "DA_C", locales = I18n(new { name = $"Champion {rev}", description = "Ability" }) } },
                augments = new[] { new { id = "DA_A", locales = I18n(new { name = $"Augment {rev}",
                    description = fault == "same-revision" ? "Changed bytes" : fault == "markup" ? "<img>" : $"Details {rev}" }) } }
            });
            if (fault == "unknown-field") _body = [.. "{\"code\":\"bad\","u8.ToArray(), .. _body[1..]];
            _manifest = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, channel = TftReferenceProtocol.Channel,
                setNumber = 19, gamePatch = fault == "wrong-scope" ? "16.23" : Patch, revision = rev, size = _body.Length,
                sha256 = Convert.ToHexString(SHA256.HashData(_body)) });
            _sig = _key.SignData(_manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (fault == "signature") _sig[0] ^= 1;
            if (fault == "body-digest") _body[0] ^= 1;
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var url = req.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            var part = url.Split('/')[^1];
            if (part == "catalog.json") OnPayload?.Invoke();
            var response = new HttpResponseMessage(_fault == "redirect" ? HttpStatusCode.Found : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(part switch { "manifest.json" => _manifest, "manifest.sig" => _sig, "catalog.json" => _body,
                    _ => throw new InvalidDataException("unexpected route") })
            };
            if (_fault == "oversized") response.Content.Headers.ContentLength = long.MaxValue;
            return Task.FromResult(response);
        }
        protected override void Dispose(bool disposing) { if (disposing) _key.Dispose(); base.Dispose(disposing); }
    }

    private sealed class Area : IDisposable
    {
        private readonly string _base = Path.GetFullPath(Path.GetTempPath());
        public string Dir { get; }
        public Area() { Dir = Path.Join(_base, $"owl-reference-test-{Guid.NewGuid():N}"); Directory.CreateDirectory(Dir); }
        public void Dispose()
        {
            using var con = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(Dir, "data", "owlrec.db"), Pooling = true, Mode = SqliteOpenMode.ReadWriteCreate }.ToString());
            SqliteConnection.ClearPool(con);
            if (Path.GetDirectoryName(Path.GetFullPath(Dir)) == _base.TrimEnd(Path.DirectorySeparatorChar) &&
                !File.GetAttributes(Dir).HasFlag(FileAttributes.ReparsePoint))
                try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }
}
