using OwlRec.Core.Games;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftTraitSamplingTests
{
    [Theory]
    [InlineData(2, "1")]
    [InlineData(7, "1")]
    [InlineData(8, "2")]
    [InlineData(32, "2")]
    public void PostgameOnlyDecoderIsBoundedToTwoThreadsOnLargerMachines(int available, string expected) =>
        Assert.Equal(expected, TftPostgameDecodePolicy.ForProcessorCount(available));

    [Fact]
    public void SparsePipeRetainsOriginalFinalWindowCadenceAndCap()
    {
        Assert.Equal(new[] { 0, 12, 24, 36, 48, 51, 54, 57, 60, 63, 66, 69, 72 },
            TftTraitsReviewer.FinalSampleFrameIndexes(5.36, 78.9));
        Assert.Equal(new[] { 0, 3, 6 }, TftTraitsReviewer.FinalSampleFrameIndexes(0, 7.26));
        Assert.Equal(new[] { 0, 9, 12, 15, 18, 21, 24, 27, 30 },
            TftTraitsReviewer.FinalSampleFrameIndexes(.22, 32.9));
        Assert.Equal(Enumerable.Range(0, 13).Select(i => i * 12), TftTraitsReviewer.FinalSampleFrameIndexes(0, 1000));
        Assert.Empty(TftTraitsReviewer.FinalSampleFrameIndexes(4, 5));
        Assert.Empty(TftTraitsReviewer.FinalSampleFrameIndexes(double.NaN, 10));
        Assert.Empty(TftTraitsReviewer.FinalSampleFrameIndexes(0, double.PositiveInfinity));
    }
}
