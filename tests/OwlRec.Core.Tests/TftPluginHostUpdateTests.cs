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

public sealed class TftPluginHostUpdateTests
{
    private const string Old = "2.10.1";
    private const string Target = "2.10.2";
    private const string Feed = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments-v2/";
    private const string ArchivedFeed = Feed + "hosts/" + Target + "/";
    private static readonly byte[] PluginBytes = File.ReadAllBytes(typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
    private static readonly string PinnedSha = Convert.ToHexString(SHA256.HashData(PluginBytes));

    [Fact]
    public async Task InstalledHelperRefreshesOnOrdinaryHostStartupWithoutWaitingOnNetwork()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        new SettingsStore(area.Paths).Save(new AppSettings
        {
            AutoDetectFullscreenGames = false,
            GameProfiles = [],
            OutputDirectory = area.Paths.DataRoot,
            TftAugmentReviewEnabled = false
        });
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNetwork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var feed = new ModuleFeed(intercept: async (uri, ct) =>
        {
            if (uri == Feed + "manifest.json")
            {
                requestStarted.TrySetResult();
                await releaseNetwork.Task.WaitAsync(ct);
            }
            return null;
        });
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.TftPluginAvailabilityChanged += ready => { if (ready) activated.TrySetResult(); };

        await host.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.True(host.TftAugmentCatalogInstalled);
        Assert.False(activated.Task.IsCompleted);
        var settingsCheck = host.CheckTftReviewToolUpdateAsync();
        Assert.False(settingsCheck.IsCompleted);
        releaseNetwork.SetResult();
        await activated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hostCompatible", (await settingsCheck).State);

        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.NotNull(host.GetInstalledTftPluginAssembly());
        Assert.Contains($"\"{Old}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.CachedModule));
        Assert.Equal(new[] { ArchivedFeed + "manifest.json", Feed + "manifest.json", Feed + Path.GetFileName(area.CachedModule) }, feed.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoCompletedInstallDoesNotDownloadEvenIfDllAndManifestRemain(bool orphaned)
    {
        using var area = new TestArea();
        if (orphaned) area.WritePreviousInstall(complete: false);
        using var feed = new ModuleFeed();
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));
        Assert.Equal("notInstalled", (await host.CheckTftReviewToolUpdateAsync()).State);

        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Empty(feed.Requests);
        Assert.False(File.Exists(area.CachedModule));
    }

    [Fact]
    public async Task CompletedInstallCanRecoverAnAbsentDllAndAnInvalidTargetCache()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        File.Delete(area.Paths.TftAugmentPluginDllPath);
        Directory.CreateDirectory(Path.GetDirectoryName(area.CachedModule)!);
        File.WriteAllBytes(area.CachedModule, [0, 1, 2]);

        using var feed = new ModuleFeed();
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));
        await host.RefreshInstalledTftPluginAsync(default);

        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.CachedModule));
        Assert.False(File.Exists(area.Paths.TftAugmentPluginDllPath));
        await host.RemoveTftAugmentCatalogAsync();
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.False(File.Exists(area.CachedModule));
    }

    [Theory]
    [InlineData("wrong-version", 1)]
    [InlineData("wrong-size", 2)]
    [InlineData("wrong-digest", 1)]
    [InlineData("cdn-unavailable", 1)]
    public async Task BadOrUnavailablePublishLeavesPreviousFilesUntouchedAndCanRetry(string failure, int attempts)
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        var version = failure == "wrong-version" ? Old : Target;
        using var broken = new ModuleFeed(version, failure);
        using var badHttp = new HttpClient(broken);
        await using (var host = new OwlRecOrchestrator(area.Paths, area.Catalog(badHttp)))
        {
            await host.RefreshInstalledTftPluginAsync(default);
            Assert.False(host.TftPluginFeaturesAvailable);
        }
        Assert.Equal(attempts + 1, broken.Requests.Count); // Old releases have no archived endpoint.
        Assert.Contains($"\"{Old}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.Paths.TftAugmentPluginDllPath));
        Assert.False(File.Exists(area.CachedModule));

        using var good = new ModuleFeed();
        using var goodHttp = new HttpClient(good);
        await using var recovered = new OwlRecOrchestrator(area.Paths, area.Catalog(goodHttp));
        await recovered.RefreshInstalledTftPluginAsync(default);
        Assert.True(recovered.TftPluginFeaturesAvailable);
    }

    [Fact]
    public async Task SameVersionAndElevatedPathsNeverRefreshFromNetworkOrLoadUserCacheElevated()
    {
        using var area = new TestArea();
        area.WritePreviousInstall(version: Target);
        using var feed = new ModuleFeed();
        using var http = new HttpClient(feed);
        await using (var same = new OwlRecOrchestrator(area.Paths, area.Catalog(http)))
        {
            await same.RefreshInstalledTftPluginAsync(default);
            Assert.True(same.TftPluginFeaturesAvailable);
            Assert.Empty(feed.Requests);
        }

        area.WritePreviousInstall();
        var writable = area.Catalog(http);
        Assert.True(await writable.RefreshInstalledModuleAsync(default));
        Assert.True(File.Exists(area.CachedModule));
        var count = feed.Requests.Count;

        await using var elevated = new OwlRecOrchestrator(area.Paths, area.Catalog(http, allowUserCache: false));
        elevated.ActivateInstalledTftPlugin();
        await elevated.RefreshInstalledTftPluginAsync(default);
        Assert.False(elevated.TftPluginFeaturesAvailable);
        Assert.Equal(count, feed.Requests.Count);
        Assert.True(File.Exists(area.CachedModule));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-valid-sha")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task UnpinnedOrWronglyPinnedCacheNeverActivatesEvenWithItsOwnValidManifest(string independentPin)
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        Directory.CreateDirectory(Path.GetDirectoryName(area.CachedModule)!);
        File.WriteAllBytes(area.CachedModule, PluginBytes);
        var localManifest = new TftPluginManifest(Target, Path.GetFileName(area.CachedModule),
            PluginBytes.Length, PinnedSha, null);
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(area.CachedModule)!, "plugin-manifest.json"),
            JsonSerializer.SerializeToUtf8Bytes(localManifest, OwlJsonOptions.Default));

        using var feed = new ModuleFeed();
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http, pin: independentPin));
        host.ActivateInstalledTftPlugin();
        await host.RefreshInstalledTftPluginAsync(default);

        Assert.True(host.TftAugmentCatalogInstalled); // Settings can still offer removal.
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.True(File.Exists(area.CachedModule));
        Assert.Equal(independentPin.Length == 64 ? 2 : 0, feed.Requests.Count);
    }

    [Fact]
    public void LoadedAnalyzerCacheStillRequiresTheIndependentPin()
    {
        using var area = new TestArea();
        area.WritePreviousInstall(version: Target);
        var loader = new TftAugmentPluginLoader();
        var dll = area.Paths.TftAugmentPluginDllPath;
        var manifest = area.Paths.TftAugmentPluginManifestPath;
        try
        {
            Assert.NotNull(loader.TryLoad(dll, manifest, Target, PinnedSha));
            Assert.Null(loader.TryLoad(dll, manifest, Target, new string('0', 64)));
        }
        finally { loader.Unload(); }
    }

    [Fact]
    public async Task UninstallDuringNetworkWinsAndLeavesNoNewModuleOrConsent()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNetwork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var feed = new ModuleFeed(intercept: async (uri, ct) =>
        {
            if (uri == Feed + "manifest.json")
            {
                requestStarted.TrySetResult();
                await releaseNetwork.Task.WaitAsync(ct);
            }
            return null;
        });
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));

        var refresh = host.RefreshInstalledTftPluginAsync(default);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await host.RemoveTftAugmentCatalogAsync().WaitAsync(TimeSpan.FromSeconds(10));
        releaseNetwork.TrySetResult();
        await refresh;
        Assert.False(File.Exists(area.Paths.TftAugmentCatalogPath));
        Assert.False(host.TftAugmentCatalogInstalled);
        Assert.False(File.Exists(area.CachedModule));
        Assert.False(host.TftPluginFeaturesAvailable);
    }

    [Fact]
    public async Task ManualRetryReplacesStaleModuleWithoutRedownloadingInstalledCatalog()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        using var feed = new ModuleFeed();
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));
        await host.InstallTftAugmentCatalogAsync();
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.Contains($"\"{Target}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal("[]", File.ReadAllText(area.Paths.TftAugmentCatalogPath));
        Assert.Equal(3, feed.Requests.Count);
    }

    [Fact]
    public async Task SettingsCheckRepairsAnOptedInButDisabledHelperFromItsArchivedHostWhileLatestHasMoved()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        new SettingsStore(area.Paths).Save(new AppSettings { TftAugmentReviewEnabled = false });
        using var feed = new ModuleFeed(version: "2.10.3", archive: true);
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));

        Assert.Equal("idle", host.GetTftReviewToolUpdateStatus().State);
        Assert.False(host.TftPluginFeaturesAvailable);
        var activated = new List<bool>();
        host.TftPluginAvailabilityChanged += activated.Add;
        var result = await host.CheckTftReviewToolUpdateAsync(); // Exact entry point used by the Settings bridge.

        Assert.Equal("hostCompatible", result.State);
        Assert.Equal(Target, result.InstalledVersion);
        Assert.Null(result.AvailableVersion); // No independent signed update was advertised.
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.Equal(new[] { true }, activated);
        Assert.False(host.CurrentSettings.TftAugmentReviewEnabled); // Repair never opts into TFT features.
        Assert.Contains($"\"{Old}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.CachedModule));
        Assert.Equal("hostCompatible", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.Equal(new[] { ArchivedFeed + "manifest.json", ArchivedFeed + Path.GetFileName(area.CachedModule) }, feed.Requests);
    }

    [Fact]
    public async Task SettingsCheckRejectsTamperedVersionArchiveWithoutLoadingOrOverwritingAnything()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        using var feed = new ModuleFeed(failure: "wrong-digest", archive: true);
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http));
        Assert.Equal("error", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.True(host.TftAugmentCatalogInstalled);
        Assert.False(File.Exists(area.CachedModule));
        Assert.Contains($"\"{Old}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal(new[] { ArchivedFeed + "manifest.json" }, feed.Requests);
    }

    [Fact]
    public async Task SettingsCheckNeverReadsUserCacheOrRequestsRepairWithElevatedToken()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        using var feed = new ModuleFeed(archive: true);
        using var http = new HttpClient(feed);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http, allowUserCache: false));
        Assert.Equal("standardLaunchRequired", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.True(host.TftAugmentCatalogInstalled);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Empty(feed.Requests);
    }

    private sealed class ModuleFeed(
        string version = Target, string? failure = null,
        Func<string, CancellationToken, Task<HttpResponseMessage?>>? intercept = null, bool archive = false) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _requests = new();
        internal IReadOnlyList<string> Requests => _requests.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            _requests.Enqueue(uri);
            if (intercept is not null && await intercept(uri, cancellationToken) is { } overridden) return overridden;
            var archived = uri.StartsWith(ArchivedFeed, StringComparison.Ordinal);
            if (archived && !archive) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var feedBase = archived ? ArchivedFeed : Feed;
            if (failure == "cdn-unavailable") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (uri == feedBase + "manifest.json")
            {
                var name = "OwlRec.Plugin.TftAugments.dll";
                var manifest = new TftPluginManifest(archived ? Target : version, name,
                    failure == "wrong-size" ? PluginBytes.LongLength - 1 : PluginBytes.LongLength,
                    failure == "wrong-digest" ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(PluginBytes)),
                    "https://example.invalid/not-used.dll");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(manifest, OwlJsonOptions.Default))
                };
            }
            Assert.Equal(feedBase + "OwlRec.Plugin.TftAugments.dll", uri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PluginBytes) };
        }
    }

    private sealed class TestArea : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl-tft-host-update-{Guid.NewGuid():N}");
        public AppPaths Paths => new(Path.Combine(_root, "appdata"), Path.Combine(_root, "no-ffmpeg"), Path.Combine(_root, "Plugins", "tft-augments"));
        public string CachedModule => Path.Combine(Paths.TftCacheDir, "plugin", Target, "OwlRec.Plugin.TftAugments.dll");

        public TftAugmentCatalog Catalog(HttpClient http, bool allowUserCache = true, string? pin = null) => new(Paths.TftAugmentCatalogPath,
            Paths.LegacyTftAugmentCatalogPath, Paths.TftCacheDir, http, Target, allowUserCache, pin ?? PinnedSha);

        public void WritePreviousInstall(bool complete = true, string version = Old)
        {
            Directory.CreateDirectory(Paths.TftAugmentPluginDir);
            File.WriteAllBytes(Paths.TftAugmentPluginDllPath, PluginBytes);
            var manifest = new TftPluginManifest(version, Path.GetFileName(Paths.TftAugmentPluginDllPath),
                PluginBytes.LongLength, Convert.ToHexString(SHA256.HashData(PluginBytes)), null);
            File.WriteAllBytes(Paths.TftAugmentPluginManifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest, OwlJsonOptions.Default));
            if (complete) File.WriteAllText(Paths.TftAugmentCatalogPath, "[]");
        }

        public void Dispose()
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(pool);
            var root = Path.GetFullPath(_root);
            if (root.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl-tft-host-update-")), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(root) && !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(root, recursive: true);
        }
    }
}
