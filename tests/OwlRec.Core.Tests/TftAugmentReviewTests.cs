using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftAugmentReviewTests
{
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
}
