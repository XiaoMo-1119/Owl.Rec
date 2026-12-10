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
