using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftTwoStarRerollTests
{
    private static readonly TftChampionInfo[] Catalog =
    [
        new("DA_19_Ahri", "Ahri", 4, "en_US"),
        new("DA_19_Ahri", "阿璃", 4, "zh_TW"),
        new("DA_Mel19", "Mel", 4, "en_US"),
        new("DA_Leona19", "Leona", 4, "en_US"),
        new("DA_Ekko19", "Ekko", 3, "en_US"),
        new("DA_Ziggs19", "Ziggs", 1, "en_US")
    ];

    private static TimelineEvent Event(string label, double second, string? unit = null, string source = "ownedLog",
        TimelineEventType type = TimelineEventType.Multikill) =>
        new(Guid.NewGuid().ToString(), "clip", type, label, second, DateTimeOffset.UnixEpoch.AddSeconds(second))
        {
            TftOwnedUpgrade = unit is null ? null : new(unit, 2, source)
        };

    private static ClipRecord Clip(params TimelineEvent[] milestones) => new()
    {
        Id = "clip", GameId = "tft", DurationSeconds = 28,
        Events = [Event("Stage 3-2", 4, type: TimelineEventType.Objective), .. milestones],
        Metadata = new()
        {
            TftFinalBoard = new([new("DA_19_Ahri", 2, []), new("DA_Mel19", 2, [])], 19),
            TftShopActionHints = [Hint(9.18), Hint(11.18), Hint(13.18)]
        }
    };

    private static TftShopActionHint Hint(double offset, string action = "reroll") =>
        new(offset, DateTimeOffset.UnixEpoch.AddSeconds(offset), action, "key");

    private static TftShopReviewer.ObservedSlot[] Cards(params int[] indices) => indices.Select((which, slot) =>
    {
        var entry = Catalog[which];
        return new TftShopReviewer.ObservedSlot(slot + 1, entry.Name, entry.Cost, false, ExactChampionId: entry.Id);
    }).ToArray();

    private static TftShopReviewer.ObservedShopFrame[] Replay() =>
    [
        new(8, 20, 8, Cards(3, 4, 5, 3, 2), XpCur: 4, XpMax: 40, LastMatchingVisualOffset: 9, FirstMatchingVisualOffset: 7.5),
        new(10, 18, 8, Cards(0, 4, 2, 0, 5), XpCur: 4, XpMax: 40, LastMatchingVisualOffset: 11, FirstMatchingVisualOffset: 9.5),
        new(12, 18, 8, Cards(2, 4, 5, 2, 3), XpCur: 4, XpMax: 40, LastMatchingVisualOffset: 13, FirstMatchingVisualOffset: 11.5),
        new(14, 16, 8, Cards(0, 2, 3, 4, 5), XpCur: 4, XpMax: 40, LastMatchingVisualOffset: 15, FirstMatchingVisualOffset: 13.5)
    ];

    private static Dictionary<double, TftShopLuckAnalyzer.ButtonPrice> Prices() => new()
    {
        [9.18] = new(9, 2, 20, 8, 4, 40),
        [11.18] = new(11, 0, 18, 8, 4, 40),
        [13.18] = new(13, 2, 18, 8, 4, 40)
    };

    [Fact]
    public async Task SameFrameAndEngineShareOneEconomyReadAcrossPriceAndNormalHud()
    {
        // Equal selector values still represent distinct OCR engine instances.
        var english = new string('E', 1);
        var otherEnglishEngine = new string('E', 1);
        Assert.Equal(english, otherEnglishEngine);
        Assert.NotSame(english, otherEnglishEngine);
        var goldReads = 0;
        var levelReads = 0;
        var xpReads = 0;
        Task<TftShopReviewer.FrameEconomy> Read(string engine, CancellationToken _)
        {
            goldReads++;
            levelReads++;
            xpReads++;
            return Task.FromResult(new TftShopReviewer.FrameEconomy(goldReads, null, (4, 20)));
        }

        var frame = new TftShopReviewer.PerFrameEconomyRead<string>(Read);
        var fromPrice = await frame.ReadAsync(english, CancellationToken.None);
        var fromHud = await frame.ReadAsync(english, CancellationToken.None);
        Assert.Equal(fromPrice, fromHud);
        Assert.Null(fromHud.Level);
        Assert.Equal((1, 1, 1), (goldReads, levelReads, xpReads)); // Three OCR helpers instead of six.

        var otherLocale = await frame.ReadAsync(otherEnglishEngine, CancellationToken.None);
        Assert.NotEqual(fromPrice, otherLocale);
        Assert.Equal(fromPrice, await frame.ReadAsync(english, CancellationToken.None));
        var newFrame = new TftShopReviewer.PerFrameEconomyRead<string>(Read);
        Assert.NotEqual(fromPrice, await newFrame.ReadAsync(english, CancellationToken.None));
        Assert.Equal((3, 3, 3), (goldReads, levelReads, xpReads));
    }

    [Fact]
    public async Task FailingOptionalEconomyReadDoesNotPoisonNormalHudOrIgnoreCancellation()
    {
        var engine = new object();
        var calls = 0;
        var frame = new TftShopReviewer.PerFrameEconomyRead<object>((_, _) =>
        {
            if (++calls == 1) return Task.FromException<TftShopReviewer.FrameEconomy>(new InvalidOperationException());
            return Task.FromResult(new TftShopReviewer.FrameEconomy(14, 7, null));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => frame.ReadAsync(engine, CancellationToken.None).AsTask());
        Assert.Equal(14, (await frame.ReadAsync(engine, CancellationToken.None)).Gold);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => frame.ReadAsync(engine, new CancellationToken(true)).AsTask());
        Assert.Equal(2, calls); // Failed read did not cache; canceled cached access did not run.
    }

    [Fact]
    public void WholeClipPriceProofDoesNotRequireAnyObservedStarOrCompleteShop()
    {
        var clip = Clip();
        var prices = Prices();
        prices.Remove(13.18);
        var result = TftShopLuckAnalyzer.Analyze(clip, Replay(), Catalog, prices);
        Assert.All(result.Targets, target => Assert.Null(target.TwoStarReroll));
        var confirmed = Assert.IsType<TftShopLuckAnalyzer.RerollPriceCoverage>(result.PriceCoverage);
        Assert.Equal(new(1, 1, 1, 0, 2), confirmed);
        var unstamped = TftShopLuckAnalyzer.Analyze(clip, Replay(), Catalog);
        Assert.Equal(new(0, 0, 3, 0, 0), unstamped.PriceCoverage);

        clip.Metadata!.HasRebasedChapters = true;
        Assert.Null(TftShopLuckAnalyzer.Analyze(clip, Replay(), Catalog, prices).PriceCoverage);
    }

    [Fact]
    public void OverlappingSourceCopiesDoNotDoubleCountOnePaidRollOrHideConflictingPrices()
    {
        var clip = Clip();
        var frames = Replay();
        // Stage markers surround the replay, with two reel sections covering the
        // original input's game time. Second timestamp is a copy of the first.
        clip.Metadata!.Chapters = [new("one", "one", 0, 10.5, 0, 10.5), new("two", "two", 10.5, 28, 8.5, 26)];
        clip.Metadata.TftShopActionHints![1] = Hint(11.18) with { TimestampUtc = Hint(9.18).TimestampUtc };
        var result = TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, Prices());
        var coverage = Assert.IsType<TftShopLuckAnalyzer.RerollPriceCoverage>(result.PriceCoverage);
        Assert.Equal(new(1, 0, 1, 0, 2), coverage);
        Assert.Equal(2, result.ConfirmedRerolls);
        Assert.Equal(1, result.SampledRerolls); // Conflicting duplicate draw is not usable.

        // A clean duplicate of the same draw contributes once, including all five slots.
        frames[2] = frames[2] with { Slots = frames[1].Slots };
        Assert.Equal(10, TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, Prices()).SampledSlots);

        // When a second copy cannot prove price, it cannot erase or duplicate
        // the first independent proof of the same input.
        var incomplete = Prices();
        incomplete.Remove(11.18);
        Assert.Equal(new(2, 0, 0, 0, 4), TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, incomplete).PriceCoverage);
    }

    [Fact]
    public void OwnedTwoAndThreeStarsAppearEvenWithNoStageOrShopFrames()
    {
        var two = Event("Older locale display label", 12.25, "Ahri");
        var three = Event("No parsed display text needed", 24.25, "Mel", "ownedHudFeed") with
        {
            TftOwnedUpgrade = new("Mel", 3, "ownedHudFeed")
        };
        var round = Assert.Single(TftShopReviewer.BuildShopRounds([], [two, three]));
        Assert.Equal(new[] { 2, 3 }, round.StarHits.Select(hit => hit.StarLevel));
        Assert.Equal(new[] { "ownedLog", "ownedHudFeed" }, round.StarHits.Select(hit => hit.Source));
        Assert.Equal(new[] { "Ahri", "Mel" }, round.StarHits.Select(hit => hit.UnitName));
        Assert.Empty(TftShopReviewer.BuildShopRounds([], [two, three], allowOwnedUpgrades: false));
    }

    [Fact]
    public void OwnedEvidenceWinsOverAnEarlierPlainNotificationAtARoundBoundary()
    {
        var early = Event("二星升級 · Ahri", 19.1);
        var corroborated = Event("二星升級 · Ahri", 19.2, "Ahri", "ownedHudFeed");
        var rounds = TftShopReviewer.BuildShopRounds([], [
            Event("Stage 4-1", 10, type: TimelineEventType.Objective),
            Event("Stage 4-2", 20, type: TimelineEventType.Objective), early, corroborated
        ]);
        var round = Assert.Single(rounds);
        Assert.Equal("4-2", round.Stage);
        Assert.Equal("ownedHudFeed", Assert.Single(round.StarHits).Source);
    }

    [Fact]
    public void TwoTargetsKeepIndependentWindowsAndDoNotCountTheNearUpgradeReroll()
    {
        var clip = Clip(Event("二星升級 · 阿璃", 14.25, "阿璃"), Event("二星升級 · Mel", 11.15, "Mel", "ownedHudFeed"));
        var result = TftShopLuckAnalyzer.Analyze(clip, Replay(), Catalog, Prices());
        Assert.Equal(new[] { "DA_19_Ahri", "DA_Mel19" }, result.PlayedChampionIds);
        var ahri = Assert.IsType<TftShopLuckAnalyzer.TwoStarReroll>(
            Assert.Single(result.Targets, target => target.ChampionId == "DA_19_Ahri").TwoStarReroll);
        Assert.Equal(14.25, ahri.FirstObservedAtSeconds);
        Assert.Equal(0, ahri.StartOffsetSeconds);
        Assert.Equal("3-2", ahri.Stage);
        Assert.Equal(2, ahri.ConfirmedRerolls);
        Assert.Equal(1, ahri.ConfirmedPaidRerolls);
        Assert.Equal(1, ahri.ConfirmedFreeRerolls);
        Assert.Equal(0, ahri.UnknownPriceRerolls);
        Assert.Equal(1, ahri.UnmatchedInputRerolls);
        Assert.Equal(2, ahri.ConfirmedPaidGold);
        Assert.Equal(2, ahri.OfferedCopies);
        Assert.Equal(10, ahri.SampledSlots);
        Assert.Equal(6, ahri.EqualTierReference?.SameTierSlots);
        var mel = Assert.IsType<TftShopLuckAnalyzer.TwoStarReroll>(
            Assert.Single(result.Targets, target => target.ChampionId == "DA_Mel19").TwoStarReroll);
        Assert.Equal(1, mel.ConfirmedRerolls);
        Assert.Equal(2, mel.ConfirmedPaidGold); // overlaps Ahri's window; not additive
        Assert.Equal(1, mel.OfferedCopies);
        Assert.Equal(5, mel.SampledSlots);
        Assert.Equal(3, result.ConfirmedRerolls);
    }

    [Theory]
    [InlineData("zeroWithoutButton")]
    [InlineData("exactPriceConflictedWithXp")]
    [InlineData("twoHintTypes")]
    [InlineData("purchase")]
    [InlineData("priceMismatch")]
    [InlineData("unknownPrice")]
    public void PriceEvidenceAbstainsWithoutAnExactUncontestedPriceAndCurrentHud(string scenario)
    {
        var clip = Clip(Event("owned", 14.25, "Ahri"));
        var frames = Replay();
        var evidence = Prices();
        if (scenario == "zeroWithoutButton") evidence.Remove(11.18);
        if (scenario == "exactPriceConflictedWithXp") frames[2] = frames[2] with { XpCur = 8 };
        if (scenario == "twoHintTypes") clip.Metadata!.TftShopActionHints!.Add(Hint(11.19, "buy_xp"));
        if (scenario == "purchase") frames[2] = frames[2] with
        {
            Slots = [.. frames[2].Slots.Take(4), frames[2].Slots[4] with { Purchased = true, PurchasedAt = 11.95 }]
        };
        if (scenario == "priceMismatch") evidence[11.18] = new(11, 2, 18, 8, 4, 40);
        if (scenario == "unknownPrice") evidence[11.18] = new(11, 4, 18, 8, 4, 40);
        var result = TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, evidence);
        var odds = Assert.Single(result.Targets, target => target.ChampionId == "DA_19_Ahri").TwoStarReroll!;
        Assert.Equal(2, odds.ConfirmedRerolls);
        Assert.Equal(1, odds.UnknownPriceRerolls);
        Assert.Equal(0, odds.ConfirmedFreeRerolls);
        Assert.Equal(2, odds.ConfirmedPaidGold);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("foreign")]
    [InlineData("unknownChampion")]
    [InlineData("edited")]
    [InlineData("bookmark")]
    [InlineData("ambiguousAlias")]
    public void UntrustedTimelineAndStaleExportsNeverCreateAnUpgradeWindow(string kind)
    {
        var milestone = kind switch
        {
            "legacy" => Event("二星升級 · Ahri", 14.25),
            "foreign" => Event("二星升級 · Ahri", 14.25, "Ahri", "unknownSource"),
            "unknownChampion" => Event("二星升級 · Ahr", 14.25, "Ahr"),
            "bookmark" => Event("二星升級 · Ahri", 14.25, "Ahri", type: TimelineEventType.Bookmark),
            _ => Event("二星升級 · Ahri", 14.25, "Ahri")
        };
        var clip = Clip(milestone);
        if (kind == "edited") clip.Metadata!.HasRebasedChapters = true;
        var catalog = kind == "ambiguousAlias" ? Catalog.Append(new TftChampionInfo("other-ahri", "Ahri", 4, "en_US")).ToArray() : Catalog;
        var result = TftShopLuckAnalyzer.Analyze(clip, Replay(), catalog, Prices());
        Assert.Equal(1, result.TwoStarAnalysisVersion);
        Assert.All(result.Targets, target => Assert.Null(target.TwoStarReroll));
        if (kind == "edited") Assert.Null(result.PlayedChampionIds);
    }

    [Fact]
    public void CurrentNativeChapterCannotCountRerollsFromBeforeACut()
    {
        var clip = Clip(Event("owned", 14.25, "Ahri"));
        clip.Metadata!.Chapters = [new("first", "first", 0, 10.5), new("second", "second", 10.5, 18)];
        // Need two real shop states inside the new continuous chapter.
        var frames = Replay().ToList();
        frames[1] = frames[1] with { OffsetSeconds = 10.8 };
        var odds = Assert.Single(TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, Prices()).Targets,
            target => target.ChampionId == "DA_19_Ahri").TwoStarReroll!;
        Assert.Equal(10.5, odds.StartOffsetSeconds);
        Assert.Equal(1, odds.ConfirmedRerolls);
        Assert.Equal(0, odds.ConfirmedPaidGold);
        Assert.Equal(1, odds.ConfirmedFreeRerolls);
        Assert.Null(odds.Stage); // old chapter's stage is not assumed
    }

    [Theory]
    [InlineData("Refresh (D) 2", 2)]
    [InlineData("重抽\n２", 2)]
    [InlineData("免費重抽", 0)]
    [InlineData("重 抽 , 2", 2)] // Real WinRT zh-Hant-TW shop button.
    [InlineData("重 抽 ・ 2", 2)] // Same button read with the installed alternate OCR.
    [InlineData("重 抽 · 2 0", null)]
    [InlineData("重 抽 ， ０", 0)]
    [InlineData("免 費 重 抽", 0)]
    [InlineData("刷 新 商 店 2", 2)]
    [InlineData("購 買 經 驗 值 , 2", null)]
    [InlineData("重 抽 2,0", null)]
    [InlineData("重 抽 1,2", null)]
    [InlineData("重 抽 ? 2", null)]
    [InlineData("Free Refresh", 0)]
    [InlineData("Reroll [R] 0", 0)]
    [InlineData("2", null)]
    [InlineData("Buy XP 2", null)]
    [InlineData("Refresh", null)]
    [InlineData("Refresh 1", null)]
    [InlineData("Refresh 2 0", null)]
    [InlineData("Refresh free 2", null)]
    public void RerollCostRequiresTheExplicitLabelAndUnambiguousPrice(string text, int? expected) =>
        Assert.Equal(expected, TftShopReviewer.DecodeRerollButtonPrice(text));

    [Fact]
    public void NextFreeChargeCannotHideAnEarlyDebit()
    {
        var stamps = Prices();
        stamps[11.18] = new(11, 0, 16, 8, 4, 40);
        stamps.Remove(13.18);
        var frames = Replay();
        frames[2] = frames[2] with { Gold = 16 };
        var result = TftShopLuckAnalyzer.Analyze(Clip(), frames, Catalog, stamps);
        Assert.Equal(0, result.PriceCoverage!.ConfirmedFreeRerolls);
        Assert.Equal(1, result.PriceCoverage.ConfirmedPaidRerolls);
    }

    [Fact]
    public void SpacedChinesePriceStillRequiresAConfirmedRefreshAndMatchingDebit()
    {
        var clip = Clip();
        var frames = Replay();
        var shown = TftShopReviewer.DecodeRerollButtonPrice("重 抽 , 2");
        Assert.Equal(2, shown);
        var stamps = Prices();
        // Both stamps read a paid button, but only the first loses two gold.
        stamps[9.18] = stamps[9.18] with { Gold = shown!.Value };
        stamps[11.18] = stamps[11.18] with { Gold = shown.Value };
        stamps.Remove(13.18);
        var coverage = TftShopLuckAnalyzer.Analyze(clip, frames, Catalog, stamps).PriceCoverage;
        Assert.Equal(new TftShopLuckAnalyzer.RerollPriceCoverage(1, 0, 2, 0, 2), coverage);
    }

    [Fact]
    public void TypedSidecarSurvivesCoalescingButIsNotInTheUiTimeline()
    {
        var source = new DetectedGameEvent("tft", TimelineEventType.Multikill, "二星升級 · Ahri", DateTimeOffset.UtcNow);
        TftOwnedUpgradeInterop.Write(source, "Ahri", 2, "ownedLog");
        var coalescer = new EventCoalescer();
        coalescer.PushEvent(source);
        var item = Assert.Single(coalescer.FlushNow()!.Events);
        Assert.Equal("Ahri", TftOwnedUpgradeInterop.ReadNamedTwoStar(item));
        Assert.DoesNotContain("tftOwnedUpgrade", JsonSerializer.Serialize(item, OwlJsonOptions.Default));
    }

    [Fact]
    public void OptionalPayloadRoundTripsThroughTheVerifiedHostModel()
    {
        var evidence = TftShopLuckAnalyzer.Analyze(Clip(Event("owned", 14.25, "Ahri")), Replay(), Catalog, Prices());
        var review = TftAugmentPluginEntry.WithShopLuck(new TftAugmentReview("Ready", []), evidence);
        var host = Assert.IsType<TftShopLuckReview>(review.ShopLuck);
        Assert.Equal(1, host.TwoStarAnalysisVersion);
        var target = Assert.Single(host.Targets, x => x.ChampionId == "DA_19_Ahri");
        Assert.Equal(2, target.TwoStarReroll?.ConfirmedPaidGold);
    }
}
