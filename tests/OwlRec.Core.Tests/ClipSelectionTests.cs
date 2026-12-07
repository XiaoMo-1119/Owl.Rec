using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public class ClipSelectionTests
{
    [Fact]
    public void SessionSelectionRebasesEventsFromMixedFilesAndDiscardsGaps()
    {
        var start = new DateTimeOffset(2026, 12, 8, 2, 0, 0, TimeSpan.FromHours(8));
        var first = new ClipRecord
        {
            GameName = "Game",
            Metadata = new ClipMetadata { GameSessionId = "session", RecordedAtUtc = start },
            Events =
            [
                new("kill", "a", TimelineEventType.Kill, "Kill", 4, start.AddSeconds(4)),
                new("gap", "a", TimelineEventType.Death, "Gap", 8, start.AddSeconds(8))
            ]
        };
        var second = new ClipRecord
        {
            Metadata = new ClipMetadata
            {
                GameSessionId = "session",
                Chapters = [new("chapter", "Objective", 5, 10, 12, 17, start.AddSeconds(12))]
            },
            Events =
            [
                new("duplicate", "b", TimelineEventType.Kill, "Kill", 1, start.AddSeconds(4)),
                new("objective", "b", TimelineEventType.Objective, "Objective", 7, start.AddSeconds(14))
            ]
        };
        var output = new ClipRecord();
        ClipSelection.RebaseSession(first, output,
            [(first, new VideoRange(2, 6, 2, 6)), (second, new VideoRange(6, 9, 13, 16))],
            [first, second], null);
        Assert.Equal("Game · Kill+Objective", output.Title);
        Assert.Equal(new double[] { 2, 5 }, output.Events.Select(ev => ev.OffsetSeconds));
        Assert.Equal(new double[] { 4, 14 }, output.Events.Select(ev => ev.GameTimeSeconds!.Value));
        Assert.Equal(7, output.Metadata!.Chapters[^1].EndSeconds);
        Assert.Null(output.Metadata.GameSessionId);
        Assert.Equal("session", first.Metadata!.GameSessionId);
    }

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
        ], new SelectionNames("片段", new() { ["e2"] = "助攻", ["e3"] = "陣亡", ["e4"] = "勝利" }));
        Assert.Equal("通用遊戲 · 助攻+陣亡+勝利", result.Title);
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
    public void TitleUsesOnlySelectedEventsInPlaybackOrderAndDoesNotChangeTheSource()
    {
        var source = new ClipRecord
        {
            GameId = "lol", GameName = "英雄聯盟", Title = "亞菲利歐 · 勝利 (2/1/0) (Discord 10MB)",
            Metadata = new ClipMetadata { ChampionName = "亞菲利歐" },
            Events = [
                new("d", "s", TimelineEventType.Death, "陣亡 (溫泉防禦塔)", 39, DateTimeOffset.UtcNow),
                new("k", "s", TimelineEventType.Kill, "擊殺 路西恩（電腦）", 38, DateTimeOffset.UtcNow),
                new("k2", "s", TimelineEventType.Kill, "擊殺 拉克絲", 47, DateTimeOffset.UtcNow),
                new("v", "s", TimelineEventType.Victory, "遊戲勝利", 60, DateTimeOffset.UtcNow)
            ]
        };
        var names = System.Text.Json.JsonSerializer.Deserialize<SelectionNames>(
            """{"fallback":"片段","events":{"k":"擊殺","k2":"擊殺","d":"陣亡","v":"勝利"}}""", OwlJsonOptions.Default);
        var output = new ClipRecord();
        ClipSelection.Rebase(source, output, [new VideoRange(0, 52)], names);
        Assert.Equal("亞菲利歐 · 擊殺x2+陣亡", output.Title);
        Assert.Equal(3, output.Events.Count);
        Assert.Equal("擊殺 路西恩（電腦）", output.Events[0].Label);
        Assert.EndsWith("(Discord 10MB)", source.Title);
        var empty = new ClipRecord();
        ClipSelection.Rebase(source, empty, [new VideoRange(0, 30)], names);
        Assert.Equal("亞菲利歐 · 片段", empty.Title);
    }

    [Fact]
    public void CountsOnlySelectedObjectivesAndCountsBoundaryEventsOnce()
    {
        var source = new ClipRecord
        {
            Metadata = new ClipMetadata { ChampionName = "亞菲利歐" },
            Events = Enumerable.Range(1, 4).Select(i => new TimelineEvent(
                $"g{i}", "s", TimelineEventType.Objective, "擊殺虛空幼蟲", i, DateTimeOffset.UtcNow)).ToList()
        };
        var names = new SelectionNames("片段", source.Events.ToDictionary(ev => ev.Id, _ => "虛空幼蟲"));
        var output = new ClipRecord();
        ClipSelection.Rebase(source, output, [new VideoRange(0, 2), new VideoRange(2, 3)], names);
        Assert.Equal("亞菲利歐 · 虛空幼蟲x3", output.Title);
        Assert.Equal(3, output.Events.Count);
        ClipSelection.Rebase(source, output, [new VideoRange(0, 1)], names);
        Assert.Equal("亞菲利歐 · 虛空幼蟲", output.Title);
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
