using OwlRec.Core.Capture;
using Windows.Security.Authorization.AppCapabilityAccess;
using Xunit;

namespace OwlRec.Core.Tests;

public class WgcCapturePolicyTests
{
    [Theory]
    [InlineData(AppCapabilityAccessStatus.Allowed, true)]
    [InlineData(AppCapabilityAccessStatus.DeniedByUser, false)]
    [InlineData(AppCapabilityAccessStatus.DeniedBySystem, false)]
    [InlineData(AppCapabilityAccessStatus.NotDeclaredByApp, false)]
    public async Task ConsentMustBeGranted(AppCapabilityAccessStatus status, bool expected)
        => Assert.Equal(expected, await WgcWindowCapture.HasBorderlessAccessAsync(
            () => Task.FromResult(status), _ => { }, default));

    [Fact]
    public async Task MissingCapability_DoesNotPermitBorderedCapture()
        => Assert.False(await WgcWindowCapture.HasBorderlessAccessAsync(
            () => throw new UnauthorizedAccessException(), _ => { }, default));

    [Fact]
    public async Task CancelledRequest_DoesNotStartOrPrompt()
    {
        bool requested = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WgcWindowCapture.HasBorderlessAccessAsync(
            () => { requested = true; return Task.FromResult(AppCapabilityAccessStatus.Allowed); },
            _ => { }, new CancellationToken(true)));
        Assert.False(requested);
    }

    [Fact]
    public void ConfirmedBorderless_StartsAfterSettingAndReadback()
    {
        List<string> calls = [];
        Assert.True(WgcWindowCapture.TryStartBorderlessSession(
            () => calls.Add("set"), () => { calls.Add("read"); return false; },
            () => calls.Add("start"), _ => { }));
        Assert.Equal(new[] { "set", "read", "start" }, calls);
    }

    [Theory]
    [InlineData("setter")]
    [InlineData("getter")]
    [InlineData("ignored")]
    public void UnconfirmedBorderless_NeverStarts(string failure)
    {
        bool started = false;
        Assert.False(WgcWindowCapture.TryStartBorderlessSession(
            () => { if (failure == "setter") throw new UnauthorizedAccessException(); },
            () => failure == "getter" ? throw new InvalidOperationException() : failure == "ignored",
            () => started = true, _ => { }));
        Assert.False(started);
    }

    [Theory]
    [InlineData(30, 300)]
    [InlineData(60, 600)]
    [InlineData(75, 600)]
    [InlineData(90, 600)]
    [InlineData(120, 600)]
    [InlineData(144, 600)]
    [InlineData(165, 600)]
    [InlineData(240, 600)]
    public void TargetCadenceDoesNotAliasIncomingRefreshRates(int sourceFps, int expectedCaptures)
    {
        const int ticksPerSecond = 10_000_000;
        const long start = 8_000_000_000_000;
        double? next = null;
        var captures = 0;
        for (var index = 0; index < 10 * sourceFps; index++)
        {
            var timestamp = start + (long)Math.Round(index * (ticksPerSecond / (double)sourceFps));
            if (WgcWindowCapture.TryConsumeCaptureSlot(timestamp, ticksPerSecond / 60.0, ref next)) captures++;
        }
        Assert.Equal(expectedCaptures, captures);
    }

    [Fact]
    public void TargetCadenceToleratesEarlyAndLate60HzCallbacks()
    {
        const double period = 10_000_000 / 60.0;
        double? next = null;
        for (var index = 0; index < 600; index++)
        {
            var timestamp = (long)Math.Round(index * period) + (index % 2 == 0 ? 10_000 : -10_000);
            Assert.True(WgcWindowCapture.TryConsumeCaptureSlot(timestamp, period, ref next), $"Missed callback {index}");
        }
    }

    [Fact]
    public void TargetCadenceSkipsMissedSlotsWithoutCatchingUpInABurst()
    {
        const double period = 8000;
        double? next = null;
        Assert.True(WgcWindowCapture.TryConsumeCaptureSlot(0, period, ref next));
        Assert.False(WgcWindowCapture.TryConsumeCaptureSlot(2000, period, ref next));
        Assert.True(WgcWindowCapture.TryConsumeCaptureSlot(16 * 8000, period, ref next));
        Assert.Equal(17 * period, next);
        Assert.False(WgcWindowCapture.TryConsumeCaptureSlot(16 * 8000, period, ref next));
        Assert.False(WgcWindowCapture.TryConsumeCaptureSlot(16 * 8000 + 6000, period, ref next));
        Assert.True(WgcWindowCapture.TryConsumeCaptureSlot(16 * 8000 + 7500, period, ref next));
        Assert.Equal(18 * period, next);
    }

    [Fact]
    public void RepeatedOddSizedFrames_DoNotRecreatePoolUntilNativeSizeReallyChanges()
    {
        var pool = (width: 1280, height: 720);
        var recreates = 0;
        foreach (var frame in Enumerable.Repeat((1279, 719), 180).Append((1278, 718)).Append((0, 0)))
        {
            if (!WgcWindowCapture.NeedsFramePoolResize(pool.width, pool.height, frame.Item1, frame.Item2)) continue;
            pool = frame;
            recreates++;
        }
        Assert.Equal((1278, 718), pool);
        Assert.Equal(2, recreates);
    }
}
