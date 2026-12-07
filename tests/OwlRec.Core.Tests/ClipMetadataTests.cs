using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ClipMetadataTests
{
    [Fact]
    public void TrimmedChaptersFollowTheExportedVideo()
    {
        var source = new ClipMetadata
        {
            MatchDurationSeconds = 600,
            RecordingStartGameSeconds = 180,
            Chapters =
            [
                new HighlightChapter("1", "First", 0, 40, 180, 220),
                new HighlightChapter("2", "Second", 40, 80, 200, 240),
                new HighlightChapter("3", "Third", 80, 120, 360, 400)
            ]
        };

        var trimmed = source.ForVideoRange(25, 55);

        Assert.True(trimmed.HasRebasedChapters);
        Assert.False(source.HasRebasedChapters);
        Assert.Equal(600, trimmed.MatchDurationSeconds);
        Assert.Equal(205, trimmed.RecordingStartGameSeconds);
        Assert.Equal(180, source.RecordingStartGameSeconds);
        Assert.Collection(trimmed.Chapters,
            chapter => Assert.Equal(new HighlightChapter("1", "First", 0, 15, 205, 220), chapter),
            chapter => Assert.Equal(new HighlightChapter("2", "Second", 15, 30, 200, 215), chapter));
        Assert.Equal(3, source.Chapters.Count);
    }
}
