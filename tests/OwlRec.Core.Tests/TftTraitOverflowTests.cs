using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftTraitOverflowTests
{
    private static readonly TftTraitCatalogItem[] Traits =
    [
        new("Visible", "Jazz", "en_US", null, null, [new(2, 1), new(4, 3)]),
        new("Unknown", "Disco", "en_US", null, null, [new(1, 3)]),
        new("Hidden", "Punk", "en_US", null, null, [new(2, 1)]),
        new("Another", "Guardian", "en_US", null, null, [new(2, 1)])
    ];

    private static readonly TftChampionInfo[] Champions =
    [
        new("TFT19_Alpha", "Alpha", 2, "en_US", null, ["Visible", "Unknown", "Hidden", "Another"]),
        new("TFT19_Beta", "Beta", 3, "en_US", null, ["Visible", "Hidden"]),
    ];
    private static readonly TftFinalTrait[] Observed =
    [
        new("Visible", "Jazz", 3, 1, 4, 75, "left_bar"),
        new("Unknown", "Disco", 0, 0, null, 75, "left_bar_name"),
    ];
    private static readonly TftFinalBoard Board = new([new("TFT19_Alpha", 2, []), new("TFT19_Beta", 1, [])]);

    [Theory]
    [InlineData("1+", 1)]
    [InlineData("2 +", 2)]
    [InlineData("+9", 9)]
    [InlineData("＋ １２", 12)]
    public void MarkerNeedsStandaloneTextInSidebarAndAgreementAcrossFrames(string text, int count)
    {
        var rect = new TftTraitOverflowReader.Bounds(34, 338, 59, 354);
        TftTraitOverflowReader.Trait[] rows =
        [
            new("Visible", new(63, 248, 158, 275), true),
            new("Unknown", new(65, 300, 143, 327), false),
        ];
        var marker = Assert.IsType<TftTraitOverflowReader.Marker>(TftTraitOverflowReader.ParseMarker(text, rect));
        Assert.Equal(count, TftTraitOverflowReader.ReadFrame([marker, marker], rows)); // Same frame, two OCR passes.
        Assert.Null(TftTraitOverflowReader.ReadFrame([marker], [rows[0], rows[0]]));
        Assert.Null(TftTraitOverflowReader.ReadFrame([marker], rows.Select(t => t with { HasCount = false }).ToArray()));
        Assert.Null(TftTraitOverflowReader.ParseMarker($"Jazz {text}", rect));
        Assert.Null(TftTraitOverflowReader.ParseMarker("2", rect));
        Assert.Null(TftTraitOverflowReader.ParseMarker("+", rect));
        Assert.Null(TftTraitOverflowReader.ParseMarker(text, rect with { Left = 141, Right = 170 }));
        Assert.Null(TftTraitOverflowReader.ReadFrame([marker with { Box = rect with { Top = 224, Bottom = 240 } }], rows));
        Assert.Null(TftTraitOverflowReader.ReadFrame([marker with { Box = rect with { Top = 420, Bottom = 436 } }], rows));
        Assert.Null(TftTraitOverflowReader.ReadFrame([marker, marker with { Count = count + 1 }], rows));
        Assert.Null(TftTraitOverflowReader.ConfirmFinalMarker([new(60, count), new(60, count)], 75));
        Assert.Null(TftTraitOverflowReader.ConfirmFinalMarker([new(60, count), new(66, count + 1)], 75));
        Assert.Null(TftTraitOverflowReader.ConfirmFinalMarker([new(60, count), new(66, count), new(72, null)], 75));
        Assert.Null(TftTraitOverflowReader.ConfirmFinalMarker([new(30, count), new(36, count)], 75));
        Assert.Equal(count, TftTraitOverflowReader.ConfirmFinalMarker([new(60, null), new(66, count), new(72, count)], 75));
    }

    [Fact]
    public void RealPrefixBadgeCanBeFarBelowTwoNameOnlyRowsInTheIconColumn()
    {
        TftTraitOverflowReader.Trait[] rows =
        [new("Traitor", new(43, 48, 93, 62), false), new("Slayer", new(43, 102, 101, 118), false)];
        var rect = new TftTraitOverflowReader.Bounds(-47, 369, -24, 384);
        var badge = Assert.IsType<TftTraitOverflowReader.Marker>(TftTraitOverflowReader.ParseMarker("+9", rect, iconLane: true));
        Assert.Equal(9, TftTraitOverflowReader.ReadFrame([badge], rows));
        Assert.Null(TftTraitOverflowReader.ParseMarker("Trait +9", rect, iconLane: true));
        Assert.Null(TftTraitOverflowReader.ParseMarker("+9", rect with { Left = 80, Right = 106 }, iconLane: true));
        Assert.Null(TftTraitOverflowReader.ReadFrame([badge], [rows[0]]));
        Assert.Null(TftTraitOverflowReader.ReadFrame([badge with { Box = rect with { Top = 96, Bottom = 109 } }], rows));
        Assert.Null(TftTraitOverflowReader.ConfirmFinalMarker([new(68, 9), new(71, 8)], 75));
        Assert.Equal(9, TftTraitOverflowReader.ConfirmFinalMarker([new(65, 9), new(71, 9)], 75));
    }

    [Fact]
    public void BoardIsUsedOnlyBehindAnObservedMarkerAndNeverReplacesVisibleRows()
    {
        var noMarker = TftCompMatcher.SupplementDeducedTraits(Observed, [], [], Champions, Traits, 80, null, Board);
        Assert.Equal(Observed, noMarker.ToArray());
        Assert.Empty(TftCompMatcher.SupplementDeducedTraits([], [], [], Champions, Traits, 80, 2, Board));
        var inferred = TftCompMatcher.SupplementDeducedTraits(Observed, [], [], Champions, Traits, 80, 1, Board);
        Assert.Equal(Observed, inferred.Take(2).ToArray());
        var hidden = Assert.Single(inferred.Skip(2));
        Assert.Equal(("Hidden", 2, "deduced"), (hidden.ApiName, hidden.Count, hidden.Source));

        var doubleHidden = Champions.ToArray();
        doubleHidden[1] = doubleHidden[1] with { Traits = [.. doubleHidden[1].Traits!, "Another"] };
        Assert.Equal(2, TftCompMatcher.SupplementDeducedTraits(Observed, [], [], doubleHidden, Traits, 80, 1, Board).Count);
        Assert.Equal(4, TftCompMatcher.SupplementDeducedTraits(Observed, [], [], doubleHidden, Traits, 80, 2, Board).Count);
    }

    [Fact]
    public void CrossPassConflictKeepsTheObservedNameWithoutAssigningAnActiveTier()
    {
        var one = TftTraitsReviewer.ParseLeftBarOcrText("1 Jazz", Traits, 75);
        var four = TftTraitsReviewer.ParseLeftBarOcrText("4 Jazz", Traits, 75);
        var frame = TftTraitsReviewer.MergeFrameObservations([.. one, .. four]);
        var resolved = Assert.Single(TftTraitsReviewer.CombineFinalTraits(frame, Traits));
        Assert.Equal((0, 0, "left_bar_name"), (resolved.Count, resolved.ActiveStyle, resolved.Source));
        Assert.Equal(resolved, Assert.Single(TftCompMatcher.SupplementDeducedTraits([resolved], [], [], Champions, Traits, 80, 1, Board)));

        var visibleButCountMissing = Assert.Single(TftTraitsReviewer.CombineFinalTraits(
            TftTraitsReviewer.ParseLeftBarOcrText("Punk", Traits, 75), Traits));
        var notOverwritten = TftCompMatcher.SupplementDeducedTraits([.. Observed, visibleButCountMissing], [], [], Champions, Traits, 80, 1, Board);
        var hidden = Assert.Single(notOverwritten, t => t.ApiName == "Hidden");
        Assert.Equal((0, "left_bar_name"), (hidden.Count, hidden.Source));
    }

    [Fact]
    public void AnOldPluginAndOldSavedReviewCannotReviveGuessesViaCompositionOnly()
    {
        var unsupported = new TftFinalTrait("Hidden", "Punk", 2, 1, null, 75, "deduced");
        var oldPlugin = new TftAugmentReview("Ready", [], [], [unsupported]);
        var oldJson = JsonSerializer.Serialize(oldPlugin, OwlJsonOptions.Default);
        Assert.Null(JsonSerializer.Deserialize<TftAugmentReview>(oldJson, OwlJsonOptions.Default)!.TraitOverflowCount);
        var legacy = HostTraitEvidence.RemoveLegacyEstimates(oldPlugin with
        {
            DetectedComp = new("Old invented comp", null, 0.85, "chokomkp"),
            CompProviderReviews = [new("chokomkp", "ok", new("Old invented comp", null, 0.85, "chokomkp"))]
        });
        Assert.Empty(legacy.FinalTraits!);
        Assert.Null(legacy.DetectedComp);
        Assert.Null(legacy.CompProviderReviews);
        Assert.False(TftCompSources.HasCompEvidence(legacy));
        Assert.Empty(TftCompMatcher.SupplementDeducedTraits(legacy.FinalTraits, legacy.Rounds, legacy.ShopRounds, Champions, Traits, 80));

        var newPlugin = new TftAugmentReview("Ready", [], [], Observed) with { TraitOverflowCount = 1 };
        var reloaded = JsonSerializer.Deserialize<TftAugmentReview>(JsonSerializer.Serialize(newPlugin, OwlJsonOptions.Default), OwlJsonOptions.Default)!;
        Assert.Equal(1, reloaded.TraitOverflowCount);
        Assert.Equal(1, OwlRecOrchestrator.MergeTftReviewWithScope(reloaded, oldPlugin, new(false, true, false)).TraitOverflowCount);
        var freshOldPlugin = OwlRecOrchestrator.MergeTftReviewWithScope(reloaded, oldPlugin, new(false, false, true));
        Assert.Null(freshOldPlugin.TraitOverflowCount);
        Assert.Empty(TftCompMatcher.SupplementDeducedTraits(freshOldPlugin.FinalTraits, [], [], Champions, Traits, 80, freshOldPlugin.TraitOverflowCount, Board));
    }
}
