using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftReviewToolUpdaterTests
{
    [Theory]
    [InlineData(false, true, true, "notInstalled")]
    [InlineData(true, false, true, "unavailable")]
    [InlineData(true, true, false, "unavailable")]
    public async Task NoTrustOrOptInMakesNoRequests(bool installed, bool key, bool ordinaryToken, string expected)
    {
        using var area = new Fixtures(installed, ordinaryToken);
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http, key ? area.Key : []);
        Assert.False(updater.CanCheckAutomatically);
        Assert.Equal(expected, (await updater.CheckAsync(default)).State);
        Assert.Equal(expected, (await updater.ApplyAsync(area.PackageGate, default)).State);
        Assert.Empty(area.Feed.Requests);
        Assert.False(Directory.Exists(area.Cache));
    }

    [Fact]
    public async Task SignedUpdateStagesWithoutTouchingEarlierInstallAndBecomesEligibleOnlyAtStartup()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        Assert.True(updater.CanCheckAutomatically);
        Assert.Equal("idle", updater.Status.State);
        updater.SetBaseModuleLoaded();
        var states = new List<string>();
        updater.Changed += value => states.Add(value.State);
        var found = await updater.CheckAsync(default);
        Assert.Equal(new TftReviewToolUpdateStatus("available", Fixtures.Host, Fixtures.Next), found);
        Assert.False(Directory.Exists(area.Cache));
        var staged = await updater.ApplyAsync(area.PackageGate, default);
        Assert.Equal(new TftReviewToolUpdateStatus("restartRequired", Fixtures.Host, Fixtures.Next), staged);
        Assert.True(File.Exists(area.CatalogFile));
        Assert.Contains("installing", states);
        Assert.Contains(area.Feed.Root + $"releases/{Fixtures.Next}/OwlRec.Plugin.TftAugments.dll", area.Feed.Requests);

        var restarted = area.Updater(http);
        var verified = Assert.IsType<TftReviewToolUpdater.TrustedModule>(restarted.SelectStartupModule());
        Assert.Equal(Fixtures.Next, verified.Version);
        Assert.Equal(area.ModuleSha, verified.Sha256);
        Assert.Equal(area.ModuleBytes, File.ReadAllBytes(verified.DllPath));
        restarted.SetStartupModule(verified);
        Assert.Equal(new TftReviewToolUpdateStatus("upToDate", Fixtures.Next, null), await restarted.CheckAsync(default));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(area.CatalogFile)!, "OwlRec.Plugin.TftAugments.dll")));
    }

    [Theory]
    [InlineData("invalid-signature", "error")]
    [InlineData("local-pair-without-trusted-signature", "error")]
    [InlineData("module-bytes", "error")]
    [InlineData("too-large", "error")]
    [InlineData("wrong-host", "hostUpdateRequired")]
    [InlineData("wrong-protected-module", "hostUpdateRequired")]
    [InlineData("wrong-ui", "hostUpdateRequired")]
    [InlineData("wrong-channel", "error")]
    [InlineData("older", "upToDate")]
    public async Task BadStaleOrIncompatibleUpdatesNeverStage(string issue, string expected)
    {
        using var area = new Fixtures();
        var index = area.Index;
        switch (issue)
        {
            case "wrong-host": index = index with { HostVersion = "2.10.8" }; break;
            case "wrong-protected-module": index = index with { BaseModuleSha256 = new string('0', 64) }; break;
            case "wrong-ui": index = index with { UiManifestSha256 = new string('0', 64) }; break;
            case "wrong-channel": index = index with { Channel = "a-different-channel" }; break;
            case "older": index = index with { PackageVersion = "2.10.2" }; break;
            case "too-large": index = index with { Size = TftAugmentCatalog.MaxModuleSize + 1 }; break;
        }
        area.WriteFeed(index);
        if (issue == "invalid-signature") area.Feed.Signature[0] ^= 1;
        if (issue == "local-pair-without-trusted-signature")
        {
            using var unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            area.Feed.Signature = unrelated.SignData(area.Feed.Index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        if (issue == "module-bytes") area.Feed.Module = [8, 7, 6, 5];
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        updater.SetBaseModuleLoaded();

        Assert.Equal(expected, (await updater.ApplyAsync(area.PackageGate, default)).State);
        Assert.False(Directory.Exists(area.Cache));
        var requestedDll = area.Feed.Requests.Any(path => path.EndsWith(".dll", StringComparison.Ordinal));
        Assert.Equal(issue == "module-bytes", requestedDll);
    }

    [Fact]
    public async Task NativeOnlyLaneRejectsUiThatDoesNotMatchItsProtectedBaseDescriptor()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        // Default production PE check rejects non-PE data even when signed by the test fixture.
        var realPeVerifier = new TftReviewToolUpdater(area.Catalog, area.App, http, trustedPublicKey: area.Key);
        Assert.Equal("error", (await realPeVerifier.ApplyAsync(area.PackageGate, default)).State);
        Assert.False(Directory.Exists(area.Cache));
    }

    [Fact]
    public async Task StartupFallsBackIfNewestVerifiedCacheIsDamaged()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        Assert.Equal("restartRequired", (await updater.ApplyAsync(area.PackageGate, default)).State);
        var booted = area.Updater(http);
        booted.SetStartupModule(booted.SelectStartupModule());
        var later = area.Index with { PackageVersion = "2.10.8" };
        area.WriteFeed(later);
        Assert.Equal("restartRequired", (await booted.ApplyAsync(area.PackageGate, default)).State);
        var next = Path.Combine(area.Cache, Fixtures.Host, "2.10.8", "OwlRec.Plugin.TftAugments.dll");
        File.Delete(next);

        var startup = Assert.IsType<TftReviewToolUpdater.TrustedModule>(area.Updater(http).SelectStartupModule());
        Assert.Equal(Fixtures.Next, startup.Version);
    }

    [Fact]
    public async Task InFlightCheckDeduplicatesAndRemovalBeatsInFlightApply()
    {
        using var area = new Fixtures();
        using var http = new HttpClient(area.Feed);
        var updater = area.Updater(http);
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        area.Feed.Intercept = async (url, ct) =>
        {
            if (url.EndsWith("manifest.json", StringComparison.Ordinal))
            {
                seen.TrySetResult();
                await resume.Task.WaitAsync(ct);
            }
        };
        var check = updater.CheckAsync(default);
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("checking", (await updater.CheckAsync(default)).State);
        Assert.Single(area.Feed.Requests);
        resume.TrySetResult();
        Assert.Equal("available", (await check).State);

        var download = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        area.Feed.Intercept = async (url, ct) =>
        {
            if (url.EndsWith(".dll", StringComparison.Ordinal))
            {
                download.TrySetResult();
                await proceed.Task.WaitAsync(ct);
            }
        };
        var applying = updater.ApplyAsync(area.PackageGate, default);
        await download.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await area.PackageGate.WaitAsync();
        try
        {
            File.Delete(area.CatalogFile);
            updater.ClearAfterRemoval();
        }
        finally { area.PackageGate.Release(); }
        proceed.TrySetResult();
        Assert.Equal("notInstalled", (await applying).State);
        Assert.False(Directory.Exists(area.Cache));
    }

    private sealed class Fixtures : IDisposable
    {
        internal const string Host = "2.10.3";
        internal const string Next = "2.10.7";
        private static readonly string BaseSha = new('A', 64);
        private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl-tft-review-channel-{Guid.NewGuid():N}");
        internal readonly SemaphoreSlim PackageGate = new(1, 1);
        internal readonly SignedFeed Feed = new();
        internal readonly byte[] ModuleBytes = [1, 2, 3, 4];
        internal readonly TftAugmentCatalog Catalog;
        internal TftReviewToolUpdater.SignedIndex Index { get; }
        internal string App => Path.Combine(_root, "base");
        internal string CatalogFile => Path.Combine(App, "Plugins", "tft-augments", "catalog-19.1.json");
        internal string Cache => Catalog.ReviewToolCacheRoot;
        internal byte[] Key => _signer.ExportSubjectPublicKeyInfo();
        internal string ModuleSha => Convert.ToHexString(SHA256.HashData(ModuleBytes));

        internal Fixtures(bool optedIn = true, bool ordinaryToken = true)
        {
            var www = Path.Combine(App, "wwwroot");
            Directory.CreateDirectory(www);
            var descriptor = Path.Combine(www, "tft-ui-manifest.json");
            byte[] ui = [4, 3, 2, 1];
            File.WriteAllBytes(descriptor, ui);
            Catalog = new(CatalogFile, userCacheDir: Path.Combine(_root, "cache"), distributionVersion: Host,
                allowUserCache: ordinaryToken, expectedModuleSha256: BaseSha);
            if (optedIn)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CatalogFile)!);
                File.WriteAllText(CatalogFile, "[]");
            }
            Index = new(1, TftReviewToolUpdater.Channel, Next, Host, BaseSha, Convert.ToHexString(SHA256.HashData(ui)),
                ModuleBytes.Length, ModuleSha);
            Feed.Module = ModuleBytes;
            WriteFeed(Index);
        }

        internal void WriteFeed(TftReviewToolUpdater.SignedIndex index)
        {
            Feed.Index = JsonSerializer.SerializeToUtf8Bytes(index, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Feed.Signature = _signer.SignData(Feed.Index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        internal TftReviewToolUpdater Updater(HttpClient http, byte[]? publicKey = null) =>
            new(Catalog, App, http, (_, _, _) => true, publicKey ?? Key);

        public void Dispose()
        {
            _signer.Dispose();
            PackageGate.Dispose();
            var actual = Path.GetFullPath(_root);
            if (actual.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl-tft-review-channel-")), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(actual) && !File.GetAttributes(actual).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(actual, recursive: true);
        }
    }

    private sealed class SignedFeed : HttpMessageHandler
    {
        internal string Root => TftReviewToolUpdater.FeedBase + $"hosts/{Fixtures.Host}/";
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Requests = new();
        internal byte[] Index = [], Signature = [], Module = [];
        internal Func<string, CancellationToken, Task>? Intercept;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith(Root, url);
            Assert.Null(request.Headers.Authorization);
            if (Intercept is not null) await Intercept(url, ct);
            var bytes = url[Root.Length..] switch
            {
                "manifest.json" => Index,
                "manifest.sig" => Signature,
                $"releases/{Fixtures.Next}/OwlRec.Plugin.TftAugments.dll" or
                    "releases/2.10.8/OwlRec.Plugin.TftAugments.dll" => Module,
                _ => throw new InvalidOperationException("Unexpected route.")
            };
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }
}
