using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftFinalBoardTraitsTests
{
    private static readonly TftChampionInfo[] Champions =
    [
        new("DA_Annie19", "Annie", 4, "en_US", Traits: ["IonicSpark", "Arcanist"]),
        new("DA_Aurora19", "Aurora", 5, "en_US", Traits: ["IonicSpark"]),
        new("DA_Garen19", "Garen", 5, "en_US", Traits: ["Synthwave", "Choreographer"]),
        new("DA_Yuumi19", "Yuumi", 4, "en_US", Traits: ["Ill Beats", "Arcanist"])
    ];

    private static readonly TftTraitCatalogItem[] Traits =
    [
        new("DA_IonicSpark19", "Ionic Spark", "en_US", Breakpoints: [new(3, 1), new(5, 2)]),
        new("DA_Arcanist19", "Arcanist", "en_US", Breakpoints: [new(2, 1)]),
        new("DA_Garen19_UniqueTrait", "Synthwave", "en_US", Breakpoints: [new(1, 1)]),
        new("DA_Choreographer19", "Choreographer", "en_US", Breakpoints: [new(2, 1)]),
        new("DA_IllBeats19", "Illbeats", "en_US", Breakpoints: [new(2, 1)]),
        new("DA_Virtuosos19", "Classical", "en_US", Breakpoints: [new(2, 1), new(4, 2)])
    ];

    private static readonly TftFinalBoard Board = new(
    [
        new("DA_Annie19", 3, ["DA_IonicSpark19_Emblem", "DA_Virtuosos19_Emblem"]),
        new("DA_19_Annie", 1, []),
        new("DA_Aurora19", 2, ["DA_Virtuosos19_Emblem"]),
        new("DA_Garen19", 1, ["DA_IllBeats19_Emblem", "DA_IonicSpark19_Emblem", "TFT_Item_InfinityEdge"]),
        new("DA_Yuumi19", 1, [])
    ], 19);

    [Fact]
    public async Task TraitsOnlyReviewWorksWithoutVideoOrFfmpegAndKeepsBoardSource()
    {
        var clip = new ClipRecord { FilePath = "nonexistent.mp4", DurationSeconds = 60, GameId = "tft",
            Metadata = new() { TftFinalBoard = Board } };
        var result = await new TftAugmentPluginEntry().AnalyzeAsync(clip, "nonexistent-ffmpeg", [], Champions,
            Traits, null, new TftReviewScope(false, false, true), null, CancellationToken.None);

        Assert.Equal("Ready", result.State);
        Assert.Null(result.TraitOverflowCount);
        Assert.Equal(result.FinalTraits, HostTraitEvidence.RemoveLegacyEstimates(result).FinalTraits);
        Assert.Collection(result.FinalTraits!,
            t => Check(t, "DA_IonicSpark19", 3, 5),
            t => Check(t, "DA_Arcanist19", 2, null),
            t => Check(t, "DA_IllBeats19", 2, null),
            t => Check(t, "DA_Virtuosos19", 2, 4),
            t => Check(t, "DA_Garen19_UniqueTrait", 1, null));
        // Board counts are not independent visual evidence for changing a user's title.
        Assert.Empty(TftPostgameTitlePhase.MeasuredTraits(result.FinalTraits));
    }

    [Fact]
    public async Task LibraryUsesOnlyPersistedFinalBoardWhileAnalysisIsQueuedOrUnavailable()
    {
        var root = Directory.CreateTempSubdirectory("owl-library-final-board-");
        try
        {
            var repo = new SqliteClipRepository(Path.Combine(root.FullName, "clips.db"));
            var start = DateTimeOffset.UnixEpoch.AddDays(20700);
            var valid = new ClipRecord { Id = "late", GameId = "tft", FilePath = "missing.mp4", ClipType = ClipType.AutoHighlight,
                DurationSeconds = 77, Metadata = new() { MatchStartedAtUtc = start,
                    TftShopActionHints = Enumerable.Range(0, 800)
                        .Select(i => new TftShopActionHint(i / 12.0, start.AddMilliseconds(i * 83.0), "Reroll", "Keyboard")).ToList() } };
            Assert.True(System.Text.Json.JsonSerializer.Serialize(valid.Metadata, OwlJsonOptions.Default).Length > 65_536);
            var ids = new[] { valid.Id, "other-patch", "wrong-set", "empty", "no-board", "deleted" };
            await repo.InsertClipAsync(valid);
            await repo.QueueTftAugmentReviewAsync(valid.Id);
            await repo.InsertClipAsync(new ClipRecord { Id = "other-patch", GameId = "tft", FilePath = "missing2.mp4",
                DurationSeconds = 77, Metadata = new() { TftFinalBoard = Board with { GamePatch = "19.2" } } });
            await repo.InsertClipAsync(new ClipRecord { Id = "wrong-set", GameId = "tft", FilePath = "wrongset.mp4",
                DurationSeconds = 77, Metadata = new() { TftFinalBoard = Board with { SetNumber = 18, GamePatch = "16.24" } } });
            await repo.InsertClipAsync(new ClipRecord { Id = "empty", GameId = "tft", FilePath = "missing3.mp4",
                DurationSeconds = 77, Metadata = new() { TftFinalBoard = Board with { Units = [new("DA_Annie19", 1, [])] } } });
            await repo.InsertClipAsync(new ClipRecord { Id = "no-board", GameId = "tft", FilePath = "missing4.mp4",
                DurationSeconds = 77 });
            await repo.InsertClipAsync(new ClipRecord { Id = "deleted", GameId = "tft", FilePath = "missing5.mp4",
                DurationSeconds = 77, Metadata = new() { TftFinalBoard = Board } });
            Assert.True(await repo.SoftDeleteClipAsync("deleted", DateTimeOffset.UtcNow));
            var oldRows = new TftFinalTrait[] { new("DA_Arcanist19", "Measured", 2, 1, null, 30, "left_bar") };
            var saved = new Dictionary<string, TftFinalTrait[]> { ["empty"] = oldRows, ["other-patch"] = oldRows };
            Assert.Empty(await repo.GetCachedTftLibraryTraitsAsync(ids));
            Assert.Empty(await repo.GetTftLibraryFinalBoardsAsync([valid.Id], default));
            var evidence = new TftLateFinalBoard(start, start.AddSeconds(77), Board with { GamePatch = "16.24" },
                new TftLocalMatchLink(18382, 1100, null, 19));
            Assert.Empty(await repo.SaveLateTftFinalBoardAsync([valid.Id], evidence with { StartedAtUtc = start.AddDays(-1) }));
            Assert.Empty(await repo.GetTftLibraryFinalBoardsAsync([valid.Id], default));
            Assert.Equal([valid.Id], await repo.SaveLateTftFinalBoardAsync([valid.Id], evidence));
            var boards = await repo.GetTftLibraryFinalBoardsAsync(ids, default);
            Assert.Equal(4, boards.Count);
            var early = OwlRecOrchestrator.ResolveEarlyTftLibraryTraits(saved, boards,
                new TftPluginCompAnalysis(), Champions, Traits);
            Assert.Contains(early[valid.Id], row => row is { ApiName: "DA_Virtuosos19", Count: 2, Source: "final_board", OffsetSeconds: 77 });
            Assert.Empty(early["empty"]); // An authoritative empty roster-derived result clears earlier OCR.
            Assert.Same(oldRows, early["other-patch"]); // Never reinterpret a newer recorded patch as 19.1.
            Assert.False(early.ContainsKey("wrong-set"));
            Assert.False(early.ContainsKey("no-board"));
            Assert.False(early.ContainsKey("deleted"));
            Assert.Equal("Queued", (await repo.GetTftAugmentReviewAsync(valid.Id))?.State);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingOrConflictingEvidenceFallsBackRatherThanDroppingAUnitOrEmblem()
    {
        Assert.Null(TftFinalBoardTraits.Resolve(null, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board with { SetNumber = 18 }, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board with { GamePatch = "19.2" }, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board with { Units = [.. Board.Units, new("DA_Unknown19", 1, [])] }, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board with { Units = [new("DA_Annie19", 1, null)] }, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board with { Units = [new("DA_Annie19", 1, ["DA_Unknown19_Emblem"])] }, Champions, Traits, 60));
        Assert.Null(TftFinalBoardTraits.Resolve(Board, Champions, Traits.Where(t => !t.ApiName.Contains("Virtuosos")).ToArray(), 60));
    }

    [Fact]
    public async Task ConfirmedProdigyEmblemAliasDoesNotBlockTheWholeBoardWhileReviewIsPaused()
    {
        const string riotItem = "TFT_Emblem_CHANGEME";
        var board = new TftFinalBoard([new("DA_Neeko19", 3, []), new("DA_BaronNashor19", 1, [riotItem, riotItem])], 19);
        TftChampionInfo[] champions = [new("DA_Neeko19", "Neeko", 2, "en_US", Traits: ["Prodigy"]),
            new("DA_BaronNashor19", "Baron Nashor", 7, "en_US", Traits: ["OneMonsterBand"])];
        TftTraitCatalogItem[] traits = [new("DA_Prodigy19", "Prodigy", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_BaronNashor19_UniqueTrait", "One Monster Band", "en_US", Breakpoints: [new(1, 3)])];
        var analysis = new TftPluginCompAnalysis();
        var display = analysis.ReadBoardTraits(board, champions, traits, 60);
        Assert.NotNull(display);
        var paused = OwlRecOrchestrator.ApplyTftBoardPreview(new("Paused", []), display, null, "Paused");
        Assert.Equal("Paused", paused?.State);
        Assert.Null(paused?.CompProviderReviews);
        Check(Assert.Single(paused!.FinalTraits!, t => t.ApiName == "DA_Prodigy19"), "DA_Prodigy19", 2, null);
        Assert.Contains(paused.FinalTraits!, t => t.ApiName == "DA_BaronNashor19_UniqueTrait");

        var clip = new ClipRecord { GameId = "tft", FilePath = "missing.mp4", DurationSeconds = 60, Metadata = new() { TftFinalBoard = board } };
        var phases = new List<string>();
        var analyzed = await new TftAugmentPluginEntry().AnalyzeAsync(clip, "missing-ffmpeg", [], champions,
            traits, null, new(false, false, true), null, CancellationToken.None, p => phases.Add(p.Phase));
        Assert.Equal(["ReadingFinalBoard", "Done"], phases);
        Assert.Equal(display.Select(t => (t.ApiName, t.Count)), analyzed.FinalTraits!.Select(t => (t.ApiName, t.Count)));

        Assert.Null(analysis.ReadBoardTraits(board with { GamePatch = "19.2" }, champions, traits, 60));
        Assert.Null(TftCompBoardEvidence.ReadEmblemTrait(riotItem, 18, null));
        Assert.Null(TftCompBoardEvidence.ReadEmblemTrait(riotItem, 19, "19.2"));
        Assert.Null(TftCompBoardEvidence.ReadEmblemTrait(riotItem + "_unknown", 19, "19.1"));
        Assert.Equal("DA_Prodigy19", TftCompBoardEvidence.ReadEmblemTrait(riotItem, 19, "19.1"));
    }

    [Fact]
    public void ValidBoardCanHaveNoActiveTraitsWithoutInventingOne()
    {
        var board = Board with { Units = [new("DA_Annie19", 1, [])] };
        Assert.Empty(TftFinalBoardTraits.Resolve(board, Champions, Traits, 60)!);
    }

    [Fact]
    public void KdaCountsDistinctFieldedStarsAndDoesNotClaimTheQuestTier()
    {
        TftChampionInfo[] champions = [.. Champions, new("DA_Lillia19", "Lillia", 1, "en_US", Traits: ["K/DA"])];
        TftTraitCatalogItem[] traits = [.. Traits,
            new("DA_KDA19", "K/DA", "en_US", Breakpoints: [new(3, 1), new(5, 2), new(15, 3), new(21, 4)])];
        var board = Board with { Units =
        [
            new("DA_Lillia19", 9, ["DA_KDA19_Emblem"]),
            new("DA_19_Lillia", 2, []),
            new("DA_Annie19", 8, ["DA_KDA19_Emblem"])
        ] };
        var row = Assert.Single(TftFinalBoardTraits.Resolve(board, champions, traits, 60)!);
        Check(row, "DA_KDA19", 17, 21);
        Assert.Single(HostTraitEvidence.VisibleTraits([row]));
        Assert.Null(TftFinalBoardTraits.Resolve(board with { Units = [.. board.Units,
            new("DA_Aurora19", 4, ["DA_KDA19_Emblem"])] }, champions, traits, 60));
    }

    [Fact]
    public async Task RealSet19BoardCountsAllThreeEquippedEmblemsAndMatchesHudTier()
    {
        TftChampionInfo[] champions =
        [
            new("DA_Qiyana19", "Qiyana", 2, "en_US", Traits: ["TrueDamage", "Renegade"]),
            new("DA_Ekko19", "Ekko", 2, "en_US", Traits: ["TrueDamage", "Juggernaut", "Prodigy"]),
            new("DA_Nasus19", "Nasus", 2, "en_US", Traits: ["Classical", "Bodyguard"]),
            new("DA_Gragas19", "Gragas", 2, "en_US", Traits: ["KDA", "Juggernaut"]),
            new("DA_Evelynn19", "Evelynn", 1, "en_US", Traits: ["KDA", "Renegade"]),
            new("DA_Akali_TrueDamage19", "Akali", 4, "en_US", Traits: ["TrueDamage", "Freestyle"])
        ];
        TftTraitCatalogItem[] traits =
        [
            new("DA_KDA19", "KDA", "en_US", Breakpoints: [new(3, 1), new(5, 2), new(7, 3), new(10, 4)]),
            new("DA_Renegade19", "Renegade", "en_US", Breakpoints: [new(2, 1), new(3, 2), new(4, 3)]),
            new("DA_Virtuosos19", "Classical", "en_US", Breakpoints: [new(2, 1), new(4, 2)]),
            new("DA_TrueDamage19", "TrueDamage", "en_US", Breakpoints: [new(3, 1)]),
            new("DA_Juggernaut19", "Juggernaut", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_Prodigy19", "Prodigy", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_Bodyguard19", "Bodyguard", "en_US", Breakpoints: [new(2, 1)]),
            new("DA_Akali_TrueDamage19_UniqueTrait", "Freestyle", "en_US", Breakpoints: [new(1, 3)])
        ];
        var board = new TftFinalBoard(
        [
            new("DA_Qiyana19", 2, []),
            new("DA_Ekko19", 2, ["DA_Renegade19_Emblem", "DA_KDA19_Emblem"]),
            new("DA_Nasus19", 2, []),
            new("DA_Gragas19", 3, []),
            new("DA_Evelynn19", 2, ["DA_Virtuosos19_Emblem"]),
            new("DA_Akali_TrueDamage19", 1, [])
        ], 19);
        var clip = new ClipRecord { GameId = "tft", FilePath = "no-video.mp4", DurationSeconds = 60,
            Metadata = new() { TftFinalBoard = board } };
        var reviewed = await new TftAugmentPluginEntry().AnalyzeAsync(clip, "no-ffmpeg", [], champions,
            traits, null, new(false, false, true), null, CancellationToken.None);

        Assert.Equal("Ready", reviewed.State);
        Assert.Equal(6, reviewed.FinalTraits!.Count);
        var kda = Assert.Single(reviewed.FinalTraits!, x => x.ApiName == "DA_KDA19");
        Check(kda, "DA_KDA19", 7, 10);
        Assert.Equal(2, kda.ActiveStyle);
        Check(Assert.Single(reviewed.FinalTraits!, x => x.ApiName == "DA_Renegade19"), "DA_Renegade19", 3, 4);
        Check(Assert.Single(reviewed.FinalTraits!, x => x.ApiName == "DA_Virtuosos19"), "DA_Virtuosos19", 2, 4);
        var without = board with { Units = board.Units.Select(x => x with { ItemIds = [] }).ToArray() };
        var baseTraits = TftFinalBoardTraits.Resolve(without, champions, traits, 60)!;
        Assert.Equal(5, Assert.Single(baseTraits, x => x.ApiName == "DA_KDA19").Count);
        Assert.Equal(2, Assert.Single(baseTraits, x => x.ApiName == "DA_Renegade19").Count);
        Assert.DoesNotContain(baseTraits, x => x.ApiName == "DA_Virtuosos19");
    }

    [Fact]
    public void UnknownBandChoiceStillRequiresTheHudBecauseItCanChangeKda()
    {
        const string id = "DA_Sona19";
        var board = Board with { Units = [new(id, 3, [])] };
        TftChampionInfo[] champs = [new(id, id, 5, "en_US", Traits: ["Arcanist"])];
        Assert.Null(TftFinalBoardTraits.Resolve(board, champs, Traits, 60));
    }

    [Theory]
    [InlineData(3, 13, true)]
    [InlineData(2, 12, false)]
    public async Task SeraphineBaseIdDoesNotSendTheKdaBoardThroughOcr(int gragasStars, int kdaStars, bool superstar)
    {
        TftChampionInfo[] champions =
        [
            Champion("Neeko", "KDA", "Encore", "Prodigy"), Champion("Lillia", "KDA", "Bodyguard"),
            Champion("Gragas", "KDA", "Juggernaut"), Champion("Evelynn", "KDA", "Renegade"),
            Champion("Ekko", "TrueDamage", "Juggernaut", "Prodigy"), Champion("Leona", "KDA", "Bodyguard", "Manager"),
            new("DA_Seraphine19_Indie", "Seraphine", 4, "en_US", Traits: ["Indie"])
        ];
        TftTraitCatalogItem[] traits =
        [
            Trait("KDA", 3, 5, 7, 10, 13, 15, 21), Trait("Encore", 2), Trait("Prodigy", 2), Trait("Bodyguard", 2),
            Trait("Juggernaut", 2), Trait("Renegade", 2), Trait("TrueDamage", 3), Trait("Manager", 2),
            new("DA_Seraphine19_SuperstarTrait", "Superstar", "en_US", Breakpoints: [new(1, 3)]),
            new("DA_Seraphine19_IndieTrait", "Indie", "en_US", Breakpoints: [new(1, 3)])
        ];
        var board = Board with { Units =
        [
            new("DA_Neeko19", 3, ["DA_VoidStaff", "DA_RedBuff", "DA_JeweledGauntlet"]),
            new("DA_Lillia19", 3, []),
            new("DA_Gragas19", gragasStars, ["DA_GargoyleStoneplate", "DA_WarmogsArmor", "DA_GargoyleStoneplate"]),
            new("DA_Seraphine19_Indie", 3, ["DA_SpearOfShojin", "DA_JeweledGauntlet", "DA_RabadonsDeathcap"]),
            new("DA_Evelynn19", 3, ["DA_JeweledGauntlet", "DA_HandOfJustice", "DA_SpearOfShojin"]),
            new("DA_Ekko19", 2, []), new("DA_Leona19", 1, ["DA_Component_GiantsBelt", "DA_AdaptiveHelm"])
        ] };
        var phases = new List<string>();
        var clip = new ClipRecord { GameId = "tft", FilePath = "absent.mp4", DurationSeconds = 60,
            Metadata = new() { TftFinalBoard = board } };
        var result = await new TftAugmentPluginEntry().AnalyzeAsync(clip, "absent-ffmpeg", [], champions,
            traits, null, new(false, false, true), null, CancellationToken.None, p => phases.Add(p.Phase));
        Assert.Equal(["ReadingFinalBoard", "Done"], phases);
        Check(Assert.Single(result.FinalTraits!, t => t.ApiName == "DA_KDA19"), "DA_KDA19", kdaStars, superstar ? 15 : 13);
        Assert.Equal(superstar, result.FinalTraits!.Any(t => t.ApiName == "DA_Seraphine19_SuperstarTrait"));
        Assert.DoesNotContain(result.FinalTraits!, t => t.ApiName == "DA_Seraphine19_IndieTrait");

        static TftChampionInfo Champion(string name, params string[] traits) =>
            new($"DA_{name}19", name, 3, "en_US", Traits: traits);
        static TftTraitCatalogItem Trait(string name, params int[] minima) =>
            new($"DA_{name}19", name, "en_US", Breakpoints: minima.Select((n, i) => new TftTraitBreakpoint(n, Math.Min(4, i + 1))).ToArray());
    }

    private static void Check(TftFinalTrait trait, string id, int count, int? next)
    {
        Assert.Equal(id, trait.ApiName);
        Assert.Equal(count, trait.Count);
        Assert.Equal(next, trait.NextBreakpoint);
        Assert.True(trait.ActiveStyle > 0);
        Assert.Equal("final_board", trait.Source);
        Assert.Equal(60, trait.OffsetSeconds);
    }
}
