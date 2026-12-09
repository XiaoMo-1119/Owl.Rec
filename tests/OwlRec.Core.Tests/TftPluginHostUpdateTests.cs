using System.Net;
using System.Reflection;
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
    private const string Feed = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/owlrec-stable-updates/plugins/tft-augments-v2/";
    private const string ArchivedFeed = Feed + "hosts/" + Target + "/";
    private const string UserReportedTarget = "2.10.14";
    private const string UserReportedPrevious = "2.10.13";
    private static readonly byte[] PluginBytes = File.ReadAllBytes(typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly.Location);
    private static readonly string PinnedSha = Convert.ToHexString(SHA256.HashData(PluginBytes));

    private static FieldInfo Field(string name) =>
        typeof(OwlRecOrchestrator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static TftReviewToolUpdateStatus HostCompatible(string version) =>
        new("hostCompatible", version, null, version, InstalledSource: "hostPinned");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstalledHelperCanActivateInAConfirmedStandaloneLobbyButNeverAfterMatchEntry(bool entersDuringDownload)
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        new SettingsStore(area.Paths).Save(new AppSettings { TftAugmentReviewEnabled = true });
        var packageRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var feed = new ModuleFeed(intercept: async (uri, ct) =>
        {
            if (uri == Feed + Path.GetFileName(area.CachedModule))
            {
                packageRequested.TrySetResult();
                await releaseDownload.Task.WaitAsync(ct);
            }
            return null;
        });
        using var http = new HttpClient(feed);
        var processStart = DateTimeOffset.Parse("2026-12-09T08:00:00Z");
        var checkAt = processStart.AddMinutes(4);
        var log = Path.Combine(area.Paths.DataRoot, "synthetic-TFT.log");
        var instance = new TftStandaloneLobbyEvidence.ClientInstance(1234, processStart.UtcTicks);
        var observedInstance = instance;
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http),
            observeTftRefreshPhase: _ => new(TftStandaloneLobbyEvidence.ReadRefreshPhase(log, processStart, checkAt), observedInstance));
        var lobby = new ActiveGameProcess(new GameProfile
        {
            GameId = "tft", RecordingMode = RecordingMode.ReplayBufferAndHighlights
        }, 1234, TftStandaloneLobbyEvidence.ProcessName, IntPtr.Zero);
        Field("_currentGame").SetValue(host, lobby);

        var capture = Assert.IsType<TeamfightTacticsIntegration>(host.CreateTftRecordingIntegration(lobby.Profile.RecordingMode));
        Field("_activeIntegration").SetValue(host, capture);
        Field("_tftIntegration").SetValue(host, capture);
        Assert.False(capture.HasCaptureExtras);
        Assert.Equal("waitingForIdle", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.Empty(feed.Requests); // A running client without verified lobby evidence cannot repair/activate.
        File.WriteAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(processStart.AddMinutes(1), TftStandaloneLobbyEvidence.Bootstrap));
        var update = host.CheckTftReviewToolUpdateAsync();
        await packageRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (entersDuringDownload)
            File.AppendAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(processStart.AddMinutes(2), TftStandaloneLobbyEvidence.EnteredMatch));
        releaseDownload.SetResult();

        Assert.Equal(entersDuringDownload ? "restartTftRequired" : "hostCompatible", (await update).State);
        Assert.Equal(!entersDuringDownload, host.TftPluginFeaturesAvailable);
        Assert.Equal(!entersDuringDownload, File.Exists(area.CachedModule));
        if (entersDuringDownload)
        {
            var count = feed.Requests.Count;
            File.AppendAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(processStart.AddMinutes(3), TftStandaloneLobbyEvidence.Bootstrap));
            Assert.Equal("restartTftRequired", (await host.CheckTftReviewToolUpdateAsync()).State);
            Assert.False(host.TftPluginFeaturesAvailable);
            Assert.Equal(count, feed.Requests.Count);
            observedInstance = instance with { StartedUtcTicks = processStart.AddMinutes(3).UtcTicks };
            Assert.Equal("hostCompatible", (await host.CheckTftReviewToolUpdateAsync()).State);
            Assert.True(host.TftPluginFeaturesAvailable);
            Assert.True(File.Exists(area.CachedModule));
        }
        var requests = feed.Requests.Count;
        Assert.Equal("hostCompatible", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.Equal(requests, feed.Requests.Count); // An observer-only retry never re-downloads the package.
        Assert.Same(capture, Field("_activeIntegration").GetValue(host));
        Assert.True(capture.HasCaptureExtras);

        var starts = new List<MatchInfo>();
        var ends = new List<MatchResultInfo>();
        capture.MatchStarted += starts.Add;
        capture.MatchEnded += ends.Add;
        capture.ProcessStandaloneLogLine(TftStandaloneLobbyEvidence.EnteredMatch, checkAt);
        await host.RemoveTftAugmentCatalogAsync();
        Assert.Same(capture, Field("_activeIntegration").GetValue(host));
        Assert.False(capture.HasCaptureExtras);
        Assert.False(host.TftPluginFeaturesAvailable);
        capture.ProcessStandaloneLogLine(TftStandaloneLobbyEvidence.Bootstrap, checkAt.AddMinutes(5));
        Assert.Single(starts);
        Assert.Single(ends);
    }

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
        await using var host = area.CreateHost(area.Catalog(http));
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
    public async Task UnknownTftTransitionAutomaticallyRepairsAfterSameProcessReturnsToLobby(bool detectorAssigned)
    {
        using var area = new TestArea(UserReportedTarget);
        area.WritePreviousInstall(version: UserReportedPrevious);
        new SettingsStore(area.Paths).Save(new AppSettings
        {
            AutoDetectFullscreenGames = false, GameProfiles = [], OutputDirectory = area.Paths.DataRoot,
            TftAugmentReviewEnabled = false,
        });
        using var feed = new ModuleFeed(version: "2.10.15", archive: true, archiveVersion: UserReportedTarget);
        using var http = new HttpClient(feed);
        var catalog = area.Catalog(http);
        var at = DateTimeOffset.Parse("2026-12-09T13:27:31Z");
        var log = Path.Combine(area.Paths.DataRoot, "upgrade-match-TFT.log");
        const string state = "TFT: [Standalone] TFTLobbySubsystem_123: Entering LobbyState[ETFTLobbyState::";
        File.WriteAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(at.AddSeconds(7), state + "Matchmaking]"));
        bool Allowed(ActiveGameProcess? game) => TftStandaloneLobbyEvidence.IsRefreshIdleForObservedProcesses(game?.ProcessId,
            [1234], false, _ => TftStandaloneLobbyEvidence.HasLobbyBoundary(log, at, at.AddMinutes(9)));
        await using var host = area.CreateHost(catalog, Allowed);
        if (detectorAssigned)
            Field("_currentGame").SetValue(host, new ActiveGameProcess(new GameProfile { GameId = "tft", RecordingMode = RecordingMode.Disabled },
                1234, TftStandaloneLobbyEvidence.ProcessName, IntPtr.Zero));
        var waiting = WatchForHostStatus(host, "waitingForIdle");
        var ready = WatchForHostStatus(host, "hostCompatible");
        await host.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null((await waiting.WaitAsync(TimeSpan.FromSeconds(6))).InstalledVersion);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Empty(feed.Requests);
        Assert.Equal("waitingForIdle", (await host.CheckTftReviewToolUpdateAsync()).State);
        File.AppendAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(at.AddMinutes(3), state + "EndOfGameSummary]"));
        Assert.Equal("waitingForIdle", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.Empty(feed.Requests);
        File.AppendAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(at.AddMinutes(4), state + "SocialMode]"));

        // Use the real startup/background loop. Neither a Settings Check nor reinstallation is allowed here.
        Assert.Equal(HostCompatible(UserReportedTarget), await ready.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.False(host.CurrentSettings.TftAugmentReviewEnabled);
        Assert.False(catalog.HasPendingHostRefresh);
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.CachedModule));
        Assert.Contains($"\"{UserReportedPrevious}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
        var exactEndpoint = Feed + "hosts/" + UserReportedTarget + "/";
        Assert.Equal(new[] { exactEndpoint + "manifest.json", exactEndpoint + Path.GetFileName(area.CachedModule) }, feed.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownActiveMatchDeferralSurvivesOwlRestartAndSameTftLobbyUntilNewClient(bool clientCloses)
    {
        using var area = new TestArea(UserReportedTarget);
        area.WritePreviousInstall(version: UserReportedPrevious);
        new SettingsStore(area.Paths).Save(new AppSettings
        {
            AutoDetectFullscreenGames = false, GameProfiles = [], OutputDirectory = area.Paths.DataRoot,
            TftAugmentReviewEnabled = false,
        });
        using var feed = new ModuleFeed(archive: true, archiveVersion: UserReportedTarget);
        using var http = new HttpClient(feed);
        var instance = new TftStandaloneLobbyEvidence.ClientInstance(1234, DateTimeOffset.UtcNow.AddMinutes(-5).UtcTicks);
        var log = Path.Combine(area.Paths.DataRoot, "restart-token-TFT.log");
        var start = new DateTimeOffset(instance.StartedUtcTicks, TimeSpan.Zero);
        var current = new TftStandaloneLobbyEvidence.RefreshObservation(TftStandaloneLobbyEvidence.RefreshPhase.ActiveMatch, instance);
        var observationLock = new object();
        TftStandaloneLobbyEvidence.RefreshObservation Observe(ActiveGameProcess? _) { lock (observationLock) return current; }
        void Set(TftStandaloneLobbyEvidence.RefreshObservation value) { lock (observationLock) current = value; }

        var originalCatalog = area.Catalog(http);
        await using (var host = new OwlRecOrchestrator(area.Paths, originalCatalog, observeTftRefreshPhase: Observe))
        {
            var waiting = WatchForHostStatus(host, "restartTftRequired");
            await host.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("restartTftRequired", (await waiting.WaitAsync(TimeSpan.FromSeconds(6))).State);
            Assert.Equal(instance, originalCatalog.ReadClientRestartDeferral());
            Assert.Empty(feed.Requests);
            var repeats = 0;
            host.TftReviewToolUpdateStatusChanged += status => { if (status.State == "restartTftRequired") Interlocked.Increment(ref repeats); };
            Assert.Equal("restartTftRequired", (await host.CheckTftReviewToolUpdateAsync()).State);
            Assert.Equal(0, repeats);
        }

        // Same PID/start is still the same TFT process even though the match ended
        // and Owl.Rec was restarted. Nothing is installed or loaded behind it.
        File.WriteAllText(log, TftStandaloneLobbyEvidenceTests.Stamp(start.AddMinutes(2), TftStandaloneLobbyEvidence.Bootstrap));
        Set(new(TftStandaloneLobbyEvidence.ReadRefreshPhase(log, start, start.AddMinutes(5)), instance));
        var restarted = area.Catalog(http);
        await using var nextHost = new OwlRecOrchestrator(area.Paths, restarted, observeTftRefreshPhase: Observe);
        var waitingNext = WatchForHostStatus(nextHost, "restartTftRequired");
        var ready = WatchForHostStatus(nextHost, "hostCompatible");
        await nextHost.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("restartTftRequired", (await waitingNext.WaitAsync(TimeSpan.FromSeconds(6))).State);
        Assert.False(File.Exists(area.CachedModule));
        Assert.Empty(feed.Requests);
        Assert.False(nextHost.TftPluginFeaturesAvailable);

        // Reused PID is still a new identity once its kernel start timestamp differs.
        Set(clientCloses ? new(TftStandaloneLobbyEvidence.RefreshPhase.Closed)
            : new(TftStandaloneLobbyEvidence.RefreshPhase.Lobby, instance with { StartedUtcTicks = start.AddMinutes(4).UtcTicks }));
        Assert.Equal(UserReportedTarget, (await ready.WaitAsync(TimeSpan.FromSeconds(8))).InstalledVersion);
        Assert.True(nextHost.TftPluginFeaturesAvailable);
        Assert.False(nextHost.CurrentSettings.TftAugmentReviewEnabled);
        Assert.Null(restarted.ReadClientRestartDeferral());
        Assert.Equal(PluginBytes, File.ReadAllBytes(area.CachedModule));
        Assert.Contains($"\"{UserReportedPrevious}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
    }

    [Fact]
    public async Task ClosingTftDuringTheDeferredStatusPublicationStillWakesTheAutomaticRepairQuickly()
    {
        using var area = new TestArea(UserReportedTarget);
        area.WritePreviousInstall(version: UserReportedPrevious);
        new SettingsStore(area.Paths).Save(new AppSettings { AutoDetectFullscreenGames = false, GameProfiles = [],
            OutputDirectory = area.Paths.DataRoot });
        using var feed = new ModuleFeed(archive: true, archiveVersion: UserReportedTarget);
        using var http = new HttpClient(feed);
        var finished = 0;
        var active = new TftStandaloneLobbyEvidence.ClientInstance(1234, DateTimeOffset.UtcNow.AddMinutes(-5).UtcTicks);
        await using var host = new OwlRecOrchestrator(area.Paths, area.Catalog(http), observeTftRefreshPhase: _ =>
            Volatile.Read(ref finished) == 0 ? new(TftStandaloneLobbyEvidence.RefreshPhase.ActiveMatch, active)
                : new(TftStandaloneLobbyEvidence.RefreshPhase.Closed));
        host.TftReviewToolUpdateStatusChanged += status =>
        {
            if (status.State == "restartTftRequired") Volatile.Write(ref finished, 1);
        };
        var ready = WatchForHostStatus(host, "hostCompatible");
        await host.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(UserReportedTarget, (await ready.WaitAsync(TimeSpan.FromSeconds(15))).InstalledVersion);
        Assert.Equal(1, Volatile.Read(ref finished));
        Assert.True(host.TftPluginFeaturesAvailable);
    }

    [Fact]
    public async Task VerifiedButPendingRepairWaitsAcrossRestartThenAcceptedCacheStartsNormally()
    {
        using var area = new TestArea(UserReportedTarget);
        area.WritePreviousInstall(version: UserReportedPrevious);
        new SettingsStore(area.Paths).Save(new AppSettings
        {
            AutoDetectFullscreenGames = false, GameProfiles = [], OutputDirectory = area.Paths.DataRoot,
        });
        using var feed = new ModuleFeed(archive: true, archiveVersion: UserReportedTarget);
        using var http = new HttpClient(feed);
        // Reproduce an exact downloaded cache after match entry won the activation race.
        var previous = area.Catalog(http);
        Assert.True(await previous.RefreshInstalledModuleAsync(default));
        Assert.True(previous.HasPendingHostRefresh);
        var requestCount = feed.Requests.Count;
        var idle = 0;
        var restarted = area.Catalog(http);
        await using (var host = area.CreateHost(restarted, _ => Volatile.Read(ref idle) == 1))
        {
            var waiting = WatchForHostStatus(host, "waitingForIdle");
            var ready = WatchForHostStatus(host, "hostCompatible");
            await host.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null((await waiting.WaitAsync(TimeSpan.FromSeconds(6))).InstalledVersion);
            Assert.False(host.TftPluginFeaturesAvailable);
            Assert.Null(host.GetInstalledTftPluginAssembly());
            Assert.True(restarted.HasPendingHostRefresh);
            Assert.Equal(requestCount, feed.Requests.Count);
            Volatile.Write(ref idle, 1);
            Assert.Equal(UserReportedTarget, (await ready.WaitAsync(TimeSpan.FromSeconds(8))).InstalledVersion);
            Assert.True(host.TftPluginFeaturesAvailable);
            Assert.False(restarted.HasPendingHostRefresh);
        }
        // Once this exact version has activated normally, retain the pre-existing same-host startup behavior.
        await using var sameHost = area.CreateHost(area.Catalog(http), _ => false);
        await sameHost.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(sameHost.TftPluginFeaturesAvailable);
        Assert.Equal(UserReportedTarget, sameHost.GetTftReviewToolUpdateStatus().InstalledVersion);
        Assert.Equal(requestCount, feed.Requests.Count);
    }

    private static Task<TftReviewToolUpdateStatus> WatchForHostStatus(OwlRecOrchestrator host, string expected)
    {
        var observed = new TaskCompletionSource<TftReviewToolUpdateStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.TftReviewToolUpdateStatusChanged += status =>
        {
            if (status.State == expected) observed.TrySetResult(status);
        };
        return observed.Task;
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
        await using var host = area.CreateHost(area.Catalog(http));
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
        await using var host = area.CreateHost(area.Catalog(http));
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
        await using (var host = area.CreateHost(area.Catalog(badHttp)))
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
        await using var recovered = area.CreateHost(area.Catalog(goodHttp));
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
        await using (var same = area.CreateHost(area.Catalog(http)))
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

        await using var elevated = area.CreateHost(area.Catalog(http, allowUserCache: false));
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
        await using var host = area.CreateHost(area.Catalog(http, pin: independentPin));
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
        await using var host = area.CreateHost(area.Catalog(http));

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
        await using var host = area.CreateHost(area.Catalog(http));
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
        await using var host = area.CreateHost(area.Catalog(http));

        Assert.Equal(new TftReviewToolUpdateStatus("repairRequired", null, null, Target), host.GetTftReviewToolUpdateStatus());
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostActiveCacheHidesVersionDuringQueueAndRepairsWhenIdle(bool filesRestoredBeforeIdle)
    {
        using var area = new TestArea();
        area.WritePreviousInstall(); // The stale protected fallback remains throughout.
        using var feed = new ModuleFeed(archive: true);
        using var http = new HttpClient(feed);
        var canRepair = true;
        await using var host = area.CreateHost(area.Catalog(http), _ => canRepair);
        var availability = new List<bool>();
        var statuses = new List<TftReviewToolUpdateStatus>();
        host.TftPluginAvailabilityChanged += availability.Add;
        host.TftReviewToolUpdateStatusChanged += statuses.Add;

        Assert.Equal(HostCompatible(Target), await host.CheckTftReviewToolUpdateAsync());
        var storedManifest = Path.Combine(Path.GetDirectoryName(area.CachedModule)!, "plugin-manifest.json");
        var verifiedManifest = await File.ReadAllBytesAsync(storedManifest);
        var activeLifetime = Field("_tftPluginLifetime").GetValue(host);
        Assert.NotNull(activeLifetime);

        canRepair = false;
        File.Delete(area.CachedModule);
        File.Delete(storedManifest);
        Assert.True(File.Exists(area.Paths.TftAugmentPluginDllPath));
        Assert.True(File.Exists(area.Paths.TftAugmentPluginManifestPath));
        statuses.Clear();
        var waiting = new TftReviewToolUpdateStatus("waitingForIdle", null, null, Target);
        Assert.Equal(waiting, host.GetTftReviewToolUpdateStatus());
        Assert.Equal(waiting, await host.CheckTftReviewToolUpdateAsync());
        Assert.NotEmpty(statuses);
        Assert.All(statuses, status => Assert.Null(status.InstalledVersion));
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Same(activeLifetime, Field("_tftPluginLifetime").GetValue(host));
        Assert.Equal(2, feed.Requests.Count); // No network or teardown during queue/game.

        if (filesRestoredBeforeIdle)
        {
            await File.WriteAllBytesAsync(area.CachedModule, PluginBytes);
            await File.WriteAllBytesAsync(storedManifest, verifiedManifest);
        }
        canRepair = true;
        Assert.Equal(HostCompatible(Target), await host.RefreshInstalledTftPluginAsync(default));
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.NotSame(activeLifetime, Field("_tftPluginLifetime").GetValue(host));
        Assert.Equal(new[] { true, false, true }, availability);
        Assert.Equal(filesRestoredBeforeIdle ? 2 : 4, feed.Requests.Count);
        Assert.Contains($"\"{Old}\"", File.ReadAllText(area.Paths.TftAugmentPluginManifestPath));
    }

    [Fact]
    public async Task ChangedProtectedPairCannotStayReadyJustBecauseBothFilesExist()
    {
        using var area = new TestArea();
        area.WritePreviousInstall(version: Target);
        using var feed = new ModuleFeed(archive: true);
        using var http = new HttpClient(feed);
        await using var host = area.CreateHost(area.Catalog(http), _ => false);
        host.ActivateInstalledTftPlugin();
        Assert.Equal(Target, host.GetTftReviewToolUpdateStatus().InstalledVersion);
        area.WritePreviousInstall(version: Old);
        Assert.True(File.Exists(area.Paths.TftAugmentPluginDllPath));
        Assert.True(File.Exists(area.Paths.TftAugmentPluginManifestPath));
        Assert.Equal(new TftReviewToolUpdateStatus("waitingForIdle", null, null, Target), await host.CheckTftReviewToolUpdateAsync());
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Null(host.GetInstalledTftPluginAssembly());
        Assert.Empty(feed.Requests);
    }

    [Fact]
    public async Task SettingsCheckRejectsTamperedVersionArchiveWithoutLoadingOrOverwritingAnything()
    {
        using var area = new TestArea();
        area.WritePreviousInstall();
        using var feed = new ModuleFeed(failure: "wrong-digest", archive: true);
        using var http = new HttpClient(feed);
        await using var host = area.CreateHost(area.Catalog(http));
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
        await using var host = area.CreateHost(area.Catalog(http, allowUserCache: false));
        Assert.Equal("standardLaunchRequired", (await host.CheckTftReviewToolUpdateAsync()).State);
        Assert.True(host.TftAugmentCatalogInstalled);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Empty(feed.Requests);
    }

    private sealed class ModuleFeed(
        string version = Target, string? failure = null,
        Func<string, CancellationToken, Task<HttpResponseMessage?>>? intercept = null, bool archive = false, string archiveVersion = Target) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _requests = new();
        internal IReadOnlyList<string> Requests => _requests.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            _requests.Enqueue(uri);
            if (intercept is not null && await intercept(uri, cancellationToken) is { } overridden) return overridden;
            var archivedFeed = Feed + "hosts/" + archiveVersion + "/";
            var archived = uri.StartsWith(archivedFeed, StringComparison.Ordinal);
            if (archived && !archive) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var feedBase = archived ? archivedFeed : Feed;
            if (failure == "cdn-unavailable") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (uri == feedBase + "manifest.json")
            {
                var name = "OwlRec.Plugin.TftAugments.dll";
                var manifest = new TftPluginManifest(archived ? archiveVersion : version, name,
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

    private sealed class TestArea(string targetVersion = Target) : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl-tft-host-update-{Guid.NewGuid():N}");
        public AppPaths Paths => new(Path.Combine(_root, "appdata"), Path.Combine(_root, "no-ffmpeg"), Path.Combine(_root, "Plugins", "tft-augments"));
        public string CachedModule => Path.Combine(Paths.TftCacheDir, "plugin", targetVersion, "OwlRec.Plugin.TftAugments.dll");

        public OwlRecOrchestrator CreateHost(TftAugmentCatalog catalog, Func<ActiveGameProcess?, bool>? processIdle = null) =>
            new(Paths, catalog, tftHostRefreshProcessIdle: processIdle ?? (game => game is null));

        public TftAugmentCatalog Catalog(HttpClient http, bool allowUserCache = true, string? pin = null) => new(Paths.TftAugmentCatalogPath,
            Paths.LegacyTftAugmentCatalogPath, Paths.TftCacheDir, http, targetVersion, allowUserCache, pin ?? PinnedSha);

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
