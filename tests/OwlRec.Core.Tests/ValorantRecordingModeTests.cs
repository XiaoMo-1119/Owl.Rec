using OwlRec.Core.Models;
using OwlRec.Core.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ValorantRecordingModeTests
{
    [Theory]
    [InlineData("riot_valorant", RecordingMode.ReplayBufferAndHighlights, RecordingMode.FullMatch)]
    [InlineData("RIOT_VALORANT", RecordingMode.FullMatch, RecordingMode.FullMatch)]
    [InlineData("auto_valorant", RecordingMode.ReplayBufferAndHighlights, RecordingMode.FullMatch)]
    [InlineData("riot_valorant", RecordingMode.FullGame, RecordingMode.FullGame)]
    [InlineData("riot_valorant", RecordingMode.ManualOnly, RecordingMode.ManualOnly)]
    [InlineData("riot_valorant", RecordingMode.Disabled, RecordingMode.Disabled)]
    public void NormalizationMigratesOnlyValorantHighlights(string gameId, RecordingMode prior, RecordingMode expected)
    {
        var settings = new AppSettings
        {
            GameProfiles = [
                new GameProfile { GameId = gameId, RecordingMode = prior, ModeConfirmed = true },
                new GameProfile { GameId = "lol", RecordingMode = RecordingMode.ReplayBufferAndHighlights, ModeConfirmed = true }
            ]
        };

        settings.Normalize();

        var valorant = Assert.Single(settings.GameProfiles, p =>
            string.Equals(p.GameId, "riot_valorant", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expected, valorant.RecordingMode);
        Assert.True(valorant.ModeConfirmed);
        Assert.True(GameProfile.SupportsMatchBoundaries(valorant));
        Assert.True(GameProfile.SupportsAutoEvents(valorant));
        Assert.False(GameProfile.SupportsHighlightsRecording(valorant.GameId));
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, settings.GameProfiles.Single(p => p.GameId == "lol").RecordingMode);
        if (expected == RecordingMode.FullMatch)
            Assert.Equal(RecordingMode.ReplayBufferAndHighlights, OwlRecOrchestrator.ResolveGameLaunchMode(valorant));
    }
}