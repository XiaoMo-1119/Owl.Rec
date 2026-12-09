using OwlRec.Core.Games;
using Xunit;
using Observation = OwlRec.Core.Games.TftTraitsReviewer.LeftBarTraitObservation;
using Evidence = OwlRec.Core.Games.TftTraitsReviewer.FinalRailEvidence;
using Band = OwlRec.Core.Games.TftTraitsReviewer.RailBand;

namespace OwlRec.Core.Tests;

public sealed class TftTraitTailConfirmationTests
{
    private static readonly Band[] Aligned = [new(42, 70), new(80, 108), new(118, 146), new(156, 184)];

    private static Observation Row(string id, int? count, bool weak = false, bool conflict = false) =>
        new(id, count, 1253.6, id, ExactNameConfirmed: true, CountConflicted: conflict, NeedsTemporalConfirmation: weak);

    private static Evidence MainFrame() => new(1253.615, [1, 2, 3], Aligned,
        [Row("Heartsteel", 3), Row("Prodigy", 2), Row("Choreographer", 3), Row("KDA", 4, weak: true),
            Row("Manager", 2, weak: true), Row("Composer", null)]);

    private static Evidence Adjacent() => new(1254.615, [4, 5, 6],
        [new(6, 34), new(44, 72), new(82, 110), new(120, 148), new(158, 186)],
        [Row("Heartsteel", 3), Row("Prodigy", 2), Row("Choreographer", 3), Row("KDA", 4), Row("Manager", 2),
            Row("Composer", 1), Row("Bodyguard", 2)]);

    [Fact]
    public void ExistingSparseOutputGridAddsAtMostOneDistinctNeighborBeforeTheClipEnd()
    {
        var samples = TftTraitsReviewer.FinalSampleFrameIndexes(1181.615, 1255.115);
        var next = TftTraitsReviewer.FinalRailConfirmationFrameIndex(samples, 1181.615, 1255.115);
        Assert.Equal(13, samples.Count);
        Assert.Equal(72, samples[^1]);
        Assert.Equal(73, next);
        Assert.DoesNotContain(next!.Value, samples);
        Assert.Equal(71, TftTraitsReviewer.FinalRailConfirmationFrameIndex(samples, 1181.615, 1254.615));
        Assert.Null(TftTraitsReviewer.FinalRailConfirmationFrameIndex([0, 1], 0, 2));
        Assert.Null(TftTraitsReviewer.FinalRailConfirmationFrameIndex([0], 0, 2));
    }

    [Fact]
    public void IndependentSameBoardConfirmsExistingWeakValuesWithoutImportingANewRowOrNumber()
    {
        var anchor = MainFrame();
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent());
        Assert.Equal(4, Assert.Single(anchor.Observations, o => o.ApiName == "KDA").Count);
        Assert.False(Assert.Single(anchor.Observations, o => o.ApiName == "KDA").NeedsTemporalConfirmation);
        Assert.False(Assert.Single(anchor.Observations, o => o.ApiName == "Manager").NeedsTemporalConfirmation);
        Assert.Null(Assert.Single(anchor.Observations, o => o.ApiName == "Composer").Count);
        Assert.DoesNotContain(anchor.Observations, o => o.ApiName == "Bodyguard");
    }

    [Fact]
    public void DuplicatePixelContentCannotProvideASecondFrameVote()
    {
        var anchor = MainFrame();
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with { PixelsHash = [1, 2, 3] });
        Assert.True(Assert.Single(anchor.Observations, o => o.ApiName == "KDA").NeedsTemporalConfirmation);
    }

    [Fact]
    public void AdjacentButDifferentChipLayoutOrDistantTimeCannotCorroborate()
    {
        var anchor = MainFrame();
        var shifted = Aligned.Select(b => new Band(b.Top + 16, b.Bottom + 16)).ToArray();
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with { Bands = shifted });
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with { Offset = 1256.1 });
        Assert.True(Assert.Single(anchor.Observations, o => o.ApiName == "KDA").NeedsTemporalConfirmation);
    }

    [Fact]
    public void TwoSharedRowsOrContradictoryCountsDoNotConfirmAnAmbiguousBoard()
    {
        var anchor = MainFrame();
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with { Observations = [Row("Heartsteel", 3), Row("KDA", 4)] });
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with
        {
            Observations = [Row("Heartsteel", 3), Row("Prodigy", 3), Row("KDA", 4), Row("Manager", 2)]
        });
        TftTraitsReviewer.CorroborateFinalRail(anchor, Adjacent() with
        {
            Observations = [Row("Heartsteel", 3), Row("Prodigy", 2), Row("Choreographer", null, conflict: true),
                Row("KDA", 4), Row("Manager", 2)]
        });
        Assert.True(Assert.Single(anchor.Observations, o => o.ApiName == "KDA").NeedsTemporalConfirmation);
        Assert.True(Assert.Single(anchor.Observations, o => o.ApiName == "Manager").NeedsTemporalConfirmation);
    }
}
