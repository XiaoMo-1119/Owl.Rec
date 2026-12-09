using OwlRec.Core.Models;
using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftRecordingModeTests
{
    [Theory]
    [InlineData("tft")]
    [InlineData("TFT")]
    [InlineData("auto_tft")]
    [InlineData("riot_teamfight_tactics")]
    public void UnsupportedTftRequestKeepsExistingLegalMode(string gameId)
    {
        Assert.False(GameProfile.SupportsFullGameRecording(gameId));
        Assert.Equal(RecordingMode.ManualOnly,
            GameProfile.ResolveSupportedRecordingMode(gameId, RecordingMode.FullGame, RecordingMode.ManualOnly));
        Assert.Equal(RecordingMode.Disabled,
            GameProfile.ResolveSupportedRecordingMode(gameId, RecordingMode.FullGame, RecordingMode.Disabled));
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights,
            GameProfile.ResolveSupportedRecordingMode(gameId, RecordingMode.FullGame, RecordingMode.FullGame));
        Assert.Equal(RecordingMode.FullMatch,
            GameProfile.ResolveSupportedRecordingMode(gameId, RecordingMode.FullMatch));
    }

    [Fact]
    public void NormalizationConvertsLegacyFullGameOnlyForTftWithoutChangingOtherProfiles()
    {
        var settings = new AppSettings
        {
            GameProfiles = [
                new GameProfile { GameId = "auto_tft", RecordingMode = RecordingMode.FullGame, ModeConfirmed = true },
                new GameProfile { GameId = "lol", RecordingMode = RecordingMode.FullGame, ModeConfirmed = true },
                new GameProfile { GameId = "generic", RecordingMode = RecordingMode.FullGame, ModeConfirmed = true }
            ]
        };

        settings.Normalize();

        var tft = Assert.Single(settings.GameProfiles, p => p.GameId == "tft");
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, tft.RecordingMode);
        Assert.True(tft.ModeConfirmed);
        Assert.Equal(RecordingMode.FullGame, settings.GameProfiles.Single(p => p.GameId == "lol").RecordingMode);
        Assert.Equal(RecordingMode.FullGame, settings.GameProfiles.Single(p => p.GameId == "generic").RecordingMode);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(tft));
        Assert.Equal(RecordingMode.FullGame, OwlRecOrchestrator.ResolveGameLaunchMode(settings.GameProfiles.Single(p => p.GameId == "lol")));
    }
}
