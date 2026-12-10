using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopRerollSamplingTests
{
    [Fact]
    public void OnlyVerifiedInputSourcesDensifyAndTheIntegerClockMarksEachInput()
    {
        var basis = DateTimeOffset.UnixEpoch;
        var clip = new ClipRecord { DurationSeconds = 5, Metadata = new ClipMetadata
        {
            TftShopActionHints =
            [
                new(2.55, basis, "reroll", "key"), new(2.55, basis, "reroll", "key"),
                new(3.01, basis.AddSeconds(1), "reroll", "click"),
                new(1, basis, "buy_xp", "click"), new(.1, basis, "reroll", "unverified")
            ]
        }};
        var sampling = new TftShopReviewer.ShopRerollSampling(clip);
        Assert.Equal("fps=10:start_time=0,select='not(mod(n,5))+between(n,21,38)'", sampling.Filter);
        var frames = Enumerable.Range(0,25).Select(_=>sampling.Next()).ToArray();
        Assert.Equal(new[] {0d,.5,1d,1.5,2d},frames.Take(5).Select(f=>f.Offset));
        Assert.Equal(new[] {2.6,3.1},frames.Where(f=>f.CrossedInput).Select(f=>f.Offset));
        Assert.Equal(18,frames.Count(f=>f.Focused));
        Assert.Equal(new[] {4d,4.5},frames.Skip(23).Select(f=>f.Offset));
    }

    [Fact]
    public void RebasedOrAbsentHintsKeepTheOriginalTwoFramePerSecondScan()
    {
        var clip = new ClipRecord { DurationSeconds = 5, Metadata = new ClipMetadata
        {
            HasRebasedChapters = true,
            TftShopActionHints = [new(1.5, DateTimeOffset.UnixEpoch, "reroll", "key")]
        }};
        var sampling = new TftShopReviewer.ShopRerollSampling(clip);
        Assert.Equal("fps=2", sampling.Filter);
        Assert.Equal((0d,false,false), sampling.Next());
        Assert.Equal((.5d,false,false), sampling.Next());
    }
}