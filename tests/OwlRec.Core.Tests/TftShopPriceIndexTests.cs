using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopPriceIndexTests
{
    [Fact]
    public void DuplicateHintsAndUnknownPurchasesKeepBlockingPriceEvidence()
    {
        var first = Frame(2, 10, true);
        var second = Frame(2, 20, true, Slot(true));
        var index = new TftShopLuckAnalyzer.PriceEvidenceIndex([first, second], [Hint(2), Hint(2)]);
        Assert.Same(second, index.LastFreshHud(2, 2.5));
        Assert.Null(index.LastFreshHud(0, 2));
        Assert.False(index.HasExactlyOneHint(2, 2));
        Assert.True(index.HasPurchase(50, 51));

        var ordered = new TftShopLuckAnalyzer.PriceEvidenceIndex([Frame(4, 20, true, Slot(true, 3))], [Hint(3)]);
        Assert.True(ordered.HasExactlyOneHint(3, 3));
        Assert.True(ordered.HasPurchase(3, 3));
        Assert.False(ordered.HasPurchase(3.001, 10));
        Assert.False(ordered.HasExactlyOneHint(0, 2.999));

        var unsorted = new TftShopLuckAnalyzer.PriceEvidenceIndex([first, Frame(1, 3, true)], []);
        Assert.Equal(3, unsorted.LastFreshHud(0, 3)?.Gold); // Input order, not greatest timestamp.
    }

    [Fact]
    public void IndexedQueriesMatchOriginalScansAcrossSeededEvidence()
    {
        var r = new Random(294078);
        for (var run = 0; run < 240; run++)
        {
            var frames = Enumerable.Range(0, r.Next(15, 90)).Select(_ => Frame(
                Offset(),
                r.Next(4) == 0 ? null : r.Next(1, 100),
                r.Next(4) != 0,
                Slot(r.Next(4) == 0, Offset()),
                Slot(r.Next(10) == 0, r.Next(15) == 0 ? null : Offset()))).ToArray();
            if ((run & 1) == 0) frames = frames.OrderBy(frame => frame.OffsetSeconds).ToArray();
            var hints = Enumerable.Range(0, r.Next(50)).Select(_ => Hint(Offset())).ToArray();
            var index = new TftShopLuckAnalyzer.PriceEvidenceIndex(frames, hints);
            for (var q = 0; q < 28; q++)
            {
                var start = Offset();
                var end = Offset();
                if ((q & 1) == 0 && start > end) (start, end) = (end, start);
                Assert.Same(frames.LastOrDefault(frame => frame.OffsetSeconds >= start &&
                    frame.OffsetSeconds < end && frame.GoldIsFresh && frame.Gold.HasValue),
                    index.LastFreshHud(start, end));
                Assert.Equal(hints.Count(hint => double.IsFinite(hint.OffsetSeconds) &&
                    hint.OffsetSeconds >= start && hint.OffsetSeconds <= end) == 1,
                    index.HasExactlyOneHint(start, end));
                Assert.Equal(frames.SelectMany(frame => frame.Slots).Any(slot => slot.Purchased &&
                    (slot.PurchasedAt is double time ? time >= start && time <= end : true)),
                    index.HasPurchase(start, end));
            }
        }

        double Offset() => r.Next(20) switch
        {
            0 => double.NaN,
            1 => double.PositiveInfinity,
            2 => double.NegativeInfinity,
            _ => r.Next(30) * .5
        };
    }

    private static TftShopReviewer.ObservedShopFrame Frame(double at, int? gold, bool fresh,
        params TftShopReviewer.ObservedSlot[] slots) => new(at, gold, 8, slots, GoldIsFresh: fresh);

    private static TftShopReviewer.ObservedSlot Slot(bool purchased, double? at = null) =>
        new(1, "Ahri", 4, purchased, PurchasedAt: at);

    private static TftShopActionHint Hint(double at) => new(at, DateTimeOffset.UnixEpoch, "reroll", "key");
}
