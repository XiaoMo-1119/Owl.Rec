using OwlRec.Core.Games;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopInlineRereadTests
{
    [Fact]
    public void DenseRereadUsesExistingFramesAndStopsBeforeTheNextBoundary()
    {
        Assert.Equal(10.19, TftShopReviewer.InlineRereadEnd(10, 30, [10.255], densePair: true), 8);
        Assert.Equal(10.3, TftShopReviewer.InlineRereadEnd(10, 30, [11.0], densePair: true), 8);
        Assert.Equal(10.05, TftShopReviewer.InlineRereadEnd(10, 10.05, [15.0], densePair: true), 8);
    }
    private static readonly TftChampionInfo Ekko = new("Ekko", "Ekko", 2, "en_US");
    private static readonly TftChampionInfo Mel = new("Mel", "Mel", 4, "en_US");

    [Theory]
    [InlineData(10, 5.50, 5.24)]
    [InlineData(10, 6.12, 5.86)]
    [InlineData(10, 8.00, 6.50)]
    [InlineData(6.20, 8.00, 6.20)]
    public void InlineVotesNeverCrossUpcomingActionChapterOrWindow(double duration, double boundary, double expected)
    {
        Assert.Equal(expected, TftShopReviewer.InlineRereadEnd(5, duration, [4.8, 5, boundary]), 5);
    }

    [Fact]
    public void IndependentExactLabelsCanFillASlotButDuplicateDecodedPixelsCannotVote()
    {
        const int width = 1260;
        var crop = new byte[width * 208];
        var original = TftShopReviewer.HashShopLabel(crop, 2);
        var evidence = new TftShopReviewer.InlineLabelEvidence(original);

        crop[1] = 200; // timer, another slot, etc. is not another OCR input
        Assert.False(evidence.TryStartRead(TftShopReviewer.HashShopLabel(crop, 2)));
        crop[160 * width + 650] = 80; // slot 3 label crop x=632..819
        var second = TftShopReviewer.HashShopLabel(crop, 2);
        Assert.True(evidence.TryStartRead(second));
        evidence.Observe(1, Ekko);
        Assert.False(evidence.TryStartRead(second)); // FFmpeg duplicated or identical label
        Assert.Null(evidence.ToSlot(3));

        crop[161 * width + 650] = 95;
        Assert.True(evidence.TryStartRead(TftShopReviewer.HashShopLabel(crop, 2)));
        evidence.Observe(2, Ekko);
        var card = Assert.IsType<TftShopReviewer.ObservedSlot>(evidence.ToSlot(3));
        Assert.Equal("Ekko", card.Name);
        Assert.False(card.Purchased);
        Assert.Equal("Ekko", card.ExactChampionId); // Exact offer, never a purchase or new shop.
        Assert.True(card.SameShopOcrConfirmed);

        crop[162 * width + 650] = 95;
        Assert.True(evidence.TryStartRead(TftShopReviewer.HashShopLabel(crop, 2)));
        evidence.Observe(3, Mel);
        Assert.True(evidence.HasConflict);
        Assert.Null(evidence.ToSlot(3));
    }

    [Fact]
    public void AWholeShopAnchorRejectsEvenOneDifferentPortraitOrPurchase()
    {
        byte[][] TestShop() => Enumerable.Range(0, 5).Select(_ => new byte[128]).ToArray();
        var anchor = TestShop();
        var candidate = TestShop();
        bool[] occupied = [true, true, true, true, true];
        Assert.True(TftShopReviewer.MatchesRereadAnchor(occupied, anchor, occupied, candidate));
        candidate[4].AsSpan().Fill(9);
        Assert.False(TftShopReviewer.MatchesRereadAnchor(occupied, anchor, occupied, candidate));
        candidate[4].AsSpan().Fill(0);
        Assert.False(TftShopReviewer.MatchesRereadAnchor(occupied, anchor,
            [true, true, true, false, true], candidate));
    }

    [Fact]
    public async Task InlineBatchCannotSpendMoreThanTheBoundedWindowsOrOcrCalls()
    {
        var budget = new TftShopReviewer.InlineOcrBudget(TimeSpan.FromHours(1));
        for (var i = 0; i < TftShopReviewer.MaxInlineRereadWindows; ++i) Assert.True(budget.TryStartWindow());
        Assert.False(budget.TryStartWindow());
        var calls = 0;
        for (var i = 0; i < TftShopReviewer.MaxInlineRereadOcrCalls + 10; ++i)
            await budget.ReadAsync(_ => { calls++; return Task.FromResult("Ekko"); }, CancellationToken.None);
        Assert.Equal(TftShopReviewer.MaxInlineRereadOcrCalls, calls);
    }

    [Fact]
    public async Task OptionalTimeLimitSkipsTheReadAndCallerCancellationStillPropagates()
    {
        var budget = new TftShopReviewer.InlineOcrBudget(TimeSpan.FromMilliseconds(30));
        static async Task<string> Block(CancellationToken token)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return "should not complete";
        }

        Assert.Null(await budget.ReadAsync(Block, CancellationToken.None));
        Assert.False(budget.HasTime);

        var callerBudget = new TftShopReviewer.InlineOcrBudget(TimeSpan.FromSeconds(20));
        using var caller = new CancellationTokenSource();
        var pending = callerBudget.ReadAsync(Block, caller.Token);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }
}
