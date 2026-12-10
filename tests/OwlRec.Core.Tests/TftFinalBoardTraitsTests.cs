using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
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
