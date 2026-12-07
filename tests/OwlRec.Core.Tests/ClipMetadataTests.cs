using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ClipMetadataTests
{
    [Fact]
    public void LeagueMatchStatsCanBeUpdatedWithoutChangingRecordedTiming()
    {
        var start = DateTimeOffset.Parse("2026-12-08T01:30:00+08:00");
        var clip = new ClipMetadata
        {
            RecordingMode = RecordingMode.ManualOnly,
            RecordedAtUtc = start.AddSeconds(40),
            MatchStartedAtUtc = start,
            RecordingStartGameSeconds = 40,
            GameSessionId = "session"
        };
        var stats = new ClipMetadata { ChampionName = "Jinx", ChampionId = "Jinx", Kills = 1, Deaths = 0, Assists = 1 };

        clip.ApplyLeagueMatchStats(stats);
        clip.ApplyLeagueMatchStats(new ClipMetadata { Kills = 5, Deaths = 2, Assists = 8, Result = "Win" });

        Assert.Equal("Jinx", clip.ChampionId);
        Assert.Equal("Jinx", clip.ChampionName);
        Assert.Equal(5, clip.Kills);
        Assert.Equal(2, clip.Deaths);
        Assert.Equal(8, clip.Assists);
        Assert.Equal("Win", clip.Result);
        Assert.Equal(RecordingMode.ManualOnly, clip.RecordingMode);
        Assert.Equal(start.AddSeconds(40), clip.RecordedAtUtc);
        Assert.Equal(40, clip.RecordingStartGameSeconds);
        Assert.Equal("session", clip.GameSessionId);
    }

    [Fact]
    public void TrimmedChaptersFollowTheExportedVideo()
    {
        var recordedAt = DateTimeOffset.Parse("2026-12-08T01:30:00+08:00");
        var source = new ClipMetadata
        {
            MatchDurationSeconds = 600,
            RecordingStartGameSeconds = 180,
            RecordedAtUtc = recordedAt,
            Chapters =
            [
                new HighlightChapter("1", "First", 0, 40, 180, 220, recordedAt),
                new HighlightChapter("2", "Second", 40, 80, 200, 240, recordedAt.AddSeconds(20)),
                new HighlightChapter("3", "Third", 80, 120, 360, 400)
            ]
        };

        var trimmed = source.ForVideoRange(25, 55);

        Assert.True(trimmed.HasRebasedChapters);
        Assert.False(source.HasRebasedChapters);
        Assert.Equal(600, trimmed.MatchDurationSeconds);
        Assert.Equal(205, trimmed.RecordingStartGameSeconds);
        Assert.Equal(recordedAt.AddSeconds(25), trimmed.RecordedAtUtc);
        Assert.Equal(180, source.RecordingStartGameSeconds);
        Assert.Collection(trimmed.Chapters,
            chapter => Assert.Equal(new HighlightChapter("1", "First", 0, 15, 205, 220, recordedAt.AddSeconds(25)), chapter),
            chapter => Assert.Equal(new HighlightChapter("2", "Second", 15, 30, 200, 215, recordedAt.AddSeconds(20)), chapter));
        Assert.Equal(3, source.Chapters.Count);
    }
}
