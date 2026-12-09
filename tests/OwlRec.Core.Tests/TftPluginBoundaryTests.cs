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

public sealed class TftPluginBoundaryTests
{
    [Fact]
    public async Task FreshBaseAndOrphanedFilesDoNotActivateAnyTftReviewSurface()
    {
        using var area = new TestArea();
        await using var host = new OwlRecOrchestrator(area.Paths);
        host.ActivateInstalledTftPlugin();
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Null(await host.GetEnrichedTftAugmentReviewAsync("saved-review"));
        Assert.Null(await host.EnsureTftChampionIconAsync("example.png"));
        Assert.Null(await host.EnsureTftTraitIconAsync("example.png"));
        Assert.Null(await host.EnsureTftAugmentIconAsync("example.png"));
        Assert.Null(host.GetTftAugmentReviewProgress("clip"));
        Assert.Null(host.GetTftFeatureIntroJson("2.9.22"));
        Assert.Equal("noEvidence", await host.ReanalyzeTftCompsAsync("clip"));
        Assert.False(await host.ReanalyzeTftAugmentReviewAsync("clip"));
        Assert.False(Directory.Exists(area.Paths.TftCacheDir));

        area.WritePlugin(withManifest: false);
        host.ActivateInstalledTftPlugin();
        Assert.False(host.TftPluginFeaturesAvailable);
        area.WritePlugin(withManifest: true, corruptHash: true);
        host.ActivateInstalledTftPlugin();
        Assert.False(host.TftPluginFeaturesAvailable);
    }

    [Fact]
    public async Task ExplicitRemovalStopsTheLiveObserverAndLeavesGenericGameIntegration()
    {
        using var area = new TestArea();
        await using var host = new OwlRecOrchestrator(area.Paths);
        var transitions = new List<bool>();
        host.TftPluginAvailabilityChanged += transitions.Add;
        area.WritePlugin(withManifest: true);
        host.ActivateInstalledTftPlugin();
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.Null(host.GetTftFeatureIntroJson("2.9.22")); // Explicit feature opt-in is separate from installing it.

        var live = new FakeLiveIntegration();
        SetPrivateField(host, "_tftIntegration", live);
        SetPrivateField(host, "_activeIntegration", live);
        SetPrivateField(host, "_currentGame", new ActiveGameProcess(new GameProfile { GameId = "tft" }, 42, "fixture", IntPtr.Zero));
        await host.RemoveTftAugmentCatalogAsync();

        Assert.True(live.Disposed);
        Assert.Equal(new[] { true, false }, transitions);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.Equal("tft", Assert.IsType<GenericGameIntegration>(GetPrivateField(host, "_activeIntegration")).GameId);
        Assert.Null(GetPrivateField(host, "_tftIntegration"));
        Assert.False(File.Exists(area.Paths.TftAugmentPluginDllPath));
        Assert.Null(await host.GetEnrichedTftAugmentReviewAsync("historical"));
    }

    [Fact]
    public async Task DisablingReviewStopsOnlyTheObserverAndLeavesTheVerifiedPackageInstalled()
    {
        using var area = new TestArea();
        await using var host = new OwlRecOrchestrator(area.Paths);
        area.WritePlugin(withManifest: true);
        host.ActivateInstalledTftPlugin();
        var live = new FakeLiveIntegration();
        SetPrivateField(host, "_tftIntegration", live);
        SetPrivateField(host, "_activeIntegration", live);
        SetPrivateField(host, "_currentGame", new ActiveGameProcess(new GameProfile { GameId = "tft" }, 42, "fixture", IntPtr.Zero));
        await host.SaveSettingsAsync(new AppSettings { TftAugmentReviewEnabled = false });
        Assert.True(live.Disposed);
        Assert.True(host.TftPluginFeaturesAvailable);
        Assert.True(File.Exists(area.Paths.TftAugmentPluginDllPath));
        Assert.IsType<GenericGameIntegration>(GetPrivateField(host, "_activeIntegration"));
    }

