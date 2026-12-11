using System.Collections.Concurrent;
using System.Reflection;
using OwlRec.Core.Services;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Storage;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftPostgameTitleTests : IDisposable
{
    private const string DefaultTitle = "聯盟戰棋 · 第 1 名 · 前四勝出";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"owl-tft-title-{Guid.NewGuid():N}");
    private static readonly TftFinalBoard Board = new([new("DA_Jax19", 2, []), new("DA_Bard19", 2, [])], 19);
    private static readonly TftFinalTrait Measured = new("Jazz", "Jazz", 2, 2, 3, 12, "left_bar");
    private static readonly TftTraitCatalogItem[] Traits = [new("Jazz", "Jazz", "en_US")];
    private static readonly TftChampionInfo[] Champions = [
        new("DA_Jax19", "Jax", 2, "en_US"), new("DA_Bard19", "Bard", 3, "en_US")
    ];

    [Fact]
    public void QueuedSonaBoardShowsConfirmedClassesWithoutClaimingHerBandOrCompletingReview()
    {
        var board = new TftFinalBoard([new("DA_Annie19", 2, []), new("DA_Shyvana19", 2, []),
            new("DA_Sona19", 2, [])], 19);
        TftChampionInfo[] champions = [
            new("DA_Annie19", "Annie", 2, "en_US") { Traits = ["Juggernaut", "Ionic Spark"] },
            new("DA_Shyvana19", "Shyvana", 4, "en_US") { Traits = ["Juggernaut", "Ionic Spark"] },
            new("DA_Sona19", "Sona", 7, "en_US") { Traits = ["Producer"] }
        ];
        TftTraitCatalogItem[] traits = [
            new("DA_Juggernaut19", "Juggernaut", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_IonicSpark19", "Ionic Spark", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_Sona19_UniqueTrait", "Producer", "en_US", Breakpoints: [new(1, 1)])
        ];
        var comp = new TftPluginCompAnalysis();
        Assert.Null(comp.ReadBoardTraits(board, champions, traits, 20));
        var confirmed = comp.ReadPartialBoardTraits(board, champions, traits, 20);
        Assert.NotNull(confirmed);
        Assert.Equal(["DA_Juggernaut19", "DA_Sona19_UniqueTrait"], confirmed.Select(t => t.ApiName));
        Assert.Null(comp.ReadPartialBoardTraits(board with { GamePatch = "19.2" }, champions, traits, 20));

        var queued = new TftAugmentReview("Queued", []);
        var view = OwlRecOrchestrator.ApplyTftBoardPreview(queued, confirmed, null, "Paused");
        Assert.Equal("Queued", view?.State);
        Assert.Equal(confirmed, view?.FinalTraits);
        Assert.Null(view?.ShopRounds);
        Assert.Null(view?.DetectedComp);
        Assert.Equal("Paused", OwlRecOrchestrator.ApplyTftBoardPreview(null, confirmed, null, "Paused")?.State);
        var alreadyScanned = queued with { State = "Ready", FinalTraits = [Measured] };
        Assert.Same(alreadyScanned, OwlRecOrchestrator.ApplyTftBoardPreview(alreadyScanned, confirmed, null, "Queued"));
    }

    [Fact]
    public async Task ActualNewAnalyzerAwaitsTraitCheckpointBeforeShopAndOnlyPublishesOneCheckpoint()
    {
        var invoke = TftPostgameTitlePhase.Bind(new TftAugmentPluginEntry());
        Assert.NotNull(invoke);
        var progress = new ConcurrentQueue<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishTitle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkpoints = 0;
        var fixture = new ClipRecord { Id = "synthetic", GameId = "tft", Title = DefaultTitle,
            FilePath = Path.Combine(_root, "does-not-exist.mp4"), DurationSeconds = 30,
            Metadata = new() { TftFinalBoard = Board } };
        TftChampionInfo[] champions = Champions.Select(c => c with { Traits = ["Jazz"] }).ToArray();
        TftTraitCatalogItem[] traits = [new("DA_Jazz19", "Jazz", "en_US", Breakpoints: [new(2, 1)])];
        TftCompCatalogEntry guide = new("jazz-test", "Jazz comp", "A", 19, ["DA_Jax19"],
            [new() { ["Jazz"] = 2 }], [["DA_Jax19", "DA_Bard19"]], false, null, TftCompSources.Choko);
        var composition = new TftPluginCompAnalysis();
        var repo = new SqliteClipRepository(Path.Combine(_root, "clips.db"));
        await repo.InsertClipAsync(fixture);
        var analysis = invoke(fixture, "not-used", [], champions, traits, null, new(false, true, true),
            _ => progress.Enqueue("TraitsPreview"), async (checkpoint, token) =>
            {
                Interlocked.Increment(ref checkpoints);
                Assert.Equal("Queued", checkpoint.State);
                Assert.Null(checkpoint.ShopRounds);
                progress.Enqueue("TitleCheckpoint");
                entered.TrySetResult();
                await finishTitle.Task.WaitAsync(token);
                var evidence = TftPostgameTitlePhase.VerifiedTraits(checkpoint.FinalTraits);
                Assert.Equal("final_board", Assert.Single(evidence).Source);
                var match = composition.MatchForAutoTitle(evidence, [new(TftCompSources.Choko, "cached", [guide])],
                    traits, champions, Board);
                var title = composition.TryBuildAutoTitle(fixture, match, evidence);
                Assert.Equal("Jazz comp", title);
                Assert.True(await repo.TryUpdateTftAutoTitleAsync(fixture.Id, DefaultTitle, null, title!, token));
                progress.Enqueue("TitleCommitted");
            }, CancellationToken.None, tick => progress.Enqueue(tick.Phase));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(analysis.IsCompleted);
            Assert.Equal(["ReadingFinalBoard", "TraitsPreview", "TitleCheckpoint"], progress.ToArray());
        }
        finally { finishTitle.TrySetResult(); }
        Assert.Equal("Ready", (await analysis.WaitAsync(TimeSpan.FromSeconds(5))).State);
        Assert.Equal(1, checkpoints);
        Assert.Equal(["ReadingFinalBoard", "TraitsPreview", "TitleCheckpoint", "TitleCommitted", "AnalyzingShop", "Done"], progress.ToArray());
        Assert.Equal("Jazz comp", (await repo.GetClipByIdAsync(fixture.Id))?.Title);
        Assert.Null(TftPostgameTitlePhase.Bind(new LegacyAnalyzer()));
    }

    [Fact]
    public async Task CancellationDuringTraitCheckpointNeverStartsTheShopPass()
    {
        var invoke = TftPostgameTitlePhase.Bind(new TftAugmentPluginEntry())!;
        using var cts = new CancellationTokenSource();
        var progress = new ConcurrentQueue<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new ClipRecord { Id = "paused", GameId = "tft", FilePath = Path.Combine(_root, "does-not-exist.mp4") };
        var analysis = invoke(fixture, "not-used", [], Champions, Traits, null, new(false, true, true),
            null, async (_, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }, cts.Token, tick => progress.Enqueue(tick.Phase));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await analysis.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["AnalyzingTraits"], progress.ToArray());
    }

    [Fact]
    public void AutoTitleRequiresMeasuredTraitsAndAConfidentUniqueSameSetGuide()
    {
        var measured = TftPostgameTitlePhase.MeasuredTraits([Measured, Measured with { Source = "deduced" },
            Measured with { Count = 0 }, Measured with { Source = "both" }]);
        Assert.Equal(Measured, Assert.Single(measured));
        var analysis = new TftPluginCompAnalysis();
        var comp = Comp("official", TftCompSources.Choko, "A");
        var cached = new TftCompCatalogResult(TftCompSources.Choko, "cached", [comp]);
        Assert.Equal("official", analysis.MatchForAutoTitle(measured, [cached], Traits, Champions, Board)?.Name);
        Assert.Null(analysis.MatchForAutoTitle([], [cached], Traits, Champions, Board));
        Assert.Null(analysis.MatchForAutoTitle(measured, [cached with { Status = "stale" }], Traits, Champions, Board));
        Assert.Null(analysis.MatchForAutoTitle(measured, [cached], Traits, Champions, Board with { SetNumber = 18 }));
        var ambiguous = cached with { Entries = [comp, Comp("runner-up", TftCompSources.Choko, "S")] };
        Assert.Null(analysis.MatchForAutoTitle(measured, [ambiguous], Traits, Champions, Board));
        Assert.NotNull(analysis.Analyze(new("Ready", [], FinalTraits: measured), [ambiguous], Traits, Champions, 12, Board).DetectedComp);

        static TftCompCatalogEntry Comp(string id, string source, string tier) => new(id, id, tier, 19,
            ["DA_Jax19"], [new() { ["Jazz"] = 2 }], [["DA_Jax19", "DA_Bard19"]], false, null, source);
    }

    [Theory]
    [InlineData(false, "Clear guide")]
    [InlineData(true, null)]
    public void ConflictingProviderOnlyBlocksTitleIfItsGuideIsAlsoDistinct(bool distinctRival, string? expected)
    {
        string[] played = ["DA_Viego19", "DA_Zed19", "DA_Leona19", "DA_Yasuo19", "DA_Yone19", "DA_Ahri19", "DA_Bard19"];
        string[] rivalRoster = [.. played.Skip(2), "DA_Poppy19", "DA_Nami19"];
        TftFinalBoard board = new(played.Select(id => new TftBoardUnit(id, 2, [])).ToArray(), 19);
        TftCompCatalogEntry clear = new("clear", "Clear guide", "B", 19, ["DA_Viego19"],
            [new() { ["Jazz"] = 2 }], [played], false, null, TftCompSources.Academy);
        TftCompCatalogEntry rival = new("rival", "Rival guide", "B", 19, ["DA_Yasuo19"],
            [new() { ["Jazz"] = 2 }], [rivalRoster], false, null, TftCompSources.Choko);
        TftCompCatalogEntry[] alternatives = distinctRival ? [rival] : [rival, rival with { Id = "rival-alt" }];
        TftCompCatalogResult[] catalogs = [new(TftCompSources.Academy, "cached", [clear]),
            new(TftCompSources.Choko, "cached", alternatives)];
        var analysis = new TftPluginCompAnalysis();
        var view = analysis.Analyze(new("Queued", [], FinalTraits: [Measured]), catalogs, Traits, [], 12, board);
        Assert.Equal("Rival guide", view.CompProviderReviews![1].Match?.Name);
        Assert.Equal(expected, view.DetectedComp?.CompId is null ? null : view.DetectedComp.Name);
        Assert.Equal(expected, analysis.MatchForAutoTitle([Measured], catalogs, Traits, [], board)?.Name);
        Assert.Equal(expected, analysis.MatchForPreferredAutoTitle([Measured], catalogs, Traits, [], board, "zh")?.Name);
        Assert.Equal("Queued", view.State);
    }

    [Theory]
    [InlineData("zh", "K/DA 妮可")]
    [InlineData("en", "Neeko reroll")]
    public async Task PreferredNameUsesActualLanguageAndFallsBackOnlyWhenNeeded(string language, string expected)
    {
        var paths = new AppPaths(Path.Combine(_root, "localized-profile"));
        await using var host = new OwlRecOrchestrator(paths);
        host.CurrentSettings.TftCompTitleLanguage = language;
        var clip = new ClipRecord { Id = "localized-title", GameId = "tft", Title = DefaultTitle, Metadata = new() { TftFinalBoard = Board } };
        await host.Repository.InsertClipAsync(clip);
        var phase = typeof(OwlRecOrchestrator).GetMethod("TryApplyCompletedTftTitleAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var composition = new TftPluginCompAnalysis();
        TftCompCatalogEntry Guide(string name, string provider) => new(provider, name, "A", 19,
            ["DA_Jax19"], [new() { ["Jazz"] = 2 }], [["DA_Jax19", "DA_Bard19"]], false, null, provider);
        // The provider is deliberately opposite of the string's language.
        var zh = new TftCompCatalogResult(TftCompSources.Academy, "live", [Guide("K/DA 妮可", TftCompSources.Academy)]);
        var en = new TftCompCatalogResult(TftCompSources.Choko, "cached", [Guide("Neeko reroll", TftCompSources.Choko)]);
        TftFinalTrait[] evidence = [Measured];
        TftAugmentReview review = new("Ready", [], FinalTraits: evidence);
        Task Apply(params TftCompCatalogResult[] catalogs) => (Task)phase.Invoke(host,
            [clip, review, composition, catalogs, Traits, Champions, Board, CancellationToken.None])!;
        await Apply(zh, en);
        Assert.Equal(expected, (await host.Repository.GetClipByIdAsync(clip.Id))?.Title);
        var (preferred, alternate, alternateName) = language == "zh" ? (zh, en, "Neeko reroll") : (en, zh, "K/DA 妮可");
        await Apply(preferred with { Status = "unavailable" }, alternate);
        Assert.Equal(alternateName, (await host.Repository.GetClipByIdAsync(clip.Id))?.Title);
        await Apply(preferred with { Status = "stale" }, alternate);
        Assert.Equal(alternateName, (await host.Repository.GetClipByIdAsync(clip.Id))?.Title);
        await Apply(preferred with { Entries = [preferred.Entries[0], preferred.Entries[0] with { Id = "another-match" }] }, alternate);
        Assert.Equal(alternateName, (await host.Repository.GetClipByIdAsync(clip.Id))?.Title);
        Assert.Null(composition.MatchForPreferredAutoTitle(evidence, [preferred with { Status = "stale" }, alternate with { Entries = [] }],
            Traits, Champions, Board, language));
        Assert.Null(composition.MatchForPreferredAutoTitle([], [zh, en], Traits, Champions, Board, language));
        await host.Repository.UpdateClipTitleAsync(clip.Id, "My own title");
        await Apply(zh, en);
        Assert.Equal("My own title", (await host.Repository.GetClipByIdAsync(clip.Id))?.Title);
    }

    [Fact]
    public async Task AutoTitleCasDoesNotOverwriteManualTitlesEvenWhenTextIsTheDefaultOrClipWasDeleted()
    {
        var repo = new SqliteClipRepository(Path.Combine(_root, "clips.db"));
        var auto = new ClipRecord { Id = "auto", GameId = "tft", Title = DefaultTitle, Metadata = new() { TftFinalBoard = Board } };
        var sameText = new ClipRecord { Id = "same-text", GameId = "tft", Title = DefaultTitle };
        var manual = new ClipRecord { Id = "manual", GameId = "tft", Title = DefaultTitle };
        var deleted = new ClipRecord { Id = "deleted", GameId = "tft", Title = DefaultTitle };
        foreach (var item in new[] { auto, sameText, manual, deleted }) await repo.InsertClipAsync(item);
        await repo.UpdateClipTitleAsync(manual.Id, "手動標題");
        await repo.UpdateClipTitleAsync(sameText.Id, DefaultTitle);
        Assert.True(await repo.SoftDeleteClipAsync(deleted.Id, DateTimeOffset.UtcNow));
        await repo.UpdateClipMetadataAsync(auto.Id, new ClipMetadata { TftFinalBoard = Board, MissionName = "other metadata survived" });
        Assert.False(await repo.TryUpdateTftAutoTitleAsync(manual.Id, DefaultTitle, null, "不可蓋掉"));
        Assert.False(await repo.TryUpdateTftAutoTitleAsync(sameText.Id, DefaultTitle, null, "不可蓋掉"));
        Assert.False(await repo.TryUpdateTftAutoTitleAsync(deleted.Id, DefaultTitle, null, "不可復活"));
        Assert.True(await repo.TryUpdateTftAutoTitleAsync(auto.Id, DefaultTitle, null, "爵士樂 · 第 1 名"));
        Assert.False(await repo.TryUpdateTftAutoTitleAsync(auto.Id, DefaultTitle, null, "不可使用舊標題快照"));
        var saved = (await repo.GetClipByIdAsync(auto.Id))!;
        Assert.Equal("爵士樂 · 第 1 名", saved.Title);
        Assert.Equal(saved.Title, saved.Metadata?.TftAutoCompTitle);
        Assert.Equal("other metadata survived", saved.Metadata?.MissionName);
        Assert.Equal(Board.Units.Select(u => u.ChampionId), saved.Metadata?.TftFinalBoard?.Units.Select(u => u.ChampionId));
    }

    [Fact]
    public async Task CompletedReviewNamesTheSavedClipFromTheFinalBoardAndKeepsManualEdits()
    {
        var paths = new AppPaths(Path.Combine(_root, "profile"));
        await using var host = new OwlRecOrchestrator(paths);
        var completed = typeof(OwlRecOrchestrator).GetMethod("TryApplyCompletedTftTitleAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var compAnalysis = new TftPluginCompAnalysis();
        var guide = new TftCompCatalogEntry("fixture", "確認陣容", "A", 19, ["DA_Jax19"],
            [new() { ["Jazz"] = 2 }], [["DA_Jax19", "DA_Bard19"]], false, null, TftCompSources.Choko);
        TftCompCatalogResult[] catalogs = [new(TftCompSources.Choko, "cached", [guide])];
        var trait = Measured with { Source = "final_board" };
        var matchStart = DateTimeOffset.UtcNow.AddMinutes(-30);
        var clip = new ClipRecord { Id = "board-late-title", GameId = "tft", Title = DefaultTitle,
            Metadata = new() { MatchStartedAtUtc = matchStart } };
        await host.Repository.InsertClipAsync(clip);
        var published = new List<ClipRecord>();
        host.ClipUpdated += published.Add;

        Task Apply(string state) => (Task)completed.Invoke(host,
            [clip, new TftAugmentReview(state, [], FinalTraits: [trait]), compAnalysis, catalogs, Traits, Champions,
                null, CancellationToken.None])!;

        await Apply("Queued");
        await Apply("Ready");
        Assert.Equal(DefaultTitle, (await host.Repository.GetClipByIdAsync(clip.Id))!.Title);
        await host.Repository.UpdateClipMetadataAsync(clip.Id, new() { TftFinalBoard = Board, MatchStartedAtUtc = matchStart });
        await host.Repository.QueueTftAugmentReviewAsync(clip.Id);
        await host.Repository.SaveTftAugmentReviewAsync(clip.Id, new("Ready", [], FinalTraits: [trait]), default);
        await Apply("Ready");
        Assert.Equal("確認陣容", (await host.Repository.GetClipByIdAsync(clip.Id))!.Title);
        Assert.Equal("確認陣容", Assert.Single(published).Title);
        await host.Repository.UpdateClipTitleAsync(clip.Id, "我自己的標題 · 第 1 名");
        await host.Repository.UpdateClipAfterSessionAppendAsync(clip.Id, "錄影中的自動標題", "", "", 10, 100,
            new() { TftFinalBoard = Board, MatchStartedAtUtc = matchStart }, []);
        await host.Repository.UpdateClipTitleAndMetadataAsync(clip.Id, "聯盟戰棋 對局",
            new() { TftFinalBoard = Board, MatchStartedAtUtc = matchStart });
        await Apply("Ready");
        var manuallyNamed = (await host.Repository.GetClipByIdAsync(clip.Id))!;
        Assert.True(manuallyNamed.Metadata?.TftTitleManuallyEdited);
        Assert.Equal("我自己的標題 · 第 1 名", manuallyNamed.Title);
        Assert.Single(published);
    }

    private sealed class LegacyAnalyzer : ITftAugmentAnalyzer
    {
        public Task<TftAugmentReview> AnalyzeAsync(ClipRecord clip, string ffmpegPath, IReadOnlyList<TftAugmentCardInfo> cards,
            string? iconsDirectory, CancellationToken ct, Action<TftAugmentReviewProgress>? progress = null) => Task.FromResult(new TftAugmentReview("Ready", []));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
