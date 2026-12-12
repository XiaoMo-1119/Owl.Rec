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
    public async Task WaveEntryReportsUnavailableVideoWithoutOverwritingStoredEvidence()
    {
        var clip = Clip([9.18, 10.9, 12.9]);
        var next = After([Read(1, "DA_Bard19"), Read(2, "DA_Ziggs19"), Read(3, "DA_Leona19")]) with
        {
            OffsetSeconds = 11.2, FirstMatchingVisualOffset = 11.1, LastMatchingVisualOffset = 13,
            HasFocusedRerollFrames = true
        };
        var last = After(CompleteSlots) with
        {
            OffsetSeconds = 13.2, FirstMatchingVisualOffset = 13.1, LastMatchingVisualOffset = 14,
            HasFocusedRerollFrames = true
        };
        var luck = TftShopLuckAnalyzer.Analyze(clip, [Before, After(CompleteSlots), next, last], Catalog);
        var saved = TftAugmentPluginEntry.WithShopLuck(new("Ready", []), luck);
        Assert.Equal(3, saved.ShopLuck!.Draws!.Count);
        var entry = new TftAugmentPluginEntry();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            entry.RefineShopWaveAsync(clip, "", Catalog, saved, 9.18, 12.9, default, _ => { }));
        Assert.Contains("recording", error.Message);
        var protectedResult = OwlRecOrchestrator.ProtectTftRescan(saved, new("Failed", []),
            new TftReviewScope(false, true, false) { WaveStart = 9.18, WaveEnd = 12.9 });
        Assert.True(protectedResult.RescanFailed);
        Assert.Same(saved.ShopLuck, protectedResult.ShopLuck);
    }

    [Fact]
    public void RefinedDrawMustPreserveEarlierIdentitiesAndCannotReplaceUnrelatedShops()
    {
        var clip = Clip([9.18]);
        var prior = TftShopLuckAnalyzer.Analyze(clip, [Before, After(CompleteSlots[..3])], Catalog);
        var original = Assert.Single(prior.Draws!);
        Assert.Equal(9.18, original.Input);
        Assert.Null(original.Slots[4]);
        var updated = TftShopLuckAnalyzer.Analyze(clip, [Before, After(CompleteSlots)], Catalog,
            prior: prior, start: 9.18, end: 10);
        Assert.Equal(1, updated.SampledRerolls);
        var better = Assert.Single(updated.Draws!);
        Assert.Equal("refined", better.Source);
        Assert.Same(better, TftShopLuckAnalyzer.ImproveDraw(better, original));
        Assert.Same(original, TftShopLuckAnalyzer.ImproveDraw(original, better with { Level = 9 }));
        Assert.Same(original, TftShopLuckAnalyzer.ImproveDraw(original, better with { Input = 9.19 }));
        Assert.Same(original, TftShopLuckAnalyzer.ImproveDraw(original,
            better with { Slots = ["DA_Mel19", .. better.Slots.Skip(1)] }));
        var outside = TftShopLuckAnalyzer.Analyze(clip, [Before, After(CompleteSlots)], Catalog,
            prior: prior, start: 10, end: 12);
        Assert.Same(original, Assert.Single(outside.Draws!));
        Assert.Equal(0, outside.SampledRerolls);
    }

    [Fact]
    public void InitialLabelEvidenceCompletesOnlyTheOfferAndSurvivesSerialization()
    {
        var first = After(CompleteSlots[..4]) with
        {
            OriginalOffers = [Read(5, "DA_Bard19") with { PortraitConfirmed = true }]
        };
        var result = TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, first], Catalog);
        var saved = TftAugmentPluginEntry.WithShopLuck(new("Ready", []), result).ShopLuck!;
        Assert.Equal(1, saved.SampledRerolls);
        Assert.Equal(new[] { 5 }, saved.Draws![0].RecoveredSlots);
        Assert.Null(saved.Draws[0].PassedSlots);
        Assert.Null(saved.Targets.Single(t => t.ChampionId == "DA_Bard19").AcquiredCopies);
        var conflicting = first with { RecoveredDisplaySlots = [Read(5, "DA_Mel19") with { SameShopOcrConfirmed = true }] };
        Assert.Equal(0, TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, conflicting], Catalog).SampledRerolls);
    }

    [Fact]
    public void LabelComparisonExcludesPricesAndRejectsBlankOrDifferentText()
    {
        var frame = new byte[1260*208];
        var blank = TftShopReviewer.ReadLabelMask(frame, 0);
        Assert.False(TftShopReviewer.SameLabel(blank, blank));
        for (var row = 170; row < 182; row++)
        {
            Array.Fill(frame, (byte)210, row*1260+235, 24);
            Array.Fill(frame, (byte)220, row*1260+235+202, 24);
            Array.Fill(frame, (byte)240, row*1260+235+202+150, 14);
            Array.Fill(frame, (byte)230, row*1260+235+404+20, 24);
        }
        var first = TftShopReviewer.ReadLabelMask(frame, 0);
        Assert.True(TftShopReviewer.SameLabel(first, TftShopReviewer.ReadLabelMask(frame, 1)));
        Assert.False(TftShopReviewer.SameLabel(first, TftShopReviewer.ReadLabelMask(frame, 2)));
    }

    [Fact]
    public void ShortNamesNeedACompleteRepeatedLineAndOneExactIdentity()
    {
        TftChampionInfo[] names =
        [
            new("Jhin", "燼", 4, "zh_TW"),
            new("Swain", "斯溫", 3, "zh_TW"),
            new("Jax", "賈克斯", 2, "zh_TW"),
            new("Renekton", "雷尼克頓", 2, "zh_TW")
        ];
        var matcher = new TftShopChampionMatcher(names);
        Assert.Equal("Jhin", TftShopReviewer.MatchShortLabel("燼 燼 燼 燼", 52, matcher)?.Id);
        Assert.Equal("Swain", TftShopReviewer.MatchShortLabel("斯 溫 斯 溫 斯 溫 斯 溫", 52, matcher)?.Id);
        Assert.Equal("Jax", TftShopReviewer.MatchShortLabel("賈克斯賈克斯賈克斯賈克斯", 72, matcher)?.Id);
        const string four = "雷尼克頓雷尼克頓雷尼克頓雷尼克頓";
        Assert.Equal("Renekton", TftShopReviewer.MatchShortLabel(four, 92, matcher)?.Id);
        Assert.Null(TftShopReviewer.MatchShortLabel(four, 72, matcher));
        Assert.Null(TftShopReviewer.MatchShortLabel("賈克斯賈克斯賈克斯賈克斯", 92, matcher));
        Assert.Equal("Jhin", TftShopReviewer.MatchShortLabel("燼 燼 燼 燼", 28, matcher)?.Id);
        Assert.Null(TftShopReviewer.MatchShortLabel("斯溫斯溫斯溫斯溫", 28, matcher));
        Assert.Null(TftShopReviewer.MatchShortLabel("燼 燼 燼", 52, matcher));
        Assert.Null(TftShopReviewer.MatchShortLabel("燼 燼 燼 汎", 52, matcher));
        Assert.Null(TftShopReviewer.MatchShortLabel("燼燼燼燼", 72, matcher));
        Assert.Null(TftShopReviewer.MatchShortLabel("燼燼燼燼", 52,
            new TftShopChampionMatcher([.. names, names[0] with { Id = "other" }])));
    }

    [Fact]
    public void FaintSingleGlyphAndFourGlyphCropsStillNeedSufficientInk()
    {
        var pixels = new byte[128 * 36];
        for (var y = 8; y < 12; y++) Array.Fill(pixels, (byte)210, y * 128 + 5, 13);
        Assert.Equal(52, TftShopReviewer.ShortLabelWidth(pixels));
        for (var y = 8; y < 12; y++) Array.Fill(pixels, (byte)210, y * 128 + 68, 10);
        Assert.Equal(92, TftShopReviewer.ShortLabelWidth(pixels));
        pixels[8 * 128 + 89] = pixels[9 * 128 + 89] = 210;
        Assert.Equal(0, TftShopReviewer.ShortLabelWidth(pixels));
    }

    [Fact]
    public void ShortNameCropDoesNotTruncateLongLabels()
    {
        var pixels = new byte[128 * 36];
        Assert.Equal(0, TftShopReviewer.ShortLabelWidth(pixels));
        for (var y = 8; y < 22; y++) Array.Fill(pixels, (byte)210, y * 128 + 5, 16);
        Assert.Equal(28, TftShopReviewer.ShortLabelWidth(pixels, compact: true));
        for (var y = 8; y < 22; y++) Array.Fill(pixels, (byte)210, y * 128 + 5, 34);
        Assert.Equal(52, TftShopReviewer.ShortLabelWidth(pixels, compact: true));
        Assert.Equal(52, TftShopReviewer.ShortLabelWidth(pixels));
        for (var y = 8; y < 22; y++) Array.Fill(pixels, (byte)210, y * 128 + 49, 12);
        Assert.Equal(72, TftShopReviewer.ShortLabelWidth(pixels));
        pixels[8 * 128 + 80] = pixels[9 * 128 + 80] = 210;
        Assert.Equal(0, TftShopReviewer.ShortLabelWidth(pixels));
    }

    [Fact]
    public void LevelMasksRejectBlankAndDifferentDigits()
    {
        var glyph = new byte[256];
        Array.Fill(glyph, (byte)1, 10, 100);
        var shifted = (byte[])glyph.Clone();
        shifted[12] = 0;
        Assert.True(TftShopReviewer.SameLevelGlyph(glyph, shifted));
        Array.Fill(shifted, (byte)1, 160, 40);
        Assert.False(TftShopReviewer.SameLevelGlyph(glyph, shifted));
        Assert.False(TftShopReviewer.SameLevelGlyph(new byte[256], new byte[256]));
    }

    [Fact]
    public void MissingShopLevelRequiresTwoMatchingFreshXpReadings()
    {
        var before = Before with { OffsetSeconds = 8.9, XpCur = 4, XpMax = 80 };
        var after = After(CompleteSlots, null);
        var next = before with { OffsetSeconds = 10.8, IsXpOnlyUpdate = true };
        var clip = Clip([9.18]);
        var recovered = TftShopLuckAnalyzer.Analyze(clip, [before, after, next], Catalog);
        Assert.Equal(1, recovered.SampledRerolls);
        Assert.Equal(1, recovered.CompleteShopLevels![7]);
        foreach (var ambiguous in new[] { next with { Level = 9 }, next with { XpCur = 8 },
                     next with { StartsNewShopObservation = true }, next with { XpIsFresh = false } })
            Assert.Equal(0, TftShopLuckAnalyzer.Analyze(clip, [before, after, ambiguous], Catalog).SampledRerolls);
    }

    [Fact]
    public void IncompleteShopReportsOnlyVisibleCopiesAndNeverInflatesTheBaseline()
    {
        var result = TftShopLuckAnalyzer.Analyze(Clip([9.18]), [Before, After(CompleteSlots[..3])], Catalog);
        Assert.Equal(0, result.SampledSlots);
        var saved = TftAugmentPluginEntry.WithShopLuck(new("Ready", []), result);
        var ahri = Assert.Single(saved.ShopLuck!.Targets, target => target.ChampionId == "DA_19_Ahri");
        Assert.Equal(2, ahri.AdditionalVisibleCopies);
        Assert.Null(ahri.OfferedCopies);
        Assert.Null(ahri.EqualTierReference);
    }

    [Fact]
    public void PassedSlotsRequireContinuedVisibilityAndExcludePurchasesAndClicks()
    {
        var clip = Clip([9.18, 10.9]);
        clip.Metadata!.TftShopActionHints!.Add(new(10.4, DateTimeOffset.UnixEpoch, "shop_slot_2", "click"));
        var shop = After(CompleteSlots);
        var next = After([Read(1,"DA_Bard19"),Read(2,"DA_Ziggs19"),Read(3,"DA_Leona19")]) with
        {
            OffsetSeconds = 11.2, FirstMatchingVisualOffset = 11.1, LastMatchingVisualOffset = 11.3,
            HasFocusedRerollFrames = true
        };
        var result = TftShopLuckAnalyzer.Analyze(clip, [Before, shop, next], Catalog);
        var draw = TftAugmentPluginEntry.WithShopLuck(new("Ready", []), result).ShopLuck!.Draws![0];
        Assert.Equal(20, draw.Gold);
        Assert.Equal(10.9, draw.NextInput);
        Assert.Equal(new[] { 3, 4, 5 }, draw.PassedSlots);
        var uncertain = shop with { LastMatchingVisualOffset = 10.85, GoldIsFresh = false };
        var unconfirmed = TftShopLuckAnalyzer.Analyze(clip, [Before, uncertain, next], Catalog).Draws![0];
        Assert.Null(unconfirmed.Gold);
        Assert.Null(unconfirmed.PassedSlots);
    }

    [Fact]
    public void HoverDoesNotMarkMissingOrPurchasedCardsAsPassed()
    {
        var clip = Clip([9.18, 10.9]);
        var shop = After(CompleteSlots) with { LastMatchingVisualOffset = 10.6 };
        var hover = shop with
        {
            OffsetSeconds = 10.8, FirstMatchingVisualOffset = 10.7, LastMatchingVisualOffset = 11,
            HasFocusedRerollFrames = true,
            Slots = [CompleteSlots[1], CompleteSlots[2], CompleteSlots[3] with { Purchased = true }]
        };
        var next = shop with
        {
            OffsetSeconds = 11.2, FirstMatchingVisualOffset = 11.1, LastMatchingVisualOffset = 11.3,
            HasFocusedRerollFrames = true, Slots = [Read(2,"DA_Ziggs19"),Read(3,"DA_Leona19")]
        };
        var result = TftShopLuckAnalyzer.Analyze(clip, [Before, shop, hover, next], Catalog);
        Assert.Equal(new[] { 2, 3 }, result.Draws![0].PassedSlots);
        var saved = result.Draws[0];
        var refined = TftShopLuckAnalyzer.ImproveDraw(saved, saved with
            { Gold = null, PassedSlots = null, NextInput = null, Price = 2 });
        Assert.Equal(20, refined.Gold);
        Assert.Equal(new[] { 2, 3 }, refined.PassedSlots);
        Assert.Equal(10.9, refined.NextInput);
        Assert.Equal(2, refined.Price);
    }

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

    [Theory]
    [InlineData("delayed", 1, 1)]
    [InlineData("no-level", 1, 0)]
    [InlineData("fuzzy", 0, 0)]
    [InlineData("same", 0, 0)]
    [InlineData("sparse", 0, 0)]
    [InlineData("two-inputs", 0, 0)]
    [InlineData("after-change", 0, 0)]
    [InlineData("too-early", 0, 0)]
    [InlineData("round-opening", 0, 0)]
    [InlineData("round-tail", 0, 0)]
    [InlineData("cut", 0, 0)]
    public void ExtendDenseShopResponseOnlyWithOneInputAndVerifiedChangedCards(string kind, int confirmed, int complete)
    {
        var clip = Clip(kind switch
        {
            "two-inputs" => [10.51, 10.6], "after-change" => [10.92], "too-early" => [10.45], _ => [10.52]
        });
        if (kind == "round-opening")
            clip.Events.Add(new("stage", "clip", TimelineEventType.Objective, "Stage 3-3", 10.48, DateTimeOffset.UnixEpoch));
        if (kind == "round-tail")
            clip.Events.Add(new("stage", "clip", TimelineEventType.Objective, "Stage 3-3", 11.2, DateTimeOffset.UnixEpoch));
        if (kind == "cut") clip.Metadata!.Chapters = [new("cut", "", 10.58, 16)];
        var oldCards = CompleteSlots.ToArray();
        oldCards[0] = Read(1, "DA_Leona19");
        oldCards[1] = Read(2, "DA_Bard19");
        var newCards = CompleteSlots.ToArray();
        if (kind == "fuzzy") newCards[0] = newCards[0] with { ExactChampionId = null };
        if (kind == "same") newCards = oldCards.ToArray();
        var before = Before with { Slots = oldCards, OffsetSeconds = 10.2, LastMatchingVisualOffset = 10.8 };
        var after = After(newCards, kind == "no-level" ? null : 8) with
        {
            OffsetSeconds = 10.95, FirstMatchingVisualOffset = 10.9, LastMatchingVisualOffset = 11.05,
            HasFocusedRerollFrames = kind != "sparse"
        };
        var result = TftShopLuckAnalyzer.Analyze(clip, [before, after], Catalog);
        Assert.Equal(confirmed, result.ConfirmedRerolls);
        Assert.Equal(complete, result.SampledRerolls);
        Assert.Equal(complete * 5, result.SampledSlots);
        Assert.Null(result.ConfirmedFreeRerolls);
    }

    [Theory]
    [InlineData(10.44, 10.99, true, true, 1)]
    [InlineData(10.44, 10.98, true, true, 0)]
    [InlineData(10.44, 10.99, false, true, 0)]
    [InlineData(10.44, 10.99, true, false, 0)]
    [InlineData(10.39, 10.99, true, true, 0)]
    public void FineClockRequiresDistinctPicturesAndThreeDirectReplacements(
        double input, double next, bool distinct, bool third, int expected)
    {
        var old = CompleteSlots.ToArray();
        old[0] = Read(1, "DA_Leona19");
        old[1] = Read(2, "DA_Bard19");
        if (third) old[2] = Read(3, "DA_Ziggs19");
        var before = Before with { Slots = old, OffsetSeconds = 10.2, LastMatchingVisualOffset = 10.86 };
        var after = After(CompleteSlots) with
        {
            OffsetSeconds = 10.93, FirstMatchingVisualOffset = 10.9, LastMatchingVisualOffset = 10.95,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = distinct
        };
        Assert.Equal(expected, TftShopLuckAnalyzer.Analyze(Clip([input, next]), [before, after], Catalog).ConfirmedRerolls);
    }

    [Theory]
    [InlineData(10.0, 10.2, 11.1, 1)]
    [InlineData(10.0, 9.9, 11.1, 0)] // only a pre-round anchor
    [InlineData(10.3, 10.4, 11.1, 0)] // input too close to automatic shop
    [InlineData(10.0, 10.2, 10.96, 0)] // cut inside timestamp margin
    [InlineData(10.0, 10.2, 10.89, 0)] // cut within response
    [InlineData(10.0, 10.2, 10.45, 0)] // input and shop straddle a cut
    public void DenseOpeningNeedsAPostStageAnchorAndCannotBridgeEdits(
        double stage, double anchor, double cut, int expected)
    {
        var clip = Clip([10.60]);
        clip.Events.Add(new("stage", "clip", TimelineEventType.Objective, "Stage 3-3", stage, DateTimeOffset.UnixEpoch));
        clip.Metadata!.Chapters = [new("first", "", 0, cut)];
        var before = Before with
        {
            Slots = [Read(1, "DA_Leona19"), Read(2, "DA_Bard19"), Read(3, "DA_Ziggs19")],
            OffsetSeconds = anchor, FirstMatchingVisualOffset = anchor - .03, LastMatchingVisualOffset = 10.86
        };
        var after = After(CompleteSlots) with
        {
            OffsetSeconds = 10.93, FirstMatchingVisualOffset = 10.9, LastMatchingVisualOffset = 10.95,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = true
        };
        Assert.Equal(expected, TftShopLuckAnalyzer.Analyze(clip, [before, after], Catalog).ConfirmedRerolls);
    }

    [Theory]
    [InlineData(11.03, true, 1)]  // 80 ms after two different frames, too late to cause either.
    [InlineData(11.03, false, 0)] // Duplicate/unproven second frame keeps old guard.
    [InlineData(11.005, true, 0)] // Still inside the input/frame clock margin.
    public void ConfirmRapidInputsOnlyWithDistinctNativePicturesBeforeTheNextInput(
        double nextInput, bool distinct, int confirmed)
    {
        var prevCards = CompleteSlots.ToArray();
        prevCards[0] = Read(1, "DA_Leona19");
        prevCards[1] = Read(2, "DA_Bard19");
        var before = Before with { Slots = prevCards, OffsetSeconds = 10.2, LastMatchingVisualOffset = 10.8 };
        var after = After(CompleteSlots) with
        {
            OffsetSeconds = 10.95, FirstMatchingVisualOffset = 10.9, LastMatchingVisualOffset = 10.95,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = distinct
        };
        var result = TftShopLuckAnalyzer.Analyze(Clip([10.52,nextInput]), [before,after], Catalog);
        Assert.Equal(confirmed,result.ConfirmedRerolls);
        Assert.Equal(confirmed * 5,result.SampledSlots);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealingASlotOnTheSameShopCannotConsumeTheNextD(bool realNewShop)
    {
        var before = Before with { OffsetSeconds = 10, LastMatchingVisualOffset = 10.15,
            Slots = [Read(3, "DA_Ziggs19"), Read(4, "DA_Leona19")] };
        var same = After([Read(3, "DA_Ziggs19"), Read(4, "DA_Leona19"), Read(5, "DA_Kayle19")]) with
        {
            OffsetSeconds = 10.3, FirstMatchingVisualOffset = 10.25, LastMatchingVisualOffset = 10.45,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = true
        };
        var next = After(CompleteSlots) with
        {
            OffsetSeconds = 10.55, FirstMatchingVisualOffset = 10.5, LastMatchingVisualOffset = 10.95,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = true
        };
        var result = TftShopLuckAnalyzer.Analyze(Clip([10.24]), realNewShop ? [before, same, next] : [before, same], Catalog);
        Assert.Equal(realNewShop ? 1 : 0, result.ConfirmedRerolls);
        Assert.Equal(realNewShop ? 1 : 0, result.SampledRerolls);
        if (realNewShop)
            Assert.Equal(10.55, result.Targets.Single(t => t.ChampionId == "DA_19_Ahri").EarlierOffer!.FirstObservedAtSeconds);
    }

    [Fact]
    public void FullShopReappearingImmediatelyAfterInputDoesNotHideTheDelayedResponse()
    {
        var before = Before with { OffsetSeconds = 10, LastMatchingVisualOffset = 10.15,
            Slots = CompleteSlots[..4] };
        var same = After(CompleteSlots) with
        {
            OffsetSeconds = 10.3, FirstMatchingVisualOffset = 10.25, LastMatchingVisualOffset = 10.45,
            HasFocusedRerollFrames = true, HasDistinctBurstPair = true
        };
        var changed = same with
        {
            OffsetSeconds = 10.55, FirstMatchingVisualOffset = 10.5, LastMatchingVisualOffset = 10.95,
            Slots = [Read(1, "DA_Bard19"), Read(2, "DA_Ziggs19"), .. CompleteSlots.Skip(2)]
        };
        var result = TftShopLuckAnalyzer.Analyze(Clip([10.24]), [before, same, changed], Catalog);
        var draw = Assert.Single(result.Draws!);
        Assert.Equal(10.55, draw.Seen);
        Assert.Equal("DA_Bard19", draw.Slots[0]);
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
