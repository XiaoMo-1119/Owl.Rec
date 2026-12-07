using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class ClipSelectionTests
{
    [Fact]
    public void OverlapRetainsEventsFromSkippedFramesAndRebasesOnlySelectedChapters()
    {
        var source = new ClipRecord
        {
            Metadata = new ClipMetadata
            {
                MatchDurationSeconds = 30,
                Chapters = [
                    new("first", "A", 0, 10, 0, 10),
                    new("second", "B", 10, 20, 5, 15),
                    new("third", "C", 20, 30, 20, 30)
                ]
            },
            Events = [
                new("e1", "s", TimelineEventType.Kill, "outside", 1, DateTimeOffset.UtcNow, 1),
                new("e2", "s", TimelineEventType.Assist, "overlap", 12, DateTimeOffset.UtcNow, 7),
                new("e3", "s", TimelineEventType.Death, "legacy", 13, DateTimeOffset.UtcNow),
                new("e4", "s", TimelineEventType.Victory, "win", 30, DateTimeOffset.UtcNow, 30.1)
            ]
        };
        var result = new ClipRecord();
        ClipSelection.Rebase(source, result, [
            new VideoRange(3, 10, 3, 10, "first"),
            new VideoRange(15, 20, 10, 15, "first"),
            new VideoRange(25, 30, 25, 30, "third")
        ]);
        Assert.Equal(3, source.Metadata.Chapters.Count);
        Assert.Equal(2, result.Metadata!.Chapters.Count);
        Assert.Equal("A · B", result.Metadata.Chapters[0].Label);
        Assert.Equal(12, result.Metadata.Chapters[0].EndSeconds);
        Assert.Equal(12, result.Metadata.Chapters[1].StartSeconds);
        Assert.Equal(17, result.Metadata.Chapters[1].EndSeconds);
        Assert.Equal(new double[] { 4, 5, 17 }, result.Events.Select(e => e.OffsetSeconds));
        Assert.All(result.Events, ev => Assert.Equal(result.Id, ev.ClipId));
    }

    [Fact]
    public void InvalidSelectionsCannotFallBackToEntireFile()
    {
        Assert.Throws<ArgumentException>(() => ClipSelection.Validate([]));
        Assert.Throws<ArgumentException>(() => ClipSelection.Validate([new VideoRange(1, 1)]));
        Assert.Throws<ArgumentException>(() => ClipSelection.Validate([new VideoRange(-1, 12)]));
        Assert.Throws<ArgumentException>(() => ClipSelection.Validate([new VideoRange(0, double.NaN)]));
    }
}
