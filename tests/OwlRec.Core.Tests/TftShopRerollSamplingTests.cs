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
                new(1, basis, "shop_slot_1", "click"), new(.1, basis, "reroll", "unverified")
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
    public void XpKeyAndButtonAddFramesOnBothSidesWithoutConfirmingRerolls()
    {
        var basis = DateTimeOffset.UnixEpoch;
        var clip = new ClipRecord { DurationSeconds = 8, Metadata = new ClipMetadata
        {
            TftShopActionHints =
            [
                new(2.55, basis, "buy_xp", "key"),
                new(5.25, basis.AddSeconds(3), "buy_xp", "click"),
                new(7.0, basis.AddSeconds(4), "buy_xp", "unverified")
            ]
        }};
        var sampling = new TftShopReviewer.ShopRerollSampling(clip);
        Assert.True(sampling.HasFocusedWindows);
        var frames = Enumerable.Range(0, 40).Select(_ => sampling.Next()).ToArray();
        Assert.Contains(frames, x => x.Offset == 2.4);
        Assert.Contains(frames, x => x.Offset == 2.7);
        Assert.Contains(frames, x => x.Offset == 5.2);
        Assert.Contains(frames, x => x.Offset == 5.4);
        Assert.DoesNotContain(frames, x => x.Offset == 7.1);
        Assert.DoesNotContain(frames, x => x.Focused || x.CrossedInput);
    }

    [Fact]
    public void NativeFrameRateDInputsGetBoundedTwentyFpsWithoutDensifyingIdleOrXpVideo()
    {
        var clip = new ClipRecord { DurationSeconds = 10, Metadata = new ClipMetadata
        {
            Fps = 60, TftShopActionHints =
            [
                new(2.5, DateTimeOffset.UnixEpoch, "reroll", "key"),
                new(6.55, DateTimeOffset.UnixEpoch.AddSeconds(4), "buy_xp", "click")
            ]
        }};
        var sampling = new TftShopReviewer.ShopRerollSampling(clip);
        Assert.Equal("fps=20:start_time=0,select='not(mod(n,10))+not(mod(n,2))*(between(n,42,66)+between(n,122,146))+between(n,45,60)'", sampling.Filter);
        var frames = Enumerable.Range(0, 80).Select(_ => sampling.Next()).ToArray();
        Assert.Contains(frames, f => f is (2.25, true, false));
        Assert.Contains(frames, f => f is (2.5, true, true));
        Assert.Contains(frames, f => f is (2.55, true, false));
        Assert.DoesNotContain(frames, f => f.Offset == 3.05 || f.Offset == 6.55);
        Assert.Contains(frames, f => f is (6.6, false, false));
        Assert.DoesNotContain(frames, f => f.Offset > 3.5 && f.Offset < 6 && f.Offset % .5 != 0);
    }

    [Fact]
    public void RetryOnlyDensifiesNativeRerollWindowsAndRespectsDecodeBudget()
    {
        var clip = new ClipRecord { DurationSeconds = 10, Metadata = new ClipMetadata
        {
            Fps = 30, TftShopActionHints = [new(2.5, DateTimeOffset.UnixEpoch, "reroll", "key")]
        }};
        var retry = new TftShopReviewer.ShopRerollSampling(clip, 1, 4, retry: true);
        Assert.StartsWith("fps=30:", retry.Filter);
        var frames = Enumerable.Range(0, 40).Select(_ => retry.Next()).ToArray();
        Assert.Contains(frames, f => f.Offset == 76d / 30 && f.Focused);
        Assert.DoesNotContain(frames, f => f.Offset > 1 && f.Offset < 1.5);
        var windows = TftShopReviewer.RetryWindows(Enumerable.Range(1, 80).Select(i => i * 4d).ToArray(), [], 330).ToArray();
        Assert.NotEmpty(windows);
        Assert.True(windows.Sum(w => w.End - w.Start) <= 30);
    }

    [Fact]
    public void RetryRejectsDuplicateShopsAndPartialOrOverlappingEvidence()
    {
        var original = new TftShopLuckAnalyzer.Draw(1, 1.3, "2-1", 0, 5, 2, ["A","B","C","D","E"], "video");
        var next = original with { Input = 1.6, Seen = 1.9 };
        Assert.Empty(TftShopReviewer.RetryWindows([1,1.1], [original], 10));
        Assert.False(TftShopReviewer.AcceptRetry(next, [original]));
        Assert.False(TftShopReviewer.AcceptRetry(next with { Slots = ["F","G","C","D",null] }, [original]));
        next = next with { Slots = ["F","G","C","D","E"] };
        Assert.False(TftShopReviewer.AcceptRetry(next with { Input = 1.28 }, [original]));
        Assert.True(TftShopReviewer.AcceptRetry(next, [original]));
    }

    [Fact]
    public void RepeatedSourceFrameCannotProveASecondNativeBurstPicture()
    {
        var initial = new byte[640];
        var next = (byte[])initial.Clone();
        Assert.Equal(TftShopReviewer.ShopRerollSampling.BurstFrameFingerprint(initial),
            TftShopReviewer.ShopRerollSampling.BurstFrameFingerprint(next));
        next[208] = 127;
        Assert.NotEqual(TftShopReviewer.ShopRerollSampling.BurstFrameFingerprint(initial),
            TftShopReviewer.ShopRerollSampling.BurstFrameFingerprint(next));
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