    [Fact]
    public async Task SavedOverflowAugmentsDisplayAsItemsWithoutReanalysis()
    {
        using var area = new TestArea();
        area.WritePlugin(withManifest: true);
        var cards = new[] { new TftAugmentCatalog.Card("DA_WandOverflow", "Wand Overflow",
            "Gain 4 Needlessly Large Rods.", "en_US", "fixture.png", "combat") };
        await File.WriteAllTextAsync(area.Paths.TftAugmentCatalogPath, JsonSerializer.Serialize(cards, OwlJsonOptions.Default));

        await using var host = new OwlRecOrchestrator(area.Paths);
        host.ActivateInstalledTftPlugin();
        Assert.True(host.TftPluginFeaturesAvailable);
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(area.Paths.DataRoot, "fixture.mp4") };
        await host.Repository.InsertClipAsync(clip);
        await host.Repository.QueueTftAugmentReviewAsync(clip.Id);
        var oldChoice = new TftAugmentChoice("魔杖湧流", null, 8, Category: "combat");
        var listedChoice = new TftAugmentChoice("Wand Overflow", null, 2, Category: "combat");
        var other = new TftAugmentChoice("Action Surge", null, 5, Category: "combat");
        await host.Repository.SaveTftAugmentReviewAsync(clip.Id,
            new("Ready", [new("2-1", 2, [new(1, listedChoice, [other])], oldChoice)]), default);

