using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftAugmentReviewTests
{
    [Fact]
    public async Task MovesLegacyPackageToPluginsAndRemovesCatalogAndImages()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_plugin_{Guid.NewGuid():N}");
        var previousDirectory = Path.Combine(root, "AppData", "tft-augments");
        var currentDirectory = Path.Combine(root, "Install", "Plugins", "tft-augments");
        var previous = Path.Combine(previousDirectory, "catalog.json");
        var current = Path.Combine(currentDirectory, "catalog.json");
        var oldIcon = Path.Combine(previousDirectory, "icons", "example.png");
        var newIcon = Path.Combine(currentDirectory, "icons", "example.png");
        var catalog = new TftAugmentCatalog(current, previous);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(oldIcon)!);
            await File.WriteAllTextAsync(previous, "[]");
            await File.WriteAllBytesAsync(oldIcon, [1, 2, 3]);
            await catalog.MigrateAsync(default);
            Assert.True(catalog.IsInstalled);
            Assert.True(File.Exists(newIcon));
            Assert.False(Directory.Exists(previousDirectory));

            await catalog.RemoveAsync();
            Assert.False(Directory.Exists(currentDirectory));
            Assert.Null(await catalog.EnsureIconAsync("example.png"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void KeepsEachSlotAndOnlyConfirmsStableRerollsAndAnObservedSelection()
    {
        var tracker = new TftAugmentRoundTracker("2-1", 1);
        var left = new TftAugmentCatalog.Card("a", "Card A", null, "en_US");
        var center = new TftAugmentCatalog.Card("b", "Card B", null, "en_US");
        var right = new TftAugmentCatalog.Card("c", "Card C", null, "en_US");
        var refresh = new TftAugmentCatalog.Card("d", "Card D", null, "en_US");
        var noise = new TftAugmentCatalog.Card("e", "Unstable OCR", null, "en_US");
        tracker.ObserveOptions([left, center, right], 1);
        tracker.ObserveOptions([left, center, right], 1.2);
        tracker.ObserveOptions([noise, center, right], 2);
        tracker.ObserveOptions([refresh, center, right], 2.2);
        tracker.ObserveOptions([refresh, center, right], 2.4);

        Assert.False(tracker.TrySelect(left, 2.6));
        Assert.Null(tracker.GetResult().Selected);
        Assert.True(tracker.TrySelect(refresh, 2.7));

        var round = tracker.GetResult();
        Assert.Equal("Card A", round.Slots[0].Initial?.Name);
        Assert.Equal(2.2, Assert.Single(round.Slots[0].Replacements).OffsetSeconds);
        Assert.Empty(round.Slots[1].Replacements);
        Assert.Empty(round.Slots[2].Replacements);
        Assert.Equal("Card D", round.Selected?.Name);
    }

    [Fact]
    public void ToleratesBriefOcrFlickerWhileRejectingSingleFrameNoise()
    {
        var tracker = new TftAugmentRoundTracker("2-1", 1);
        var left = new TftAugmentCatalog.Card("a", "Card A", null, "en_US");
        var center = new TftAugmentCatalog.Card("b", "Card B", null, "en_US");
        var right = new TftAugmentCatalog.Card("c", "Card C", null, "en_US");
        var noise = new TftAugmentCatalog.Card("x", "Noise", null, "en_US");

        tracker.ObserveOptions([left, center, right], 1.0);
        tracker.ObserveOptions([null, center, right], 1.16);
        tracker.ObserveOptions([left, center, right], 1.33);
        tracker.ObserveOptions([noise, center, right], 1.50);
        tracker.ObserveOptions([null, center, right], 1.66);

        var round = tracker.GetResult();
        Assert.Equal("Card A", round.Slots[0].Initial?.Name);
        Assert.Equal(1.0, round.Slots[0].Initial?.OffsetSeconds);
        Assert.Empty(round.Slots[0].Replacements);
    }

    [Fact]
    public void PromotesPendingCardOnImmediatePickAfterReroll()
    {
        var tracker = new TftAugmentRoundTracker("3-2", 5);
        var left = new TftAugmentCatalog.Card("a", "Card A", null, "en_US");
        var center = new TftAugmentCatalog.Card("b", "Card B", null, "en_US");
        var right = new TftAugmentCatalog.Card("c", "Card C", null, "en_US");
        var rerolled = new TftAugmentCatalog.Card("d", "Fast Pick", null, "en_US");

        tracker.ObserveOptions([left, center, right], 5.0);
        tracker.ObserveOptions([left, center, right], 5.2);
        tracker.ObserveOptions([left, center, rerolled], 6.0);

        Assert.True(tracker.TrySelect(rerolled, 6.3));
        var round = tracker.GetResult();
        Assert.Equal("Card C", round.Slots[2].Initial?.Name);
        Assert.Equal("Fast Pick", Assert.Single(round.Slots[2].Replacements).Name);
        Assert.Equal("Fast Pick", round.Selected?.Name);
    }

    [Fact]
    public void RequiresConsistentIconVotesAndClearsTentativeSelectionWhenOfferReappears()
    {
        var tracker = new TftAugmentRoundTracker("4-2", 10);
        var left = new TftAugmentCatalog.Card("a", "Card A", null, "en_US");
        var center = new TftAugmentCatalog.Card("b", "Card B", null, "en_US");
        var right = new TftAugmentCatalog.Card("c", "Card C", null, "en_US");

        tracker.ObserveOptions([left, center, right], 10.0);
        tracker.ObserveOptions([left, center, right], 10.2);

        // Weak single-frame icon hit does not commit immediately.
        Assert.False(tracker.ObserveSelectionEvidence(left, 10.4, fromText: false, score: 0.36));
        Assert.Null(tracker.GetResult().Selected);

        // Re-opening/returning augment cards clears prior icon votes.
        tracker.ObserveOptions([left, center, right], 10.6);

        // Two consistent icon frames for right slot confirm selection.
        Assert.False(tracker.ObserveSelectionEvidence(right, 10.8, fromText: false, score: 0.37));
        Assert.True(tracker.ObserveSelectionEvidence(right, 11.0, fromText: false, score: 0.38));
        Assert.Equal("Card C", tracker.GetResult().Selected?.Name);
    }

    [Fact]
    public void MatchesChineseShortFuzzyMultiLineRomanAndCollidingCatalogCards()
    {
        var cards = new[]
        {
            new TftAugmentCatalog.Card("trade", "貿易區", "Desc", "zh_TW"),
            new TftAugmentCatalog.Card("invest0", "投資", "Desc 0", "zh_TW"),
            new TftAugmentCatalog.Card("invest1", "投資+", "Desc 1", "zh_TW"),
            new TftAugmentCatalog.Card("invest2", "投資++", "Desc 2", "zh_TW"),
            new TftAugmentCatalog.Card("uplink1", "Cybernetic Uplink I", "Desc 1", "en_US"),
            new TftAugmentCatalog.Card("uplink2", "Cybernetic Uplink II", "Desc 2", "en_US"),
            new TftAugmentCatalog.Card("uplink3", "Cybernetic Uplink III", "Desc 3", "en_US"),
            new TftAugmentCatalog.Card("dup1", "Pumping Up!", "Desc A", "en_US"),
            new TftAugmentCatalog.Card("dup2", "Pumping Up", "Desc B", "en_US"),
            new TftAugmentCatalog.Card("long", "Prismatic Ticket", "Desc", "en_US")
        };

        var twCatalog = TftAugmentReviewer.BuildCatalog(cards.Where(c => c.Locale == "zh_TW"));
        var enCatalog = TftAugmentReviewer.BuildCatalog(cards.Where(c => c.Locale == "en_US"));

        // 3-char Chinese fuzzy match (1-char OCR substitution) + multi-line title with description noise.
        Assert.Equal("trade", TftAugmentReviewer.MatchCardLines(["貿昜區", "每回合獲得免費刷新"], twCatalog)?.Id);

        // Tier ambiguity guard: exact matches work, fuzzy guess between tier variants is rejected.
        Assert.Equal("invest1", TftAugmentReviewer.MatchCardLines(["投資+"], twCatalog)?.Id);
        Assert.Null(TftAugmentReviewer.MatchCardLines(["Cybernetic Uplink"], enCatalog));

        // Roman numeral confusables ("11" / "ll" -> "II").
        Assert.Equal("uplink2", TftAugmentReviewer.MatchCardLines(["Cybernetic Uplink 11"], enCatalog)?.Id);
        Assert.Equal("uplink2", TftAugmentReviewer.MatchCardLines(["Cybernetic Uplink ll"], enCatalog)?.Id);

        // 1-char insertion/deletion and longer 2-edit OCR tolerance.
        Assert.Equal("long", TftAugmentReviewer.MatchCardLines(["Prismatic Tickt"], enCatalog)?.Id);
        Assert.Equal("long", TftAugmentReviewer.MatchCardLines(["Prsmatic Tickt"], enCatalog)?.Id);

        // Colliding normalized names ("Pumping Up!" vs "Pumping Up") are retained instead of dropped.
        var dupMatch = TftAugmentReviewer.MatchCardLines(["Pumping Up"], enCatalog);
        Assert.NotNull(dupMatch);
        Assert.Equal("name:pumpingup", dupMatch!.Id);
    }

    [Fact]
    public void RecognizesHeadingVariants()
    {
        Assert.True(TftAugmentReviewer.IsHeading("選一個"));
        Assert.True(TftAugmentReviewer.IsHeading("選 一個!"));
        Assert.True(TftAugmentReviewer.IsHeading("选一个"));
        Assert.True(TftAugmentReviewer.IsHeading("選擇增幅裝置"));
        Assert.True(TftAugmentReviewer.IsHeading("Choose One"));
        Assert.True(TftAugmentReviewer.IsHeading("Cho0se One"));
        Assert.False(TftAugmentReviewer.IsHeading("Stage 2-1"));
    }

    [Fact]
    public void DiscoversExplicitGenericAndNeighborInterpolatedAnchors()
    {
        var now = DateTimeOffset.UtcNow;
        var clip = new ClipRecord
        {
            GameId = "tft",
            DurationSeconds = 500,
            Events =
            [
                new TimelineEvent("1", "c", TimelineEventType.Objective, "增幅裝置 (Stage 2-1)", 60, now),
                new TimelineEvent("2", "c", TimelineEventType.Objective, "Stage 3-1", 180, now),
                new TimelineEvent("3", "c", TimelineEventType.Objective, "Stage 3-3", 260, now),
                new TimelineEvent("4", "c", TimelineEventType.Objective, "Stage 4-1", 320, now),
                new TimelineEvent("5", "c", TimelineEventType.Objective, "增幅裝置", 360, now),
                new TimelineEvent("6", "c", TimelineEventType.Objective, "Stage 4-3", 410, now)
            ]
        };

        var anchors = TftAugmentReviewer.BuildAnchors(clip);
        Assert.Equal(3, anchors.Count);
        Assert.Contains(anchors, a => a.Stage == "2-1" && a.IsExplicit);
        Assert.Contains(anchors, a => a.Stage == "3-2" && !a.IsExplicit && a.ScanStart == 180 && a.ScanEnd == 260);
        Assert.Contains(anchors, a => a.Stage == "4-2" && !a.IsExplicit && Math.Abs(a.EventOffsetSeconds - 360) < 0.01);
    }

    [Fact]
    public void UpgradesSameFamilyInPlaceAndNeverCreatesPhantomRerollsOrDowngrades()
    {
        var tracker = new TftAugmentRoundTracker("2-1", 10);
        var healingI = new TftAugmentCatalog.Card("DA_HealingOrbsI", "治癒靈球", "回復250生命", "zh_TW", "DA_HealingOrbsI.png");
        var healingII = new TftAugmentCatalog.Card("DA_HealingOrbsII", "治癒靈球II", "回復575生命", "zh_TW", "DA_HealingOrbsII.png");
        var center = new TftAugmentCatalog.Card("b", "Card B", "Desc B", "zh_TW", "b.png");
        var right = new TftAugmentCatalog.Card("c", "Card C", "Desc C", "zh_TW", "c.png");
        var misread = new TftAugmentCatalog.Card("x", "Unrelated Misread", "Desc X", "zh_TW", "x.png");

        tracker.ObserveOptions([healingI, center, right], 10.0, [false, false, false]);
        tracker.ObserveOptions([healingI, center, right], 10.2, [false, false, false]);
        // Same-family tier fluctuation (I <-> II) must upgrade in place and never append a reroll.
        tracker.ObserveOptions([healingII, center, right], 10.4, [true, true, true]);
        tracker.ObserveOptions([healingI, center, right], 10.6, [true, true, true]);
        // Visual stability gate blocks OCR misread of another card while icon has not changed.
        tracker.ObserveOptions([misread, center, right], 10.8, [true, true, true]);
        tracker.ObserveOptions([misread, center, right], 11.0, [true, true, true]);
        // Selecting via base tier still resolves to the higher-tier card in that slot.
        Assert.True(tracker.TrySelect(healingI, 11.3));

        var round = tracker.GetResult();
        Assert.Equal("治癒靈球II", round.Slots[0].Initial?.Name);
        Assert.Equal("DA_HealingOrbsII.png", round.Slots[0].Initial?.ImageFile);
        Assert.Empty(round.Slots[0].Replacements);
        Assert.Equal("治癒靈球II", round.Selected?.Name);
        Assert.Equal("DA_HealingOrbsII.png", round.Selected?.ImageFile);
    }

    [Fact]
    public void RejectsOscillatingRevisitRerollsAndSupportsTrySelectSlot()
    {
        var tracker = new TftAugmentRoundTracker("3-2", 20);
        var cardA = new TftAugmentCatalog.Card("a", "Card A", "Desc A", "en_US", "a.png");
        var cardB = new TftAugmentCatalog.Card("b", "Card B", "Desc B", "en_US", "b.png");
        var cardC = new TftAugmentCatalog.Card("c", "Card C", "Desc C", "en_US", "c.png");
        var rerolledD = new TftAugmentCatalog.Card("d", "Card D", "Desc D", "en_US", "d.png");

        tracker.ObserveOptions([cardA, cardB, cardC], 20.0, [false, false, false]);
        tracker.ObserveOptions([cardA, cardB, cardC], 20.2, [false, false, false]);
        tracker.ObserveOptions([rerolledD, cardB, cardC], 20.6, [false, true, true]);
        tracker.ObserveOptions([rerolledD, cardB, cardC], 20.8, [false, true, true]);
        // Revisiting Card A in slot 0 must not create a phantom reroll back to Card A.
        tracker.ObserveOptions([cardA, cardB, cardC], 21.0, [false, true, true]);
        tracker.ObserveOptions([cardA, cardB, cardC], 21.2, [false, true, true]);

        Assert.True(tracker.TrySelectSlot(2, 21.5));
        var round = tracker.GetResult();
        Assert.Equal("Card D", Assert.Single(round.Slots[0].Replacements).Name);
        Assert.Equal("Card C", round.Selected?.Name);
        Assert.Equal("c.png", round.Selected?.ImageFile);
    }

    [Fact]
    public void DetectsHigherTierSiblingInCatalog()
    {
        var cards = new[]
        {
            new TftAugmentCatalog.Card("DA_HealingOrbsI", "治癒靈球", "250", "zh_TW", "DA_HealingOrbsI.png"),
            new TftAugmentCatalog.Card("DA_HealingOrbsII", "治癒靈球II", "575", "zh_TW", "DA_HealingOrbsII.png"),
            new TftAugmentCatalog.Card("DA_Other", "貿易區", "Reroll", "zh_TW", "DA_Other.png")
        };
        var catalog = TftAugmentReviewer.BuildCatalog(cards);
        Assert.True(catalog.HasHigherTierSibling(cards[0]));
        Assert.False(catalog.HasHigherTierSibling(cards[1]));
        Assert.False(catalog.HasHigherTierSibling(cards[2]));
    }

    [Fact]
    public void EmptyAnvilFramesDoNotOverwriteLastOfferTimeAndTrySelectInWindowIgnoresJitter()
    {
        var tracker = new TftAugmentRoundTracker("4-2", 50);
        var cardA = new TftAugmentCatalog.Card("a", "治癒靈球II", "575", "zh_TW", "a.png", "combat");
        var cardB = new TftAugmentCatalog.Card("b", "貿易區", "Reroll", "zh_TW", "b.png", "economy");
        var cardC = new TftAugmentCatalog.Card("c", "奧術大師之環", "Emblem", "zh_TW", "c.png", "emblem");

        tracker.ObserveOptions([cardA, cardB, cardC], 50.0, [false, false, false]);
        tracker.ObserveOptions([cardA, cardB, cardC], 50.2, [false, false, false]);
        // Empty frames (e.g. Item Anvil sharing the "選一個" heading) must not advance LastOfferTime.
        tracker.ObserveOptions([null, null, null], 54.0, [false, false, false]);
        tracker.ObserveOptions([null, null, null], 56.0, [false, false, false]);
        Assert.Equal(50.2, tracker.LastOfferTime);

        // Window selection still commits even if timestamp is far from LastOfferTime.
        Assert.True(tracker.TrySelectInWindow(cardC, 55.5));
        Assert.Equal("emblem", tracker.GetResult().Selected?.Category);
        Assert.Equal("奧術大師之環", tracker.GetResult().Selected?.Name);
    }

    [Fact]
    public void ClassifiesAugmentsIntoEmblemEconomyItemAndCombat()
    {
        Assert.Equal("emblem", TftAugmentCatalog.ClassifyCategory(
            "DA_19_ArcanistCirclet", "奧術大師之環", "獲得1枚奧術大師徽章、1滴女神之淚及1個斯溫。"));
        Assert.Equal("economy", TftAugmentCatalog.ClassifyCategory(
            "DA_CapitalGainsII", "資本利得II", "儲存相當於你所獲利息的金錢。立即獲得3金錢。"));
        Assert.Equal("item", TftAugmentCatalog.ClassifyCategory(
            "DA_BeltSmith2", "皮帶匠II", "立即獲得1件由巨人腰帶合成的隨機完整道具，且1回合後再獲得1件。"));
        Assert.Equal("combat", TftAugmentCatalog.ClassifyCategory(
            "DA_HealingOrbsII", "治癒靈球II", "敵軍陣亡後，1名鄰近友軍回復575生命。"));
        // Exclusions mentioning emblems ("徽章除外" / "excluding Emblems") must not misclassify item augments as emblem.
        Assert.Equal("item", TftAugmentCatalog.ClassifyCategory(
            "TFT_Augment_SalvageBin", "回收再利用", "立即獲得1個隨機基礎道具。販售英雄將拆解身上任何已合成的道具（戰術家道具與徽章除外）。"));
        Assert.Equal("item", TftAugmentCatalog.ClassifyCategory(
            "TFT_Augment_SalvageBin", "Salvage Bin", "Gain 1 random component. Selling champions breaks apart full items into components (excluding Tactician's items and Emblems)."));
    }

    [Theory]
    [InlineData("DA_WandOverflow", "魔杖湧流", "zh_TW", "獲得4支巨型魔棒。")]
    [InlineData("DA_WandOverflow", "法杖溢流", "zh_CN", "获得4个【无用大棒】。")]
    [InlineData("DA_WandOverflow", "Wand Overflow", "en_US", "Gain 4 Needlessly Large Rods.")]
    [InlineData("DA_SwordOverflow", "刀劍湧流", "zh_TW", "獲得4把暴風之劍。")]
    [InlineData("DA_SwordOverflow", "大剑溢流", "zh_CN", null)]
    [InlineData("DA_SwordOverflow", "Sword Overflow", "en_US", null)]
    [InlineData("DA_BeltOverflow", "腰帶多多", "zh_TW", "獲得4個巨人腰帶。")]
    [InlineData("DA_BeltOverflow", "腰带溢流", "zh_CN", null)]
    [InlineData("DA_BeltOverflow", "Belt Overflow", "en_US", null)]
    public async Task ComponentOverflowFamilyIsItemEvenInExistingCatalogAndNameOnlyReview(
        string id, string name, string locale, string? description)
    {
        var catalogFile = Path.Combine(Path.GetTempPath(), $"owlrec_overflow_{Guid.NewGuid():N}.json");
        try
        {
            var stored = new[] { new TftAugmentCatalog.Card(id, name, description, locale, "existing.png", "combat") };
            await File.WriteAllTextAsync(catalogFile, JsonSerializer.Serialize(stored, OwlJsonOptions.Default));
            var read = Assert.Single(await new TftAugmentCatalog(catalogFile).LoadAsync(default));
            Assert.Equal("item", read.Category);
            Assert.Equal("item", TftAugmentCatalog.ClassifyCategory("", name, null));
        }
        finally { File.Delete(catalogFile); }
    }

    [Theory]
    [InlineData("DA_ActionSurge", "Action Surge", "combat")]
    [InlineData("DA_GoldOverflow", "Gold Overflow", "economy")]
    [InlineData("DA_ArcanistCirclet", "Wand Overflow", "emblem")]
    [InlineData("", "Overflowing Power", "combat")]
    public void OverflowClassificationIsLimitedToVerifiedComponentFamily(string id, string name, string expected) =>
        Assert.Equal(expected, TftAugmentCatalog.ClassifyCategory(id, name, null));

    [Fact]
    public void MapsScreenClickToAugmentSlotAcrossAspectRatiosAndIgnoresRerollOrHideButtons()
    {
        // 1920x1080 fullscreen/borderless
        Assert.Equal(0, TftAugmentClickTracker.MapScreenPointToAugmentSlot(528, 520, 0, 0, 1920, 1080));
        Assert.Equal(1, TftAugmentClickTracker.MapScreenPointToAugmentSlot(960, 420, 0, 0, 1920, 1080));
        Assert.Equal(2, TftAugmentClickTracker.MapScreenPointToAugmentSlot(1392, 680, 0, 0, 1920, 1080));

        // 2560x1440 (1.333x scale, windowed offset at +100, +50)
        Assert.Equal(0, TftAugmentClickTracker.MapScreenPointToAugmentSlot(100 + 704, 50 + 693, 100, 50, 2560, 1440));
        Assert.Equal(1, TftAugmentClickTracker.MapScreenPointToAugmentSlot(100 + 1280, 50 + 693, 100, 50, 2560, 1440));
        Assert.Equal(2, TftAugmentClickTracker.MapScreenPointToAugmentSlot(100 + 1856, 50 + 693, 100, 50, 2560, 1440));

        // 3440x1440 ultrawide (scaled width 2580 -> center crop shifts x by -330)
        Assert.Equal(0, TftAugmentClickTracker.MapScreenPointToAugmentSlot(1144, 693, 0, 0, 3440, 1440));
        Assert.Equal(1, TftAugmentClickTracker.MapScreenPointToAugmentSlot(1720, 693, 0, 0, 3440, 1440));
        Assert.Equal(2, TftAugmentClickTracker.MapScreenPointToAugmentSlot(2296, 693, 0, 0, 3440, 1440));

        // Reroll button (~y=835 in 1080p) and Hide button (~y=930 in 1080p) must return null
        Assert.Null(TftAugmentClickTracker.MapScreenPointToAugmentSlot(528, 835, 0, 0, 1920, 1080));
        Assert.Null(TftAugmentClickTracker.MapScreenPointToAugmentSlot(960, 835, 0, 0, 1920, 1080));
        Assert.Null(TftAugmentClickTracker.MapScreenPointToAugmentSlot(960, 930, 0, 0, 1920, 1080));
    }

    [Fact]
    public void MatchesRecordedClickHintNearAugmentCloseTimeAndIgnoresDistantClicks()
    {
        var tracker = new TftAugmentRoundTracker("2-1", 10);
        var cardA = new TftAugmentCatalog.Card("a", "Card A", "Desc A", "en_US", "a.png");
        var cardB = new TftAugmentCatalog.Card("b", "Card B", "Desc B", "en_US", "b.png");
        var cardC = new TftAugmentCatalog.Card("c", "Card C", "Desc C", "en_US", "c.png");
        tracker.ObserveOptions([cardA, cardB, cardC], 10.0, [false, false, false]);
        tracker.ObserveOptions([cardA, cardB, cardC], 10.2, [false, false, false]);

        var baseUtc = DateTimeOffset.UtcNow;
        var distantHints = new List<TftAugmentClickHint>
        {
            new(0, 4.0, baseUtc.AddSeconds(4)),
            new(2, 18.0, baseUtc.AddSeconds(18))
        };
        Assert.False(TftAugmentReviewer.TryMatchClickHint(distantHints, 12.0, tracker));
        Assert.Null(tracker.GetResult().Selected);

        var hintsWithPick = new List<TftAugmentClickHint>
        {
            new(0, 9.8, baseUtc.AddSeconds(9.8)),
            new(1, 11.92, baseUtc.AddSeconds(11.92)),
            new(2, 14.0, baseUtc.AddSeconds(14.0))
        };
        Assert.True(TftAugmentReviewer.TryMatchClickHint(hintsWithPick, 12.0, tracker));
        Assert.Equal("Card B", tracker.GetResult().Selected?.Name);
    }

    [Fact]
    public void DetectsChosenSlotFromPreClickHoverLiftCrossBorderGlowCursorMotionAndClickFlash()
    {
        var valid = new[] { true, true, true };

        // 1. Hover lift + cursor motion before click on slot 1, no closing flash
        var hoverLiftHistory = new List<TftAugmentReviewer.OpenFrameSample>();
        for (var i = 0; i < 16; i++)
        {
            var hovered = i >= 10;
            hoverLiftHistory.Add(new TftAugmentReviewer.OpenFrameSample(
                20.0 + i * 0.05,
                [110, hovered ? 124 : 110, 111],
                [85, hovered ? 91 : 85, 85],
                [0.1, hovered ? 2.4 : 0.1, 0.1],
                [false, false, false]));
        }
        Assert.Equal(1, TftAugmentReviewer.EvaluatePreClickHoverAndFlash(hoverLiftHistory, [0, 0, 0], valid, 4));

        // 2. Card hovered throughout the baseline (no temporal lift) -> cross-border brightness + motion identifies slot 2
        var steadyHoverHistory = new List<TftAugmentReviewer.OpenFrameSample>();
        for (var i = 0; i < 14; i++)
        {
            steadyHoverHistory.Add(new TftAugmentReviewer.OpenFrameSample(
                30.0 + i * 0.05,
                [112, 113, 127],
                [84, 85, 89],
                [0.1, 0.1, 1.9],
                [false, false, false]));
        }
        Assert.Equal(2, TftAugmentReviewer.EvaluatePreClickHoverAndFlash(steadyHoverHistory, [0, 0, 0], valid, 4));

        // 3. Click flash right on close selects slot 0 even with minimal hover lift
        var flashHistory = new List<TftAugmentReviewer.OpenFrameSample>();
        for (var i = 0; i < 12; i++)
        {
            flashHistory.Add(new TftAugmentReviewer.OpenFrameSample(
                40.0 + i * 0.05,
                [110, 110, 110],
                [85, 85, 85],
                [0.1, 0.1, 0.1],
                [false, false, false]));
        }
        Assert.Equal(0, TftAugmentReviewer.EvaluatePreClickHoverAndFlash(flashHistory, [18.0, 0, 0], valid, 4));

        // 4. Unhovered Hide click must return null instead of guessing
        Assert.Null(TftAugmentReviewer.EvaluatePreClickHoverAndFlash(flashHistory, [0, 0, 0], valid, 4));
    }

    [Fact]
    public void HideAndReopenClearsPrematurePickPreservesOptionsAndSelectsFinalPick()
    {
        var tracker = new TftAugmentRoundTracker("3-2", 40.0);
        var cardA = new TftAugmentCatalog.Card("a", "Card A", "Desc A", "en_US", "a.png", "combat");
        var cardB = new TftAugmentCatalog.Card("b", "Card B", "Desc B", "en_US", "b.png", "economy");
        var cardC = new TftAugmentCatalog.Card("c", "Card C", "Desc C", "en_US", "c.png", "item");
        var rerolledD = new TftAugmentCatalog.Card("d", "Card D", "Desc D", "en_US", "d.png", "emblem");

        // 1. Initial augment screen shown at t=40.0..43.0 before player clicks Hide.
        tracker.ObserveOptions([cardA, cardB, cardC], 40.0, [false, false, false]);
        tracker.ObserveOptions([cardA, cardB, cardC], 43.0, [true, true, true]);
        Assert.Equal(43.0, tracker.LastOfferTime);

        // 2. Spurious selection evidence observed right after Hide (before player actually picks).
        Assert.True(tracker.ObserveSelectionEvidence(cardA, 44.2, fromText: false, score: 0.48));
        Assert.Equal("Card A", tracker.GetResult().Selected?.Name);

        // 3. Player clicks Show at t=52.0 (same cards still on board) -> clears premature pick with zero phantom rerolls.
        tracker.ObserveOptions([cardA, cardB, cardC], 52.0, [true, true, true]);
        Assert.Null(tracker.GetResult().Selected);
        Assert.Equal(52.0, tracker.LastOfferTime);

        // 4. Player rerolls slot 1 to Card D and picks Card D.
        tracker.ObserveOptions([cardA, rerolledD, cardC], 53.0, [true, false, true]);
        tracker.ObserveOptions([cardA, rerolledD, cardC], 53.3, [true, false, true]);
        Assert.True(tracker.TrySelectSlot(1, 55.2));

        var result = tracker.GetResult();
        Assert.Equal("Card B", result.Slots[1].Initial?.Name);
        Assert.Equal("Card D", Assert.Single(result.Slots[1].Replacements).Name);
        Assert.Empty(result.Slots[0].Replacements);
        Assert.Equal("Card D", result.Selected?.Name);
    }

    [Fact]
    public void ReopenWaitHelpersThrottleAndExpireCleanlyAfterGraceWindow()
    {
        Assert.False(TftAugmentReviewer.ShouldStopWaitingForReopen(null, 100.0));
        Assert.False(TftAugmentReviewer.ShouldStopWaitingForReopen(40.0, 95.0));
        Assert.True(TftAugmentReviewer.ShouldStopWaitingForReopen(40.0, 95.1));

        // Immediate post-close selection window (<= 4.5s): never skip
        Assert.False(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 44.0, 1));
        Assert.False(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 44.0, 2));

        // 4.5s .. 25s: 3 fps (even frames only)
        Assert.False(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 50.0, 0));
        Assert.True(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 50.0, 1));

        // 25s .. 55s: 2 fps (every 3rd frame)
        Assert.False(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 70.0, 3));
        Assert.True(TftAugmentReviewer.ShouldSkipIdleReopenCheck(40.0, 70.0, 4));
    }

    [Fact]
    public void TryMatchClickHintRejectsBoardClicksTooFarAfterClose()
    {
        var tracker = new TftAugmentRoundTracker("2-1", 10);
        var cardA = new TftAugmentCatalog.Card("a", "Card A", "Desc A", "en_US", "a.png");
        var cardB = new TftAugmentCatalog.Card("b", "Card B", "Desc B", "en_US", "b.png");
        var cardC = new TftAugmentCatalog.Card("c", "Card C", "Desc C", "en_US", "c.png");
        tracker.ObserveOptions([cardA, cardB, cardC], 10.0, [false, false, false]);
        tracker.ObserveOptions([cardA, cardB, cardC], 10.2, [false, false, false]);

        var baseUtc = DateTimeOffset.UtcNow;
        var postCloseBoardClick = new List<TftAugmentClickHint>
        {
            new(2, 12.35, baseUtc.AddSeconds(12.35))
        };
        Assert.False(TftAugmentReviewer.TryMatchClickHint(postCloseBoardClick, 12.0, tracker));

        var validPickNearClose = new List<TftAugmentClickHint>
        {
            new(2, 12.10, baseUtc.AddSeconds(12.10))
        };
        Assert.True(TftAugmentReviewer.TryMatchClickHint(validPickNearClose, 12.0, tracker));
        Assert.Equal("Card C", tracker.GetResult().Selected?.Name);
    }

    [Fact]
    public void MatchesPickedAugmentFromLeftTotemBarAcrossMultipleFrames()
    {
        const int w = 320;
        const int h = 160;
        const int iconSize = 35; // 1920x1080 calibrated left bar icon size

        // Create 3 distinct 18x18 synthetic candidate templates
        var templates = new float[3][];
        void DrawCandidateGlyph(byte[] buf, int stride, int cx, int cy, int sz, int variant)
        {
            var left = cx - sz / 2;
            var top = cy - sz / 2;
            // Draw dark HUD box border
            for (var py = Math.Max(0, top - 3); py <= Math.Min(h - 1, top + sz + 2); py++)
            {
                for (var px = Math.Max(0, left - 3); px <= Math.Min(w - 1, left + sz + 2); px++)
                {
                    buf[py * stride + px] = 22;
                }
            }
            // Draw variant-specific bright pattern inside [left..left+sz, top..top+sz]
            for (var py = 0; py < sz; py++)
            {
                for (var px = 0; px < sz; px++)
                {
                    var nx = (double)px / sz;
                    var ny = (double)py / sz;
                    var val = variant switch
                    {
                        0 => ny < 0.45 && nx is > 0.2 and < 0.8 ? 225 : 24, // top horizontal bar
                        1 => nx > 0.55 && ny is > 0.15 and < 0.85 ? 225 : 24, // right vertical bar
                        _ => Math.Abs(nx - ny) < 0.16 && nx is > 0.18 and < 0.82 ? 225 : 24 // diagonal slash
                    };
                    buf[(top + py) * stride + (left + px)] = (byte)val;
                }
            }
        }

        // Extract primary 18x18 normalized templates from isolated glyphs
        for (var s = 0; s < 3; s++)
        {
            var tmp = new byte[w * h];
            Array.Fill(tmp, (byte)18);
            DrawCandidateGlyph(tmp, w, 120, 80, iconSize, s);
            templates[s] = TftAugmentReviewer.ReadIcon(tmp, 120, 80, iconSize, 0, 0, w, h);
        }

        // Frame A & B: real board with dark bar at x~116, y~77 (calibrated left-bar area) showing earlier round (cx=98) + picked candidate #1 (cx=134)
        byte[] BuildTotemFrame()
        {
            var f = new byte[w * h];
            Array.Fill(f, (byte)135); // bright arena background
            // Earlier unrelated round icon (checkerboard) at cx=98
            for (var py = 59; py <= 95; py++)
            {
                for (var px = 80; px <= 154; px++) f[py * w + px] = 22;
            }
            for (var py = 62; py < 94; py++)
            {
                for (var px = 82; px < 114; px++)
                {
                    f[py * w + px] = ((px / 5 + py / 5) % 2 == 0) ? (byte)190 : (byte)28;
                }
            }
            // Chosen augment = slot 1 at cx=135, cy=77
            DrawCandidateGlyph(f, w, 135, 77, iconSize, 1);
            return f;
        }

        // Frame C: player temporarily panning camera to a bright board without augment bar
        var scoutFrame = new byte[w * h];
        Array.Fill(scoutFrame, (byte)140);

        var scores = new[]
        {
            TftAugmentReviewer.MatchLeftTotemFrame(BuildTotemFrame(), w, h, templates),
            TftAugmentReviewer.MatchLeftTotemFrame(scoutFrame, w, h, templates),
            TftAugmentReviewer.MatchLeftTotemFrame(BuildTotemFrame(), w, h, templates)
        };

        var winner = TftAugmentReviewer.EvaluateLeftTotemVotes(scores, [true, true, true]);
        Assert.Equal(1, winner);
    }

    [Fact]
    public void PluginLoaderVerifiesManifestLoadsAnalyzerAndUnloadsCleanly()
    {
        var pluginDll = Path.Combine(AppContext.BaseDirectory, "OwlRec.Plugin.TftAugments.dll");
        Assert.True(File.Exists(pluginDll));

        var tempDir = Path.Combine(Path.GetTempPath(), $"owlrec_plugintest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var copiedDll = Path.Combine(tempDir, "OwlRec.Plugin.TftAugments.dll");
            File.Copy(pluginDll, copiedDll, overwrite: true);
            var bytes = File.ReadAllBytes(copiedDll);
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            var manifestPath = Path.Combine(tempDir, "plugin-manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(
                new TftPluginManifest("test", "OwlRec.Plugin.TftAugments.dll", bytes.Length, sha),
                OwlJsonOptions.Default));

            var loader = new TftAugmentPluginLoader();
            var loaded = loader.TryLoad(copiedDll, manifestPath);
            Assert.NotNull(loaded);
            loader.Unload();

            // Tampered SHA-256 must be rejected
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(
                new TftPluginManifest("test", "OwlRec.Plugin.TftAugments.dll", bytes.Length, new string('0', 64)),
                OwlJsonOptions.Default));
            Assert.Null(loader.TryLoad(copiedDll, manifestPath));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ActivePluginPathsPrefersVerifiedNewerUserCacheOverInstallDir()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"owlrec_plugincache_{Guid.NewGuid():N}");
        var installDir = Path.Combine(tempRoot, "install", "tft-augments");
        var cacheDir = Path.Combine(tempRoot, "cache");
        Directory.CreateDirectory(installDir);
        try
        {
            var catalog = new TftAugmentCatalog(Path.Combine(installDir, "catalog-19.1.json"), userCacheDir: cacheDir, allowUserCache: true);
            var oldBytes = "old-plugin-v2913"u8.ToArray();
            var oldSha = Convert.ToHexString(SHA256.HashData(oldBytes));
            File.WriteAllBytes(catalog.PluginDllPath, oldBytes);
            File.WriteAllText(catalog.PluginManifestPath, JsonSerializer.Serialize(
                new TftPluginManifest("2.9.13", "OwlRec.Plugin.TftAugments.dll", oldBytes.Length, oldSha),
                OwlJsonOptions.Default));

            // Without cache, resolves install dir
            Assert.Equal(catalog.PluginDllPath, catalog.GetActivePluginPaths().DllPath);

            // With verified newer user-cache plugin, resolves user-cache dir
            var cachePluginDir = Path.GetDirectoryName(catalog.CachePluginDllPath)!;
            Directory.CreateDirectory(cachePluginDir);
            var newBytes = "new-plugin-v2915"u8.ToArray();
            var newSha = Convert.ToHexString(SHA256.HashData(newBytes));
            File.WriteAllBytes(catalog.CachePluginDllPath, newBytes);
            File.WriteAllText(catalog.CachePluginManifestPath, JsonSerializer.Serialize(
                new TftPluginManifest("2.9.15", "OwlRec.Plugin.TftAugments.dll", newBytes.Length, newSha),
                OwlJsonOptions.Default));

            Assert.Equal(catalog.CachePluginDllPath, catalog.GetActivePluginPaths().DllPath);

            // Tampered user-cache plugin must be rejected and fall back to install dir
            File.WriteAllBytes(catalog.CachePluginDllPath, "tampered"u8.ToArray());
            Assert.Equal(catalog.PluginDllPath, catalog.GetActivePluginPaths().DllPath);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void TftReviewModelsJsonRoundTripWithBinaryCompatibleOverloads()
    {
        var legacyCard = new TftShopCard(1, "Ahri", 4, true);
        var legacyHit = new TftStarHit("Ahri", 2, 4, 420.5, "live");
        var legacyRound = new TftShopRound(
            "4-2", 410.0, 8, 52, 12, 10, 20, 40, true,
            [new TftShopSnapshot(412.0, 40, 1, false, [legacyCard])],
            [legacyHit]);
        var legacyChamp = new TftChampionInfo("TFT_Ahri", "Ahri", 4, "en_US", "TFT_Ahri.png");
        var review = new TftAugmentReview(
            "Ready",
            [],
            [legacyRound],
            [new TftFinalTrait("Set_Trait", "Arcanist", 4, 2, 6, 900.0, "both", "arcanist.png")]);

        var json = JsonSerializer.Serialize(review, OwlJsonOptions.Default);
        var roundTripped = JsonSerializer.Deserialize<TftAugmentReview>(json, OwlJsonOptions.Default);

        Assert.NotNull(roundTripped);
        Assert.Equal("Ready", roundTripped.State);
        Assert.Single(roundTripped.ShopRounds!);
        Assert.Equal("Ahri", roundTripped.ShopRounds![0].Snapshots[0].Cards[0].Name);
        Assert.Equal("Ahri", roundTripped.ShopRounds![0].StarHits[0].UnitName);
        Assert.Single(roundTripped.FinalTraits!);
        Assert.Equal("Arcanist", roundTripped.FinalTraits![0].Name);

        var champJson = JsonSerializer.Serialize(legacyChamp, OwlJsonOptions.Default);
        var champBack = JsonSerializer.Deserialize<TftChampionInfo>(champJson, OwlJsonOptions.Default);
        Assert.NotNull(champBack);
        Assert.Equal("TFT_Ahri", champBack.Id);
    }

    [Fact]
    public void ShopActionTrackingMapsButtonsParsesKeysAndSuppressesChatInput()
    {
        // 1920x1080 button coordinates
        Assert.Equal("buy_xp", TftAugmentClickTracker.MapScreenPointToShopAction(430, 955, 0, 0, 1920, 1080));
        Assert.Equal("reroll", TftAugmentClickTracker.MapScreenPointToShopAction(430, 1030, 0, 0, 1920, 1080));
        Assert.Null(TftAugmentClickTracker.MapScreenPointToShopAction(960, 540, 0, 0, 1920, 1080));

        // 4K (3840x2160) scaled coordinates
        Assert.Equal("buy_xp", TftAugmentClickTracker.MapScreenPointToShopAction(860, 1910, 0, 0, 3840, 2160));
        Assert.Equal("reroll", TftAugmentClickTracker.MapScreenPointToShopAction(860, 2060, 0, 0, 3840, 2160));

        // Virtual key parsing
        Assert.True(TftAugmentClickTracker.TryParseVirtualKey("D", out var vkD));
        Assert.Equal(0x44, vkD);
        Assert.True(TftAugmentClickTracker.TryParseVirtualKey("f", out var vkF));
        Assert.Equal(0x46, vkF);
        Assert.True(TftAugmentClickTracker.TryParseVirtualKey("F4", out var vkF4));
        Assert.Equal(0x73, vkF4);
        Assert.True(TftAugmentClickTracker.TryParseVirtualKey("Space", out var vkSpace));
        Assert.Equal(0x20, vkSpace);
        Assert.False(TftAugmentClickTracker.TryParseVirtualKey("", out _));
        Assert.False(TftAugmentClickTracker.TryParseVirtualKey("None", out _));

        // Chat suppression state machine: typing D/F after Enter must be ignored
        var guard = new TftAugmentClickTracker.ChatInputSuppressor();
        var t0 = DateTimeOffset.UtcNow;
        Assert.True(guard.ShouldAllowHotkey(t0, anyModifierDown: false));
        Assert.False(guard.ShouldAllowHotkey(t0, anyModifierDown: true)); // Ctrl/Alt/Shift held

        guard.OnEnterPressed(t0);
        Assert.True(guard.IsChatOpen);
        Assert.False(guard.ShouldAllowHotkey(t0.AddSeconds(1), anyModifierDown: false));

        // Second Enter sends chat and re-enables hotkeys
        guard.OnEnterPressed(t0.AddSeconds(2));
        Assert.False(guard.IsChatOpen);
        Assert.True(guard.ShouldAllowHotkey(t0.AddSeconds(2.1), anyModifierDown: false));

        // Escape cancels chat
        guard.OnEnterPressed(t0.AddSeconds(3));
        Assert.True(guard.IsChatOpen);
        guard.OnEscapePressed();
        Assert.False(guard.IsChatOpen);

        // Clicking outside chat (e.g. shop/board) dismisses chat
        guard.OnEnterPressed(t0.AddSeconds(4));
        guard.OnLeftClickNormalized(960, 1000);
        Assert.False(guard.IsChatOpen);

        // Safety auto-close timeout if user missed Enter
        guard.OnEnterPressed(t0.AddSeconds(5));
        Assert.True(guard.ShouldAllowHotkey(t0.AddSeconds(35), anyModifierDown: false));
        Assert.False(guard.IsChatOpen);
    }

    [Fact]
    public void BuildShopRoundsReconcilesLiveShopActionHintsForBuyXpAndRollDown()
    {
        var now = DateTimeOffset.UtcNow;
        var events = new[]
        {
            new TimelineEvent("e1", "clip1", TimelineEventType.Objective, "Stage 4-2", 400.0, now),
            new TimelineEvent("e2", "clip1", TimelineEventType.Objective, "Stage 4-3", 450.0, now.AddSeconds(50))
        };
        var frames = new[]
        {
            new TftShopReviewer.ObservedShopFrame(
                405.0,
                50,
                7,
                [new TftShopReviewer.ObservedSlot(1, "Ahri", 4, false, "TFT_Ahri.png")],
                XpCur: 12,
                XpMax: 48)
        };
        var hints = new[]
        {
            new TftShopActionHint(408.0, now.AddSeconds(8), "buy_xp", "key"),
            new TftShopActionHint(409.0, now.AddSeconds(9), "buy_xp", "key"),
            new TftShopActionHint(410.0, now.AddSeconds(10), "buy_xp", "click"),
            new TftShopActionHint(415.0, now.AddSeconds(15), "reroll", "key"),
            new TftShopActionHint(416.0, now.AddSeconds(16), "reroll", "key"),
            new TftShopActionHint(417.0, now.AddSeconds(17), "reroll", "key"),
            new TftShopActionHint(418.0, now.AddSeconds(18), "reroll", "key")
        };

        var rounds = TftShopReviewer.BuildShopRounds(frames, events, null, null, hints);
        Assert.Single(rounds);
        var r = rounds[0];
        Assert.Equal("4-2", r.Stage);
        Assert.Equal(0, r.XpBuyCount); // Raw XP inputs alone are not confirmed purchases.
        Assert.Equal(0, r.XpGoldSpent);
        Assert.Equal(4, r.RollCount);
        Assert.Equal(0, r.RollGoldSpent); // No post-action gold observation to price these four rerolls.
        Assert.True(r.IsRollDown);
    }

    [Fact]
    public void ParseCommunityDragonJsonPreservesSet10RevivalAlongsideNewerSets()
    {
        const string json = """
        {
          "setData": [
            { "number": 16, "traits": [{ "apiName": "TFT16_Mage", "name": "法師", "icon": "ASSETS/t16.tex", "effects": [{ "minUnits": 2, "style": 1 }] }], "champions": [{ "apiName": "TFT16_Lux", "name": "拉克絲", "cost": 3, "traits": ["法師"], "squareIcon": "ASSETS/lux16.tex" }] },
            { "number": 15, "traits": [], "champions": [] },
            { "number": 14, "traits": [], "champions": [] },
            { "number": 13, "traits": [], "champions": [] },
            { "number": 12, "traits": [], "champions": [] },
            {
              "number": 10,
              "traits": [
                { "apiName": "Set10_Jazz", "name": "爵士樂", "icon": "ASSETS/jazz.tex", "effects": [{ "minUnits": 2, "style": 1 }, { "minUnits": 3, "style": 2 }] }
              ],
              "champions": [
                { "apiName": "TFT10_Bard", "name": "巴德", "cost": 2, "traits": ["爵士樂"], "squareIcon": "ASSETS/bard10.tex" }
              ]
            }
          ]
        }
        """;

        var champs = new List<TftChampionInfo>();
        var traits = new List<TftTraitCatalogItem>();
        TftAugmentCatalog.ParseCommunityDragonJson(json, "zh_TW", champs, traits);

        Assert.Contains(traits, t => t.Name == "爵士樂" && t.ApiName == "Set10_Jazz");
        Assert.Contains(champs, c => c.Name == "巴德" && c.Cost == 2);
        Assert.Contains(traits, t => t.Name == "法師");
    }

    [Fact]
    public void MergeTftReviewWithScopePreservesUnselectedSections()
    {
        var existingAugs = new[]
        {
            new TftAugmentRound("2-1", 120.0, [], new TftAugmentChoice("Rich Get Richer", null, 125.0))
        };
        var existingShop = new[]
        {
            new TftShopRound("4-2", 400.0, 8, 50, 20, 5, 10, 30, true, [], [])
        };
        var existingTraits = new[]
        {
            new TftFinalTrait("Set10_Jazz", "爵士樂", 2, 1, 3, 900.0, "left_bar")
        };
        var existing = new TftAugmentReview("Ready", existingAugs, existingShop, existingTraits);

        var freshTraits = new[]
        {
            new TftFinalTrait("Set10_Jazz", "爵士樂", 3, 2, 4, 920.0, "left_bar")
        };
        var incomingTraitsOnly = new TftAugmentReview("Ready", [], null, freshTraits);

        var merged = OwlRec.Core.Services.OwlRecOrchestrator.MergeTftReviewWithScope(
            existing,
            incomingTraitsOnly,
            new TftReviewScope(IncludeAugments: false, IncludeShop: false, IncludeTraits: true));

        Assert.Single(merged.Rounds);
        Assert.Equal("2-1", merged.Rounds[0].Stage);
        Assert.Single(merged.ShopRounds!);
        Assert.Equal("4-2", merged.ShopRounds![0].Stage);
        Assert.Single(merged.FinalTraits!);
        Assert.Equal(3, merged.FinalTraits![0].Count);
    }

    [Fact]
    public void ParseLeftBarOcrTextHandlesCountPrefixAndFractionFormat()
    {
        var traits = new[]
        {
            new TftTraitCatalogItem("Set10_Jazz", "爵士樂", "zh_TW", "jazz.png"),
            new TftTraitCatalogItem("Set10_Dazzler", "主唱", "zh_TW", "dazzler.png", Breakpoints: [new(2, 1)]),
            new TftTraitCatalogItem("Set10_Guardian", "保鏢", "zh_TW", "guardian.png", Breakpoints: [new(4, 1)])
        };

        var ocr = "3 爵士樂\n主唱 1/2\n保鏢\n2/4";
        var parsed = TftTraitsReviewer.ParseLeftBarOcrText(ocr, traits, 980.0);

        Assert.Contains(parsed, o => o.TraitName == "爵士樂" && o.Count == 3);
        Assert.Contains(parsed, o => o.TraitName == "主唱" && o.Count == 1);
        Assert.Contains(parsed, o => o.TraitName == "保鏢" && o.Count == 2);
    }

    [Fact]
    public void ParseLeftBarOcrTextHandlesGluedCjkDigitsAndDigitPrefixedTraitNames()
    {
        var traits = new[]
        {
            new TftTraitCatalogItem("Set10_Jazz", "爵士樂", "zh_TW", "jazz.png"),
            new TftTraitCatalogItem("Set10_Heartsteel", "心鋼之聲", "zh_TW", "heartsteel.png"),
            new TftTraitCatalogItem("Set10_8Bit", "8位元", "zh_TW", "8bit.png")
        };

        var ocr = "3爵士樂\n2 / 3 / 4\n4心鋼之聲\n2 8位元\n2 / 4 / 6";
        var parsed = TftTraitsReviewer.ParseLeftBarOcrText(ocr, traits, 1020.0);

        Assert.Contains(parsed, o => o.TraitName == "爵士樂" && o.Count == 3);
        Assert.Contains(parsed, o => o.TraitName == "心鋼之聲" && o.Count == 4);
        Assert.Contains(parsed, o => o.TraitName == "8位元" && o.Count == 2);
    }

    [Fact]
    public void ParseLeftBarOcrTextHandlesSpacedCjkWithoutInventingBreakpointCounts()
    {
        var traits = new[]
        {
            new TftTraitCatalogItem(
                "DA_Encore19", "要不要來首安可曲", "zh_TW", "DA_Encore19.png", null,
                [new TftTraitBreakpoint(2, 1), new TftTraitBreakpoint(4, 3)],
                ["Encore", "安可"]),
            new TftTraitCatalogItem(
                "DA_Arcanist19", "奧術大師", "zh_TW", "DA_Arcanist19.png", null,
                [new TftTraitBreakpoint(2, 1), new TftTraitBreakpoint(4, 2), new TftTraitBreakpoint(6, 3)],
                ["Arcanist"])
        };

        var ocr = "2 要 不 要 來 首 安 可 曲\n2 > 4\n奧 術 大\n2 > 4 > 6";
        var parsed = TftTraitsReviewer.ParseLeftBarOcrText(ocr, traits, 1100.0);

        Assert.Contains(parsed, o => o.TraitName == "要不要來首安可曲" && o.Count == 2);
        Assert.DoesNotContain(parsed, o => o.TraitName == "奧術大師"); // The fixture deliberately truncates that OCR name.
        var exactUncounted = Assert.Single(TftTraitsReviewer.ParseLeftBarOcrText("奧 術 大 師\n2 > 4 > 6", traits, 1100));
        Assert.Equal("奧術大師", exactUncounted.TraitName);
        Assert.Null(exactUncounted.Count);
        Assert.Equal(4, TftTraitsReviewer.DecodeRepeatedPillDigits("44 4 4", 8));
        Assert.Equal(2, TftTraitsReviewer.DecodeRepeatedPillDigits("2222", 8));
        Assert.Equal(10, TftTraitsReviewer.DecodeRepeatedPillDigits("10 10 10 10", 14));
    }

    [Fact]
    public void MergeTraitsAndChampionsWithChokoMkpPopulatesSet19Data()
    {
        const string ddJson = """
        {
          "data": {
            "DA_Encore19": { "id": "DA_Encore19", "name": "要不要來首安可曲", "image": { "full": "DA_Encore19.png" } },
            "DA_Jazz19": { "id": "DA_Jazz19", "name": "爵士樂", "image": { "full": "DA_Jazz19.png" } },
            "DA_Illbeats19": { "id": "DA_Illbeats19", "name": "IllBeats", "image": { "full": "DA_Illbeats19.png" } }
          }
        }
        """;

        const string chokoJson = """
        {
          "patch": { "set": 19, "patch": "19.1" },
          "gamedata": {
            "traits": [
              { "key": "Encore", "en": "Encore", "zh": "安可", "breakpoints": [2, 4], "kind": "origin" },
              { "key": "Jazz", "en": "Jazz", "zh": "爵士樂", "breakpoints": [2, 3, 4], "kind": "origin" },
              { "key": "ILLBEATS", "en": "ILLBEATS", "zh": "ILLBEATS", "breakpoints": [2, 4, 6], "kind": "origin" }
            ],
            "champions": [
              { "key": "Yuumi", "en": "Yuumi", "zh": "悠咪", "cost": 4, "traits": ["Encore", "Jazz"] },
              { "key": "Annie", "en": "Annie", "zh": "安妮", "cost": 4, "traits": ["Encore", "ILLBEATS"] }
            ],
            "emblems": [
              { "key": "JazzEmblem", "en": "Jazz Emblem", "zh": "爵士樂徽章", "trait": "Jazz" }
            ]
          },
          "comps": [
            {
              "id": "s19pbe_encore_yuumi",
              "name": "金絲貓",
              "tier": "A",
              "core": ["Yuumi", "Annie"],
              "boards": {
                "lv8": {
                  "units": [
                    { "key": "Yuumi", "star": 2, "items": [] },
                    { "key": "Annie", "star": 2, "items": [] }
                  ]
                }
              }
            }
          ]
        }
        """;

        var ddTraits = new List<TftTraitCatalogItem>();
        TftAugmentCatalog.ParseDataDragonTraitsJson(ddJson, "16.23.1", "zh_TW", ddTraits);
        var bundle = TftAugmentCatalog.ParseChokoMkpSiteDataJson(chokoJson, "https://chokomkp.com/data/s19/site-data.json");

        Assert.NotNull(bundle);
        Assert.Equal(19, bundle!.SetNumber);
        Assert.Single(bundle.Comps);
        Assert.Equal("金絲貓", bundle.Comps[0].Name);
        Assert.Equal(2, bundle.Comps[0].BoardTraitMaps[0]["Encore"]);

        var mergedTraits = TftAugmentCatalog.MergeTraitsWithChoko(ddTraits, bundle.Traits);
        var encore = Assert.Single(mergedTraits, t => t.ApiName == "DA_Encore19");
        Assert.Equal("要不要來首安可曲", encore.Name);
        Assert.NotNull(encore.Breakpoints);
        Assert.Equal([2, 4], encore.Breakpoints!.Select(b => b.MinUnits).ToArray());
        Assert.Contains("Encore", encore.Aliases!);
        Assert.Contains("安可", encore.Aliases!);

        var ddChamps = new[]
        {
            new TftChampionInfo("DA_Yuumi19", "悠咪", 4, "zh_TW", "DA_Yuumi19.png"),
            new TftChampionInfo("DA_Annie19", "安妮", 4, "zh_TW", "DA_Annie19.png")
        };
        var mergedChamps = TftAugmentCatalog.MergeChampionsWithChoko(ddChamps, bundle.Champions);
        var yuumi = Assert.Single(mergedChamps, c => c.Name == "悠咪");
        Assert.Equal(["Encore", "Jazz"], yuumi.Traits!);
    }

    [Fact]
    public void NoisyCountsAndAmbiguousTraitNamesRemainUnknown()
    {
        TftTraitCatalogItem[] traits = [new("A", "Jazz", "en_US", null), new("B", "Jaxx", "en_US", null), new("C", "Jaxz", "en_US", null)];
        Assert.Null(Assert.Single(TftTraitsReviewer.ParseLeftBarOcrText("Jazz", traits, 10)).Count);
        Assert.All(TftTraitsReviewer.ParseLeftBarOcrText("Jazz\n1/2\nJaxx", traits, 10), t => Assert.Null(t.Count));
        Assert.Empty(TftTraitsReviewer.ParseLeftBarOcrText("Jazz 2 > 4 > 6", traits, 10));
        Assert.Empty(TftTraitsReviewer.ParseLeftBarOcrText("3 Jax", traits, 10));
        TftTraitCatalogItem[] aliasTraits = [new("Eight", "8位元", "zh_TW", null, null, null, ["8-Bit"])];
        Assert.Null(Assert.Single(TftTraitsReviewer.ParseLeftBarOcrText("8-Bit", aliasTraits, 10)).Count);
        Assert.Contains(TftTraitsReviewer.ParseLeftBarOcrText("3 8-Bit", aliasTraits, 10), t => t.Count == 3);
        Assert.Null(TftTraitsReviewer.DecodeRepeatedPillDigits("2 2 4 4", 8));
        Assert.Null(TftTraitsReviewer.DecodeRepeatedPillDigits("10 10 12 12", 14));
        Assert.Null(TftTraitsReviewer.DecodeRepeatedPillDigits("|", 3));
        var row = new TftTraitsReviewer.LeftBarTraitObservation("Jazz", 3, 10);
        var counts = new[] { row, row, row with { OffsetSeconds = 16 }, row with { Count = 6, OffsetSeconds = 22 } };
        var result = Assert.Single(TftTraitsReviewer.CombineFinalTraits(counts, traits));
        Assert.Equal(3, result.Count);
        Assert.Equal(16.0, result.OffsetSeconds);
    }

    [Fact]
    public void HostDoesNotSupplementAReadableSidebar()
    {
        var traits = new[]
        {
            new TftTraitCatalogItem("DA_Jazz19", "爵士樂", "zh_TW", "DA_Jazz19.png", null,
                [new TftTraitBreakpoint(2, 1), new TftTraitBreakpoint(3, 2)], ["Jazz"]),
            new TftTraitCatalogItem("DA_Frontman19", "主唱", "zh_TW", "DA_Frontman19.png", null,
                [new TftTraitBreakpoint(2, 1), new TftTraitBreakpoint(4, 3)], ["Frontman"])
        };
        var champions = new[]
        {
            new TftChampionInfo("DA_Elise19", "伊莉絲", 1, "zh_TW", null, ["Frontman"]),
            new TftChampionInfo("DA_Ahri19", "阿璃", 4, "zh_TW", null, ["Frontman", "Jazz"])
        };
        var visibleLeftBar = new[]
        {
            new TftFinalTrait("DA_Jazz19", "爵士樂", 3, 2, null, 1200.0, "left_bar", "DA_Jazz19.png")
        };
        var shopRounds = new[]
        {
            new TftShopRound(
                "4-2", 600.0, 8, 50, 10, 8, 16, 40, true,
                [],
                [
                    new TftStarHit("伊莉絲", 2, 1, 610.0, "shop"),
                    new TftStarHit("阿璃", 2, 4, 612.0, "shop")
                ])
        };

        var supplemented = TftCompMatcher.SupplementDeducedTraits(visibleLeftBar, [], shopRounds, champions, traits, 1200.0);
        Assert.Equal(visibleLeftBar, supplemented.ToArray());
        // A previous release mixed OCR and estimates. Only its visible name remains trustworthy.
        var legacy = visibleLeftBar[0] with { Source = "both" };
        var mixed = new[] { legacy, legacy with { ApiName = "DA_Frontman19", Source = "deduced" } };
        Assert.Equal(legacy with { Count = 0, ActiveStyle = 0, NextBreakpoint = null, Source = "left_bar_name" },
            Assert.Single(TftCompMatcher.SupplementDeducedTraits(mixed, [], shopRounds, champions, traits, 620)));
    }

    [Fact]
    public void MatchBestCompPrefersBaseCompOverEmblemVariantUnlessPlayerEquippedEmblem()
    {
        var traits = new[]
        {
            new TftTraitCatalogItem("DA_Jazz19", "爵士樂", "zh_TW", null, null, [new TftTraitBreakpoint(2, 1), new TftTraitBreakpoint(3, 2)], ["Jazz"]),
            new TftTraitCatalogItem("DA_Encore19", "要不要來首安可曲", "zh_TW", null, null, [new TftTraitBreakpoint(2, 1)], ["Encore"]),
            new TftTraitCatalogItem("DA_Illbeats19", "IllBeats", "zh_TW", null, null, [new TftTraitBreakpoint(2, 1)], ["ILLBEATS"]),
            new TftTraitCatalogItem("DA_Juggernaut19", "重裝戰士", "zh_TW", null, null, [new TftTraitBreakpoint(2, 1)], ["Juggernaut"])
        };
        var champs = new[]
        {
            new TftChampionInfo("DA_Yuumi19", "悠咪", 4, "zh_TW", null, ["Encore", "Jazz"]),
            new TftChampionInfo("DA_Annie19", "安妮", 4, "zh_TW", null, ["Encore", "ILLBEATS"])
        };

        var boardTraits = new Dictionary<string, int>
        {
            ["Jazz"] = 3,
            ["Encore"] = 2,
            ["ILLBEATS"] = 2,
            ["Juggernaut"] = 2
        };

        var comps = new[]
        {
            new TftCompCatalogEntry(
                "s19pbe_encore_yuumi", "金絲貓", "A", 19,
                ["Yuumi", "Annie"], [boardTraits], [["Yuumi", "Annie"]],
                RequiresEmblem: false, RequiredEmblemTrait: null, "chokomkp", "https://chokomkp.com/s19/"),
            new TftCompCatalogEntry(
                "s19pbe_encore_yuumi__tr_juggernaut", "金絲貓 · 重裝轉", "S", 19,
                ["Yuumi", "Annie"], [boardTraits], [["Yuumi", "Annie"]],
                RequiresEmblem: true, RequiredEmblemTrait: "Juggernaut", "chokomkp", "https://chokomkp.com/s19/")
        };

        var observed = new[]
        {
            new TftFinalTrait("DA_Jazz19", "爵士樂", 3, 2, 4, 1200, "left_bar"),
            new TftFinalTrait("DA_Encore19", "要不要來首安可曲", 2, 1, 4, 1200, "left_bar"),
            new TftFinalTrait("DA_Illbeats19", "IllBeats", 2, 1, 4, 1200, "left_bar"),
            new TftFinalTrait("DA_Juggernaut19", "重裝戰士", 2, 1, 4, 1200, "left_bar")
        };

        var board = new TftFinalBoard([new("DA_Yuumi19", 2, []), new("DA_Annie19", 2, [])], 19);
        // Without evidence of an equipped emblem, base wins over S-tier variant.
        var baseMatch = TftCompMatcher.MatchBestComp(observed, [], [], comps, traits, champs, board);
        Assert.NotNull(baseMatch);
        Assert.Equal("金絲貓", baseMatch!.Name);

        // An augment does not prove it was equipped.
        var emblemAugs = new[]
        {
            new TftAugmentRound("2-1", 100, [], new TftAugmentChoice("重裝戰士之徽", "獲得1個重裝戰士徽章", 110, null, "emblem"))
        };
        Assert.Equal(baseMatch, TftCompMatcher.MatchBestComp(observed, [], emblemAugs, comps, traits, champs, board));
        var equipped = board with { Units = [board.Units[0] with { ItemIds = ["DA_Juggernaut19_Emblem"] }, board.Units[1]] };
        var emblemMatch = TftCompMatcher.MatchBestComp(observed, [], [], comps, traits, champs, equipped);
        Assert.NotNull(emblemMatch);
        Assert.Equal("金絲貓 · 重裝轉", emblemMatch!.Name);
    }

    [Fact]
    public void TryBuildAutoCompTitleRenamesDefaultTitleAndPreservesManualTitle()
    {
        var comp = new TftDetectedComp("金絲貓", "A", 0.89, "chokomkp", "s19pbe_encore_yuumi", "https://chokomkp.com/s19/");

        TftFinalTrait[] verified = [new("Jazz", "Jazz", 3, 2, null, 1200, "left_bar")];
        var defaultClip = new ClipRecord
        {
            Id = "c1",
            GameId = "tft",
            Title = "聯盟戰棋 · 第 1 名 · 前四勝出"
        };
        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, verified));
        var board = new TftFinalBoard([new("DA_Yuumi19", 2, []), new("DA_Annie19", 2, [])], 19);
        defaultClip.Metadata = new ClipMetadata { TftFinalBoard = board };
        Assert.Equal("金絲貓", TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, verified));
        Assert.Equal("金絲貓", TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, [verified[0] with { Source = "final_board" }]));
        defaultClip.Metadata.TftTitleManuallyEdited = true;
        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, verified));

        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, [verified[0] with { Source = "both" }]));
        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(defaultClip, comp, [verified[0] with { Source = "deduced" }]));
        var prevAutoClip = new ClipRecord
        {
            Id = "c2",
            GameId = "tft",
            Title = "4 古典樂 · 2 爵士樂",
            Metadata = new ClipMetadata { TftAutoCompTitle = "4 古典樂 · 2 爵士樂", TftFinalBoard = board }
        };
        Assert.Equal("金絲貓", TftCompMatcher.TryBuildAutoCompTitle(prevAutoClip, comp, verified));

        var manualClip = new ClipRecord
        {
            Id = "c3",
            GameId = "tft",
            Title = "神抽三星悠咪逆轉吃雞",
            Metadata = new ClipMetadata { TftAutoCompTitle = "4 古典樂 · 2 爵士樂", TftFinalBoard = board }
        };
        Assert.Null(TftCompMatcher.TryBuildAutoCompTitle(manualClip, comp, verified));
    }
}
