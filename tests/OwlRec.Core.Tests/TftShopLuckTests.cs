using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopLuckTests
{
    private static readonly TftChampionInfo[] Catalog =
    [
        new("DA_19_Ahri", "Ahri", 4, "en_US"),
        new("DA_19_Ahri", "阿璃", 4, "zh_TW"),
        new("DA_Mel19", "Mel", 4, "en_US"),
        new("DA_Leona19", "Leona", 4, "en_US"),
        new("DA_Kayle19", "Kayle", 4, "en_US"),
        new("DA_Bard19", "Bard", 3, "en_US"),
        new("DA_Ziggs19", "Ziggs", 1, "en_US")
    ];

    private static readonly TftShopReviewer.ObservedSlot[] CompleteSlots =
    [
        Read(1, "DA_19_Ahri", purchased: true), Read(2, "DA_Mel19"), Read(3, "DA_19_Ahri"),
        Read(4, "DA_Kayle19"), Read(5, "DA_Bard19")
    ];

    private static TftShopReviewer.ObservedSlot Read(int slot, string id, bool purchased = false)
    {
        var champion = Catalog.First(c => c.Id == id);
        return new(slot, champion.Name, champion.Cost, purchased, ExactChampionId: id);
    }

    private static ClipRecord Clip(double[] actions, int? set = 19)
    {
        return new ClipRecord
        {
            GameId = "tft", DurationSeconds = 28,
            Events = [new("start", "clip", TimelineEventType.Objective, "Stage 3-2", 4, DateTimeOffset.UnixEpoch)],
            Metadata = new ClipMetadata
            {
                TftShopActionHints = actions.Select((offset, index) =>
                    new TftShopActionHint(offset, DateTimeOffset.UnixEpoch, "reroll", index % 2 == 0 ? "key" : "click")).ToList(),
                TftFinalBoard = set is int n ? new TftFinalBoard([new("DA_19_Ahri", 2, null)], n) : null
            }
        };
    }

    private static TftShopReviewer.ObservedShopFrame Before =>
        new(8d, 20, 8, [], LastMatchingVisualOffset: 9d, FirstMatchingVisualOffset: 7.5d);

    private static TftShopReviewer.ObservedShopFrame After(IReadOnlyList<TftShopReviewer.ObservedSlot> cards, int? level = 8) =>
        new(10d, 20, level, cards, LastMatchingVisualOffset: 11d, FirstMatchingVisualOffset: 9.5d);

    [Fact]
    public void DenseFrameEvidenceSeparatesTwoInputsWithoutCountingUnseenRerolls()
    {
        var oldShop = Before with { LastMatchingVisualOffset = 10 };
        var after = After(CompleteSlots) with { OffsetSeconds = 10.2, FirstMatchingVisualOffset = 10.1,
            LastMatchingVisualOffset = 10.3 };
        var clip = Clip([10.02, 10.4]);
        Assert.Equal(0, TftShopLuckAnalyzer.Analyze(clip, [oldShop, after], Catalog).ConfirmedRerolls);
        Assert.Equal(1, TftShopLuckAnalyzer.Analyze(clip,
            [oldShop, after with { HasFocusedRerollFrames = true }], Catalog).ConfirmedRerolls);
        Assert.Equal(0, TftShopLuckAnalyzer.Analyze(Clip([10.02, 10.25]),
            [oldShop, after with { HasFocusedRerollFrames = true }], Catalog).ConfirmedRerolls);
    }

    [Fact]
    public void ExactSameBatchOffersAndConditionalReferenceDoNotInventFreeRollsOrPurchases()
    {
        var next = new TftShopReviewer.ObservedShopFrame(12, 19, 8, [Read(1, "DA_Ziggs19")],
            LastMatchingVisualOffset: 12, FirstMatchingVisualOffset: 11.5);
        var result = TftShopLuckAnalyzer.Analyze(Clip([9.18, 11.20]), [Before, After(CompleteSlots), next], Catalog);

        Assert.Equal(2, result.ConfirmedRerolls); // Zero gold movement did not prevent D confirmation.
        Assert.Null(result.ConfirmedFreeRerolls);
        Assert.Equal(1, result.SampledRerolls);
        Assert.Equal(5, result.SampledSlots);
        Assert.Equal("unknownPatch", result.BaselineStatus);
        Assert.Null(result.BaselinePatch);
        var ahri = Assert.Single(result.Targets, t => t.ChampionId == "DA_19_Ahri");
        Assert.Equal(2, ahri.OfferedCopies);
        Assert.Equal("阿璃", ahri.Names["zh_TW"]);
        Assert.Null(ahri.AcquiredCopies);
        Assert.Null(ahri.ExpectedCopies);
        var reference = Assert.IsType<TftShopLuckAnalyzer.EqualTierReference>(ahri.EqualTierReference);
        Assert.Equal(3, reference.SameTierSlots); // Two Ahri plus Mel; not the unlocked Kayle.
        Assert.Equal(13, reference.OrdinaryChampionCount);
        Assert.Equal(3d / 13d, reference.ExpectedCopies, 10);
        Assert.Equal("16.24.1", reference.CatalogVersion);
        Assert.Null(Assert.Single(result.Targets, t => t.ChampionId == "DA_Kayle19").EqualTierReference);
        Assert.Equal(0, Assert.Single(result.Targets, t => t.ChampionId == "DA_Leona19").OfferedCopies);
        Assert.Equal(0, Assert.Single(result.Targets, t => t.ChampionId == "DA_Ziggs19").OfferedCopies);
    }

    [Fact]
    public void FullDrawStillHasNoAuthoritativeExpectationWithoutTheRecordedSet()
    {
        var result = TftShopLuckAnalyzer.Analyze(Clip([9.18], set: null), [Before, After(CompleteSlots)], Catalog);
        Assert.Equal(5, result.SampledSlots);
        Assert.DoesNotContain(result.Targets, target => target.ChampionId == "DA_Leona19");
        Assert.All(result.Targets, target =>
        {
            Assert.Null(target.ExpectedCopies);
            Assert.Null(target.EqualTierReference);
        });
    }

    [Theory]
    [InlineData("rapid")]
    [InlineData("late")]
    [InlineData("after")]
    [InlineData("no-stage")]
    [InlineData("stage-cut")]
    [InlineData("edit-cut")]
    [InlineData("visual-only")]
    [InlineData("time-gap")]
    public void UncertainDrawOriginDoesNotSupplantExistingRerollAccounting(string kind)
    {
        var clip = Clip(kind switch
        {
            "rapid" => [9.10, 9.20],
            "late" => [9.70], // Already-new shop was visible on the earlier stability frame.
            "after" => [9.18, 10.10],
            "visual-only" => [],
            _ => [9.18]
        });
        if (kind == "no-stage") clip.Events.Clear();
        if (kind == "stage-cut")
            clip.Events.Add(new("late", "clip", TimelineEventType.Objective, "Stage 3-3", 10.8, DateTimeOffset.UnixEpoch));
        if (kind == "edit-cut") clip.Metadata!.Chapters = [new("one", "cut", 0, 9.35)];
        var before = kind == "time-gap" ? Before with { OffsetSeconds = 7, LastMatchingVisualOffset = 7d } : Before;
        var result = TftShopLuckAnalyzer.Analyze(clip, [before, After(CompleteSlots)], Catalog);
        Assert.Equal(0, result.ConfirmedRerolls);
        Assert.Equal(0, result.SampledSlots);
        // Even without readable shops the verified final-board target remains selectable.
        Assert.Null(Assert.Single(result.Targets).OfferedCopies);
    }

    [Theory]
    [InlineData("fuzzy")]
    [InlineData("recovered")]
    [InlineData("duplicate")]
    [InlineData("unknown-level")]
    [InlineData("special-mode")]
    [InlineData("unsupported-set")]
    public void IncompleteOrUnsupportedDrawIsNotMisreportedAsFiveMisses(string kind)
    {
        var clip = Clip([9.18], set: kind == "unsupported-set" ? 18 : 19);
        if (kind == "special-mode") clip.Metadata!.GameMode = "TFT_DOUBLE_UP";
        var cards = CompleteSlots.ToArray();
        if (kind == "fuzzy") cards[3] = cards[3] with { ExactChampionId = null };
        if (kind == "duplicate") cards[3] = cards[3] with { Slot = 3 };
        var after = kind == "recovered"
            ? After(cards[..4]) with { RecoveredDisplaySlots = [cards[4]] }
            : After(cards, level: kind == "unknown-level" ? null : 8);
        var result = TftShopLuckAnalyzer.Analyze(clip, [Before, after], Catalog);

        Assert.Equal(1, result.ConfirmedRerolls);
        Assert.Equal(0, result.SampledRerolls);
        Assert.Equal(0, result.SampledSlots);
        Assert.All(result.Targets, target => Assert.Null(target.OfferedCopies));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactSameShopOcrCompletesOneDrawWithoutInventingABuy(bool fuzzyDisplay)
    {
        var clip = Clip([9.18]);
        var cards = fuzzyDisplay
            ? CompleteSlots[..4].Append(CompleteSlots[4] with { Name = "B", ExactChampionId = null }).ToArray()
            : CompleteSlots[..4];
        var anchor = After(cards);
        var before = TftShopLuckAnalyzer.Analyze(clip, [Before, anchor], Catalog);
        var after = TftShopLuckAnalyzer.Analyze(clip, [Before, anchor with
        {
            RecoveredDisplaySlots = [
                CompleteSlots[4] with { SameShopOcrConfirmed = true },
                Read(2, "DA_Leona19") with { SameShopOcrConfirmed = true }
            ]
        }], Catalog);
        Assert.Equal(1, before.ConfirmedRerolls);
        Assert.Equal(before.ConfirmedRerolls, after.ConfirmedRerolls);
        Assert.Equal(0, before.SampledSlots);
        Assert.Equal(1, after.SampledRerolls);
        Assert.Equal(5, after.SampledSlots);
        Assert.Equal(1, Assert.Single(after.Targets, t => t.ChampionId == "DA_Bard19").OfferedCopies);
        Assert.Equal(1, Assert.Single(after.Targets, t => t.ChampionId == "DA_Mel19").OfferedCopies);
        Assert.Equal(0, Assert.Single(after.Targets, t => t.ChampionId == "DA_Leona19").OfferedCopies);
        Assert.All(after.Targets, t => Assert.Null(t.AcquiredCopies));
    }

    [Theory]
    [InlineData("no-exact-id")]
    [InlineData("conflict")]
    [InlineData("purchase")]
    [InlineData("wrong-cost")]
    public void RecoveredCardCannotFillTheSampleWithoutUnambiguousOfferProof(string kind)
    {
        var card = CompleteSlots[4] with { SameShopOcrConfirmed = true };
        IReadOnlyList<TftShopReviewer.ObservedSlot> recovered = kind switch
        {
            "no-exact-id" => [card with { ExactChampionId = null }],
            "conflict" => [card, Read(5, "DA_Ziggs19") with { SameShopOcrConfirmed = true }],
            "purchase" => [card with { Purchased = true, VerifiedBuyClick = DateTimeOffset.UnixEpoch }],
            _ => [card with { Cost = 2 }]
        };
        var result = TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, After(CompleteSlots[..4]) with
        {
            RecoveredDisplaySlots = recovered
        }], Catalog);
        Assert.Equal(1, result.ConfirmedRerolls);
        Assert.Equal(0, result.SampledSlots);
        Assert.All(result.Targets, target => Assert.Null(target.OfferedCopies));
    }

    [Fact]
    public async Task ActualPluginEntryExposesUnknownEvidenceWithoutOcrOrAFile()
    {
        var plugin = new TftAugmentPluginEntry();
        var review = await plugin.AnalyzeAsync(Clip([9.18]), "", [], Catalog, [], null,
            new TftReviewScope(IncludeAugments: false, IncludeShop: true, IncludeTraits: false), null, CancellationToken.None);
        var luck = Assert.IsType<TftShopLuckReview>(review.ShopLuck);
        Assert.Equal(0, luck.ConfirmedRerolls);
        Assert.Equal(0, luck.SampledSlots);
        Assert.Equal("noCompleteSamples", luck.BaselineStatus);
        Assert.Null(Assert.Single(luck.Targets).TwoStarReroll);
        Assert.Equal(new[] { "DA_19_Ahri" }, luck.PlayedChampionIds);
        // The existing rolling accounting still records hints. It is intentionally separate.
        Assert.Equal(1, Assert.Single(review.ShopRounds!).RollCount);
    }

    [Fact]
    public void ReflectedEvidenceIsSerializableAndSurvivesUnrelatedRescan()
    {
        var evidence = TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, After(CompleteSlots)], Catalog);
        var review = TftAugmentPluginEntry.WithShopLuck(new TftAugmentReview("Ready", []), evidence);
        var merged = OwlRecOrchestrator.MergeTftReviewWithScope(review, new TftAugmentReview("Ready", []),
            new TftReviewScope(IncludeShop: false));
        var serialized = JsonSerializer.Serialize(merged, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var parsed = JsonSerializer.Deserialize<TftAugmentReview>(serialized, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var target = Assert.Single(parsed!.ShopLuck!.Targets, item => item.ChampionId == "DA_19_Ahri");
        Assert.Equal(2, target.OfferedCopies);
        Assert.Null(target.ExpectedCopies);
        Assert.NotNull(target.EqualTierReference);
    }

    [Fact]
    public void EarlierOfferExcludesHitLaterShopsAndUnreadAttempts()
    {
        var clip = Clip([5.0, 9.18, 11.2, 13.2, 15.2]);
        var noAhri = new[] { Read(1, "DA_Mel19"), Read(2, "DA_Leona19"), Read(3, "DA_Ziggs19"),
            Read(4, "DA_Kayle19"), Read(5, "DA_Bard19") };
        var result = TftShopLuckAnalyzer.Analyze(clip, [
            Before, After(noAhri), At(12, [Read(1, "DA_Ziggs19")]), At(14, [Read(5, "DA_19_Ahri")]),
            At(16, CompleteSlots) with { Level = 9 }
        ], Catalog);
        var ahri = Assert.Single(result.Targets, t => t.ChampionId == "DA_19_Ahri");
        var earlier = Assert.IsType<TftShopLuckAnalyzer.EarlierOffer>(ahri.EarlierOffer);
        Assert.Equal("analyzed", result.EarlierOfferStatus);
        Assert.Equal("continuous", earlier.Scope);
        Assert.Equal(14, earlier.FirstObservedAtSeconds);
        Assert.Equal(2, earlier.EarlierConfirmedRerolls);
        Assert.Equal(1, earlier.EarlierCompleteRerolls);
        Assert.Equal(1, earlier.EarlierUnmatchedInputs);
        Assert.Equal(2, earlier.EqualTierReference!.SameTierSlots); // Not Kayle, the hit, or later Ahri/Mel.
        Assert.Equal(13, earlier.EqualTierReference.OrdinaryChampionCount);
        Assert.Equal(2, ahri.OfferedCopies); // Aggregate is from complete shops only, unlike known hit time.
        Assert.Null(Assert.Single(result.Targets, t => t.ChampionId == "DA_Mel19").EarlierOffer!.EqualTierReference);

        var review = TftAugmentPluginEntry.WithShopLuck(new TftAugmentReview("Ready", []), result);
        var merged = OwlRecOrchestrator.MergeTftReviewWithScope(review, new TftAugmentReview("Ready", []),
            new TftReviewScope(IncludeShop: false));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var cached = JsonSerializer.Deserialize<TftAugmentReview>(JsonSerializer.Serialize(merged, json), json)!;
        var persisted = Assert.Single(cached.ShopLuck!.Targets, t => t.ChampionId == "DA_19_Ahri").EarlierOffer;
        Assert.NotNull(persisted);
        Assert.Equal(14, persisted.FirstObservedAtSeconds);
        Assert.Equal(2, persisted.EqualTierReference!.SameTierSlots);
        Assert.Equal(new[] { 0,0,0,0,0,0,0,1,1,0,0 }, cached.ShopLuck.CompleteShopLevels);
        Assert.Equal(new[] { 0,0,0,0,0,0,0,1,0,0,0 }, persisted.CompleteShopLevels);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ConfirmedChapterClocksDeduplicateRepeatedRerollsAndRejectConflictingEvidence(bool clockConflict, bool readConflict, bool levelConflict)
    {
        var clip = Clip([]);
        var epoch = DateTimeOffset.UnixEpoch.AddDays(1);
        clip.Metadata!.Chapters = [
            new("a", "", 0, 13, 100, 113, epoch),
            new("b", "", 13.05, 24, 107.05, 118, epoch.AddSeconds(clockConflict ? 8.05 : 7.05))
        ];
        clip.Metadata.TftShopActionHints = [
            Input(5, 5), Input(7.2, 7.2), Input(9.2, 9.2), Input(15.2, 9.2), Input(17.2, 11.2)
        ];
        TftShopActionHint Input(double file, double recorded) =>
            new(file, epoch.AddSeconds(recorded), "reroll", "key", 100 + recorded);
        var noAhri = new[] { Read(1, "DA_Mel19"), Read(2, "DA_Leona19"), Read(3, "DA_Ziggs19"),
            Read(4, "DA_Kayle19"), Read(5, "DA_Bard19") };
        var duplicate = noAhri.ToArray();
        if (readConflict) duplicate[2] = Read(3, "DA_Bard19");
        var result = TftShopLuckAnalyzer.Analyze(clip, [
            At(6, []), At(8, noAhri), At(10, noAhri), At(14, []), At(16, duplicate) with { Level = levelConflict ? 9 : 8 }, At(18, CompleteSlots)
        ], Catalog);
        var ahri = Assert.Single(result.Targets, t => t.ChampionId == "DA_19_Ahri");
        var earlier = Assert.IsType<TftShopLuckAnalyzer.EarlierOffer>(ahri.EarlierOffer);
        Assert.Equal(18, earlier.FirstObservedAtSeconds);
        Assert.Equal(clockConflict ? "segment" : "stitched", earlier.Scope);
        Assert.Equal(clockConflict ? 1 : 2, earlier.EarlierConfirmedRerolls);
        Assert.Equal(clockConflict || readConflict ? 1 : 2, earlier.EarlierCompleteRerolls);
        Assert.Equal(clockConflict ? 0 : 1, earlier.EarlierUnmatchedInputs);
        Assert.Equal(clockConflict || readConflict ? 2 : 4, earlier.EqualTierReference?.SameTierSlots);
        if (levelConflict)
        {
            Assert.Equal(3, result.SampledRerolls); // Offers agree; both OCR level readings for one physical shop cannot be true.
            Assert.Equal(2, result.CompleteShopLevels!.Sum());
            Assert.Equal(2, earlier.EarlierCompleteRerolls);
            Assert.Equal(1, earlier.CompleteShopLevels!.Sum());
        }
    }

    [Fact]
    public void EditedRecordingOrUnseenTargetDoesNotInventAFirstOffer()
    {
        var clip = Clip([9.18]);
        clip.Metadata!.HasRebasedChapters = true;
        var edited = TftShopLuckAnalyzer.Analyze(clip, [Before, After(CompleteSlots)], Catalog);
        Assert.Equal("editedClip", edited.EarlierOfferStatus);
        Assert.All(edited.Targets, target => Assert.Null(target.EarlierOffer));
        var unseen = TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, After(CompleteSlots)], Catalog);
        Assert.Null(Assert.Single(unseen.Targets, t => t.ChampionId == "DA_Leona19").EarlierOffer);
        Assert.Null(Assert.Single(unseen.Targets, t => t.ChampionId == "DA_19_Ahri").EarlierOffer!.EqualTierReference);
    }

    private static TftShopReviewer.ObservedShopFrame At(double seconds, TftShopReviewer.ObservedSlot[] slots) =>
        After(slots) with { OffsetSeconds = seconds, LastMatchingVisualOffset = seconds + 1,
            FirstMatchingVisualOffset = seconds - .5 };

    [Fact]
    public void PinnedOfficialRosterCountsOnlyInitiallyAvailableChampionsByTier()
    {
        Assert.Equal(new[] { 14, 13, 14, 13, 8 }, Enumerable.Range(1, 5).Select(TftShopSet19Reference.OrdinaryChampionCount));
        Assert.Equal(0, TftShopSet19Reference.OrdinaryTier("DA_Kayle19"));
        Assert.Equal(0, TftShopSet19Reference.OrdinaryTier("DA_Rakan19"));
        Assert.Equal(4, TftShopSet19Reference.OrdinaryTier("DA_19_Ahri"));
    }
}