        var display = Assert.IsType<TftAugmentReview>(await host.GetEnrichedTftAugmentReviewAsync(clip.Id));
        Assert.Equal("Ready", display.State);
        var round = Assert.Single(display.Rounds);
        Assert.Equal("item", round.Selected?.Category);
        var slot = Assert.Single(round.Slots);
        Assert.Equal("item", slot.Initial?.Category);
        Assert.Equal("combat", Assert.Single(slot.Replacements).Category);
        Assert.Equal("combat", Assert.Single((await host.Repository.GetTftAugmentReviewAsync(clip.Id))!.Rounds).Selected?.Category);
        Assert.Null(await host.Repository.NextTftAugmentReviewAsync(default));
    }

    [Fact]
    public async Task LegacyAnalyzerContractStaysUsableWithoutAcquiringTheLiveCapability()
    {
        var old = new AnalysisOnlyPlugin();
        Assert.False(TftAugmentPluginLoader.SupportsLiveIntegration(old));
        Assert.Null(TftAugmentPluginLoader.TryCreateLiveIntegration(old));
        Assert.Null(TftAugmentPluginLoader.TryCreateCompAnalysis(old));
        Assert.Equal("Ready", (await old.AnalyzeAsync(new(), "unused", [], null, CancellationToken.None)).State);

        using var area = new TestArea();
        area.WritePlugin(withManifest: true);
        var loader = new TftAugmentPluginLoader();
        try
        {
            var analyzer = loader.TryLoad(area.Paths.TftAugmentPluginDllPath, area.Paths.TftAugmentPluginManifestPath);
            Assert.NotNull(analyzer);
            Assert.Null(loader.TryLoad(area.Paths.TftAugmentPluginDllPath, area.Paths.TftAugmentPluginManifestPath, "2.9.21"));
            Assert.Same(analyzer, loader.TryLoad(area.Paths.TftAugmentPluginDllPath, area.Paths.TftAugmentPluginManifestPath, "v2.9.22"));
            Assert.True(TftAugmentPluginLoader.SupportsLiveIntegration(analyzer));
            Assert.NotNull(TftAugmentPluginLoader.TryCreateCompAnalysis(analyzer));
            await using var live = TftAugmentPluginLoader.TryCreateLiveIntegration(analyzer);
            Assert.NotNull(live);
            Assert.Equal("tft", live.GameId);
        }
        finally { loader.Unload(); }
    }

    [Theory]
    [InlineData("TftAugmentClickTracker")]
    [InlineData("TftFinalBoardReader")]
    [InlineData("TftCompMatcher")]
    [InlineData("TftCompBoardEvidence")]
    [InlineData("TftHiddenTraitEstimator")]
    [InlineData("TftPluginCompAnalysis")]
    public void SpecializedNativeImplementationsAreNotInTheBaseBinary(string typeName)
    {
        var name = $"OwlRec.Core.Games.{typeName}";
        Assert.Null(typeof(OwlRecOrchestrator).Assembly.GetType(name));
        Assert.NotNull(typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly.GetType(name));
    }

    [Fact]
    public void BasicCaptureObserverLivesInCoreAndEnrichmentLivesInTheHelper()
    {
        var host = typeof(OwlRecOrchestrator).Assembly;
        var plugIn = typeof(OwlRec.Plugin.TftAugments.TftAugmentPluginEntry).Assembly;
        Assert.Same(host, typeof(TeamfightTacticsIntegration).Assembly);
        Assert.Null(plugIn.GetType(typeof(TeamfightTacticsIntegration).FullName!));
        const string extras = "OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras";
        Assert.Null(host.GetType(extras));
        Assert.NotNull(plugIn.GetType(extras));
    }

    [Fact]
    public void GenericRecordingStartsWithReplayBeforeAnyMatchEvents()
    {
        var profile = new GameProfile { GameId = "tft", RecordingMode = RecordingMode.FullMatch };
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(profile));
        profile.RecordingMode = RecordingMode.FullGame;
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(profile));
        profile.RecordingMode = RecordingMode.ManualOnly;
        Assert.Equal(RecordingMode.ManualOnly, OwlRecOrchestrator.ResolveGameLaunchMode(profile));
        profile.RecordingMode = RecordingMode.ReplayBufferAndHighlights;
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(profile));
    }

    private static FieldInfo Field(string name) => typeof(OwlRecOrchestrator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static void SetPrivateField(OwlRecOrchestrator host, string name, object value) => Field(name).SetValue(host, value);
    private static object? GetPrivateField(OwlRecOrchestrator host, string name) => Field(name).GetValue(host);

    private sealed class TestArea : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl_boundary_test_{Guid.NewGuid():N}");
        public AppPaths Paths => new(Path.Combine(_root, "appdata"), null, Path.Combine(_root, "Plugins", "tft-augments"));

        public void WritePlugin(bool withManifest, bool corruptHash = false)
        {
            var path = Paths;
            Directory.CreateDirectory(path.TftAugmentPluginDir);
            File.WriteAllText(path.TftAugmentCatalogPath, "[]");
            var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "OwlRec.Plugin.TftAugments.dll"));
            File.WriteAllBytes(path.TftAugmentPluginDllPath, bytes);
            if (withManifest)
            {
                var manifest = new TftPluginManifest("2.9.22", Path.GetFileName(path.TftAugmentPluginDllPath), bytes.LongLength,
                    corruptHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(bytes)));
                File.WriteAllText(path.TftAugmentPluginManifestPath, JsonSerializer.Serialize(manifest, OwlJsonOptions.Default));
            }
        }

        public void Dispose()
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(pool);
            var root = Path.GetFullPath(_root);
            if (root.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl_boundary_test_")), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(root) && !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class AnalysisOnlyPlugin : ITftAugmentAnalyzer
    {
        public Task<TftAugmentReview> AnalyzeAsync(ClipRecord clip, string ffmpegPath, IReadOnlyList<TftAugmentCardInfo> cards,
            string? iconsDirectory, CancellationToken ct, Action<TftAugmentReviewProgress>? onProgress = null) =>
            Task.FromResult(new TftAugmentReview("Ready", []));
    }

    private sealed class FakeLiveIntegration : ITftLiveGameIntegration
    {
        public string GameId => "tft";
        public bool Disposed { get; private set; }
        public MatchResultInfo? LastMatchResult => null;
        public event Action<MatchInfo>? MatchStarted { add { } remove { } }
        public event Action<MatchResultInfo>? MatchEnded { add { } remove { } }
        public event Action<DetectedGameEvent>? GameEventDetected { add { } remove { } }
        public Task StartMonitoringAsync(int processId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StartMonitoringAsync(int processId, string? executablePath, bool standaloneClient,
            Func<(string RerollKey, string BuyXpKey)> hotkeys, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopMonitoringAsync() => Task.CompletedTask;
        public IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
            double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents) => [];
        public IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset) => [];
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
