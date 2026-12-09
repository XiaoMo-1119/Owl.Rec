using OwlRec.Core.Models;
using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class StrictFullMatchRecordingTests
{
    [Theory]
    [InlineData("lol")]
    [InlineData("tft")]
    [InlineData("darktide")]
    [InlineData("riot_valorant")]
    [InlineData("riot_lor")]
    [InlineData("cs2")]
    [InlineData("overwatch2")]
    public void ConfirmedMatchGamesRemainBuffered(string gameId)
    {
        var p = new GameProfile { GameId = gameId, RecordingMode = RecordingMode.FullMatch };
        Assert.True(GameProfile.SupportsMatchBoundaries(p));
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(p));
    }

    [Theory]
    [InlineData("apex_legends", "r5apex")]
    [InlineData("pubg", "TslGame")]
    [InlineData("r6_siege", "RainbowSix")]
    public void UnverifiedStartNeverSilentlyEnablesAutomaticFullGame(string gameId, string process)
    {
        var known = new GameProfile { GameId = gameId, RecordingMode = RecordingMode.FullMatch, ModeConfirmed = true };
        var custom = new GameProfile { GameId = "custom", ProcessNames = [process], RecordingMode = RecordingMode.FullMatch, ModeConfirmed = true };
        Assert.True(GameProfile.SupportsAutoEvents(known));
        Assert.True(GameProfile.SupportsAutoEvents(custom));
        Assert.False(GameProfile.SupportsMatchBoundaries(known));
        Assert.False(GameProfile.SupportsMatchBoundaries(custom));
        Assert.Equal(RecordingMode.ManualOnly, OwlRecOrchestrator.ResolveGameLaunchMode(known));
        var settings = new AppSettings { GameProfiles = [known, custom] };
        settings.Normalize();
        Assert.Contains(settings.GameProfiles, p => p.GameId == gameId && p.RecordingMode == RecordingMode.ManualOnly);
        Assert.DoesNotContain(settings.GameProfiles, p => p.GameId != "generic" && p.RecordingMode == RecordingMode.FullGame);
    }

    [Theory]
    [InlineData(RecordingMode.FullMatch, true, false)]
    [InlineData(RecordingMode.FullMatch, false, true)]
    [InlineData(RecordingMode.ReplayBufferAndHighlights, true, true)]
    [InlineData(RecordingMode.ManualOnly, true, true)]
    [InlineData(RecordingMode.FullGame, true, true)]
    public void OnlyMatchCaptureRejectsEstimatedEdges(RecordingMode mode, bool estimated, bool accepted) =>
        Assert.Equal(accepted, OwlRecOrchestrator.CanApplyMatchBoundary(mode, estimated));
}
