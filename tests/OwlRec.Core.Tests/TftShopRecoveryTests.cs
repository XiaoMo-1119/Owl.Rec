using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopRecoveryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void PriceUsesCoinDigitNotTheRemainingRollBadge(int gold)
    {
        var pixels = new byte[1260 * 208];
        void Fill(int x, int y, int w, int h, byte color = 205)
        {
            for (var j = y; j < y + h; j++) Array.Fill(pixels, color, j * 1260 + x, w);
        }
        Fill(42, 145, 22, 7);
        Fill(44, 175, 7, 6);
        Fill(145, 144, 10, 14);
        Assert.Null(TftShopReviewer.ReadRerollCoinPrice(pixels));
        Fill(60, 172, 8, 2);
        Fill(60, 184, 9, 2);
        if (gold == 0) { Fill(59, 174, 2, 10); Fill(67, 174, 2, 10); }
        else { Fill(66, 174, 2, 5); Fill(63, 178, 2, 4); Fill(61, 182, 2, 2); }
        Assert.Equal(gold, TftShopReviewer.ReadRerollCoinPrice(pixels));
        Fill(42, 174, 10, 9, 0);
        Assert.Null(TftShopReviewer.ReadRerollCoinPrice(pixels));
    }

    [Fact]
    public void ThirdCopyUsesPurchaseTimeAndStaysAnEstimate()
    {
        var frames = Enumerable.Range(1,3).Select(i => new TftShopReviewer.ObservedShopFrame(
            i, 20, 4, [new(1,"Ahri",1,true,PurchasedAt:i + .25)])).ToArray();
        var hit = Assert.Single(TftShopReviewer.BuildShopRounds(frames, []).SelectMany(r=>r.StarHits));
        Assert.Equal(3.25, hit.OffsetSeconds);
        Assert.Equal("shop", hit.Source);
    }

    private static readonly TftChampionInfo Ahri = new("TFT_Ahri", "Ahri", 1, "en_US");
    private static readonly TftChampionInfo Ekko = new("TFT_Ekko", "Ekko", 2, "en_US");

    [Fact]
    public void WindowIsBoundedByTheLatestTriggerAndStopsBeforeTheNextAction()
    {
        var window = TftShopReviewer.PlanRecoveryWindow(2.50, 10, [1.6, 2.13, 2.78]);
        Assert.NotNull(window);
        Assert.Equal(2.26, window.Value.Start, 6);
        Assert.Equal(2.66, window.Value.End, 6);
    }

    [Theory]
    [InlineData(2.46, 2.90, 10)] // Too soon after a rapid reroll.
    [InlineData(2.00, 2.53, 10)] // Next action makes baseline alignment ambiguous.
    [InlineData(2.33, 4.00, 2.55)] // Too little footage before the saved clip ends.
    [InlineData(0.00, 5.00, 10)] // No recent action or stage marker.
    public void AmbiguousOrTooShortWindowsAreSkipped(double trigger, double next, double duration)
    {
        Assert.Null(TftShopReviewer.PlanRecoveryWindow(2.50, duration, [trigger, next]));
    }

    [Fact]
    public void WindowDoesNotOverlapAnotherAcceptedSnapshot()
    {
        var window = TftShopReviewer.PlanRecoveryWindow(2.50, 10, [2.0], 2.00, 3.00);
        Assert.NotNull(window);
        Assert.InRange(window.Value.Start, 2.25, 2.5);
        Assert.Equal(2.75, window.Value.End, 6);
    }

    [Fact]
    public void DeepPassSamplesOnlyClearLabelColoursAndKeepsGreyUnknown()
    {
        var start = TftShopReviewer.CreateShopRecoveryStartInfo("video.mp4", "ffmpeg.exe", new(2, 2.5), deep: true);
        Assert.Contains("rgb24", start.ArgumentList);
        var rgb = new byte[1260 * 208 * 3];
        Assert.Null(TftShopReviewer.LabelTier(rgb, 0));
        foreach (var (r, g, b, tier) in new[] { (12,75,44,2), (20,60,110,3), (94,12,100,4), (157,89,8,5) })
        {
            for (var y = 170; y < 190; y++)
            for (var x = 328; x < 378; x++)
            {
                var index = (y * 1260 + x) * 3;
                rgb[index] = (byte)r;
                rgb[index + 1] = (byte)g;
                rgb[index + 2] = (byte)b;
            }
            Assert.Equal(tier, TftShopReviewer.LabelTier(rgb, 0));
            Assert.Null(TftShopReviewer.LabelTier(rgb, 1));
        }
    }

    [Fact]
    public void CropDecoderUsesFileArgumentAndSourceFramesWithoutFpsConversion()
    {
        var start = TftShopReviewer.CreateShopRecoveryStartInfo(
            @"C:\tmp\video with spaces.mp4", "ffmpeg.exe", new(2.25, 2.75));
        Assert.Equal(@"C:\tmp\video with spaces.mp4", start.ArgumentList[start.ArgumentList.IndexOf("-i") + 1]);
        Assert.Equal("passthrough", start.ArgumentList[start.ArgumentList.IndexOf("-fps_mode") + 1]);
        var filter = start.ArgumentList[start.ArgumentList.IndexOf("-vf") + 1];
        Assert.Contains("trim=duration=0.500000", filter);
        Assert.Contains("select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.100000)'", filter);
        Assert.DoesNotContain("fps=", filter);
        Assert.Equal("pipe:1", start.ArgumentList.Last());
    }

    [Fact]
    public void TwoIndependentExactReadsRecoverOnlyTheMissingDisplaySlot()
    {
        var evidence = new TftShopReviewer.RecoverySlotEvidence();
        TftChampionInfo[] catalog = [Ahri, Ekko];
        Assert.Null(TftShopReviewer.MatchRecoveryChampion("Ekk", catalog)); // No fuzzy fallback.
        Assert.Null(TftShopReviewer.MatchRecoveryChampion("Ekko 1", catalog)); // Conflicting cost.
        Assert.Null(TftShopReviewer.MatchRecoveryChampion("Ekko", [Ekko, Ekko with { Id = "different" }]));
        evidence.Observe(0, TftShopReviewer.MatchRecoveryChampion("Ekko 2", catalog));
        evidence.Observe(0, Ekko); // Same source frame must not corroborate itself.
        Assert.Null(evidence.ToSlot(3));
        evidence.Observe(1, null);
        Assert.Null(evidence.ToSlot(3));
        evidence.Observe(2, TftShopReviewer.MatchRecoveryChampion("Ekko", catalog));

        var filled = Assert.IsType<TftShopReviewer.ObservedSlot>(evidence.ToSlot(3));
        Assert.Equal(3, filled.Slot);
        Assert.Equal("Ekko", filled.Name);
        Assert.False(filled.Purchased);
        Assert.True(filled.SameShopOcrConfirmed);
        Assert.Equal(Ekko.Id, filled.ExactChampionId);
        Assert.Null(filled.VerifiedBuyClick);
        evidence.Observe(3, Ahri);
        Assert.Null(evidence.ToSlot(3)); // Exact disagreement invalidates the slot.
    }

    [Fact]
    public void VisualCutEndsMatchingRunEvenIfTheOriginalShopReappears()
    {
        var run = new TftShopReviewer.RecoveryShopRun();
        var evidence = new TftShopReviewer.RecoverySlotEvidence();
        Assert.False(run.Accept(false)); // Wait for shop to stabilize.
        Assert.True(run.Accept(true));
        evidence.Observe(1, Ekko);
        Assert.False(run.Accept(false)); // Cut, overlay, purchase, or other visual change.
        Assert.True(run.Ended);
        Assert.False(run.Accept(true)); // Can't use a post-cut identical-looking frame.
        Assert.Null(evidence.ToSlot(3));
    }

    [Fact]
    public void EvenOneChangedSlotRejectsPortraitAnchor()
    {
        // Synthetic crop at 1920x1080 layout: five gradient portraits and dark dividers.
        const int width = 1260;
        var crop = new byte[width * 208];
        var signatures = Enumerable.Range(0, 5).Select(_ => new byte[16 * 8]).ToArray();
        for (var slot = 0; slot < 5; slot++)
        {
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 16; x++)
            {
                var p = (byte)(60 + (x % 2) * 100);
                var px = 232 + slot * 202 + (int)((x + 0.5) * (180.0 / 16));
                var py = 58 + (int)((y + 0.5) * (96.0 / 8));
                crop[py * width + px] = p;
                signatures[slot][y * 16 + x] = p;
            }
        }
        Assert.True(TftShopReviewer.MatchesRecoverySnapshot(crop, [true, true, true, true, true], signatures));
        // Shift the last card pattern; the other four still look exactly the same.
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 16; x++)
        {
            var px = 232 + 4 * 202 + (int)((x + 0.5) * (180.0 / 16));
            var py = 58 + (int)((y + 0.5) * (96.0 / 8));
            crop[py * width + px] = (byte)(160 - (x % 2) * 100);
        }
        Assert.False(TftShopReviewer.MatchesRecoverySnapshot(crop, [true, true, true, true, true], signatures));
    }

    [Fact]
    public void DisplayRecoveryDoesNotChangeStarsSpentGoldRollCountsOrSnapshotCounts()
    {
        var baseline = new TftShopReviewer.ObservedShopFrame[]
        {
            new(1, 20, 6, [new(1, "Ahri", 1, true, PurchasedAt: 1.2)], XpCur: 4, XpMax: 36),
            new(1.5, 19, 6, [], XpCur: 4, XpMax: 36, IsXpOnlyUpdate: true),
            new(2.0, 17, 6, [new(1, "Kennen", 2, false)], XpCur: 4, XpMax: 36),
            new(2.5, 13, 6, [], XpCur: 8, XpMax: 36, IsXpOnlyUpdate: true),
            new(3.0, 13, 6, [new(1, "Neeko", 2, false)], XpCur: 8, XpMax: 36)
        };
        var hints = new TftShopActionHint[]
        {
            new(1.65, DateTimeOffset.UnixEpoch, "reroll", "click"),
            new(2.3, DateTimeOffset.UnixEpoch, "buy_xp", "click"),
            new(2.7, DateTimeOffset.UnixEpoch, "reroll", "key")
        };
        var withRecovery = baseline.ToArray();
        withRecovery[2] = baseline[2] with
        {
            RecoveredDisplaySlots =
            [
                new(1, "Don't replace baseline", 2, false),
                new(3, "Ekko", 2, false, "ekko.webp"),
                new(3, "Don't duplicate a slot", 2, false),
                new(4, "Don't infer purchases", 2, true)
            ]
        };
        var before = Assert.Single(TftShopReviewer.BuildShopRounds(baseline, [], shopActionHints: hints));
        var after = Assert.Single(TftShopReviewer.BuildShopRounds(withRecovery, [], shopActionHints: hints));
        Assert.Equal(2, before.RollCount);
        Assert.Equal(2, before.RollGoldSpent);
        Assert.Equal(1, before.XpBuyCount);
        Assert.Equal(7, before.TotalGoldSpent);
        Assert.Equal(before.RollCount, after.RollCount);
        Assert.Equal(before.RollGoldSpent, after.RollGoldSpent);
        Assert.Equal(before.XpBuyCount, after.XpBuyCount);
        Assert.Equal(before.XpGoldSpent, after.XpGoldSpent);
        Assert.Equal(before.TotalGoldSpent, after.TotalGoldSpent);
        Assert.Equal(before.StarHits, after.StarHits);
        Assert.Equal(before.Snapshots.Count, after.Snapshots.Count);
        Assert.Equal(before.Snapshots.Select(s => s.IsFreeRoll), after.Snapshots.Select(s => s.IsFreeRoll));
        Assert.Equal(new[] { "Kennen", "Ekko" }, after.Snapshots[1].Cards.Select(s => s.Name));
    }
}
