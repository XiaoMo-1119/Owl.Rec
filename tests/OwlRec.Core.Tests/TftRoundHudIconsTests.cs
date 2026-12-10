using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftRoundHudIconsTests
{
    // Independently rasterized combat glyph, not an image of a user's match.
    private static readonly string[] Swords =
    [
        "..##......##....", ".###.##..##.###.", ".##############.", "..#####..#####..",
        "...####..#####..", "...###..######..", "......######....", ".....#####......",
        "....#####..##...", "...#####..####..", "..#####....####.", ".#####......####",
        ".####........###", ".###..........##"
    ];

    [Theory]
    [InlineData(1080, 32, 3, TimelineEventType.TftRoundHudWin)]
    [InlineData(1080, 37, 7, TimelineEventType.TftRoundNonWin)]
    [InlineData(1440, 43, 6, TimelineEventType.TftRoundNonWin)]
    public void ReadsOnlyTheFinalizedPriorSlot(int size, int pitch, int current, TimelineEventType expected)
    {
        var frame = Sample(size, pitch, current, expected);
        Assert.Equal(expected, TftRoundHudIcons.ReadPrevious(frame, 2, current));
    }

    [Fact]
    public void RejectsUnsettledOrMismatchedStageOrUnrelatedColoredShape()
    {
        Assert.Null(TftRoundHudIcons.ReadPrevious(Sample(1080, 32, 6, null), 3, 6));
        var frame = Sample(1080, 32, 6, TimelineEventType.TftRoundHudWin);
        Assert.Null(TftRoundHudIcons.ReadPrevious(frame, 3, 3));
        Assert.Null(TftRoundHudIcons.ReadPrevious(frame, 3, 5)); // previous slot is carousel
        Assert.Null(TftRoundHudIcons.ReadPrevious(frame, 1, 6));
        var square = Sample(1080, 32, 6, TimelineEventType.TftRoundHudWin, box: true);
        Assert.Null(TftRoundHudIcons.ReadPrevious(square, 3, 6));
        var ambiguous = Sample(1080, 32, 6, TimelineEventType.TftRoundHudWin, duplicateActive: true);
        Assert.Null(TftRoundHudIcons.ReadPrevious(ambiguous, 3, 6));
    }

    [Fact]
    public void NeedsTwoCurrentStageSamplesAndNeverConvertsRedToLoss()
    {
        var tracker = new TftRoundHudOutcomeTracker();
        var now = DateTimeOffset.UnixEpoch;
        Assert.Null(tracker.Observe(3, 6, TimelineEventType.TftRoundHudWin, now));
        Assert.Null(tracker.Observe(3, 6, TimelineEventType.TftRoundHudWin, now));
        Assert.Null(tracker.Observe(3, 6, null, now.AddSeconds(1)));
        Assert.Null(tracker.Observe(3, 6, TimelineEventType.TftRoundNonWin, now.AddSeconds(2)));
        Assert.Equal(TimelineEventType.TftRoundNonWin, tracker.Observe(3, 6, TimelineEventType.TftRoundNonWin, now.AddSeconds(3)));
        Assert.Null(tracker.Observe(3, 6, TimelineEventType.TftRoundNonWin, now.AddSeconds(4)));
        Assert.Null(tracker.Observe(4, 6, TimelineEventType.TftRoundNonWin, now.AddSeconds(5)));
        Assert.Null(tracker.Observe(4, 6, TimelineEventType.TftRoundNonWin, now.AddSeconds(12)));
        tracker.Reset();
        Assert.Null(tracker.Observe(3, 6, TimelineEventType.TftRoundNonWin, now));
    }

    [Theory]
    [InlineData(1080, 32, TimelineEventType.TftRoundHudWin)]
    [InlineData(1440, 43, TimelineEventType.TftRoundNonWin)]
    public void DimAugmentOverlayStillNeedsTheCorrectCurrentGlyphAndPreviousCombatSlot(
        int height, int pitch, TimelineEventType outcome)
    {
        var valid = Sample(height, pitch, 2, outcome, dimAugment: true);
        Assert.Equal(outcome, TftRoundHudIcons.ReadPrevious(valid, 3, 2));
        Assert.Null(TftRoundHudIcons.ReadPrevious(valid, 3, 5)); // previous slot isn't combat
        Assert.Null(TftRoundHudIcons.ReadPrevious(valid, 2, 2)); // current glyph should be combat
        Assert.Null(TftRoundHudIcons.ReadPrevious(valid, 3, 4)); // not the active slot
        Assert.Null(TftRoundHudIcons.ReadPrevious(Sample(height, pitch, 2, null, dimAugment: true), 3, 2));
        Assert.Null(TftRoundHudIcons.ReadPrevious(Sample(height, pitch, 2, outcome, box: true, dimAugment: true), 3, 2));
        Assert.Null(TftRoundHudIcons.ReadPrevious(Sample(height, pitch, 2, outcome, duplicateActive: true, dimAugment: true), 3, 2));
    }

    internal static TftRoundHudIcons.Frame Sample(int size, int pitch, int current, TimelineEventType? result,
        bool box = false, bool duplicateActive = false, bool dimAugment = false)
    {
        var width = 620 * size / 1080;
        var height = 43 * size / 1080;
        var pixels = new byte[width * height * 4];
        var center = width / 2 + (current - 4) * pitch;
        var active = dimAugment ? (12, 83, 108) : (28, 183, 228);
        Paint(center, active, false, dimAugment);
        if (duplicateActive) Paint(dimAugment ? center + pitch : center - 2 * pitch, active, false, dimAugment);
        if (result is not null)
            Paint(center - pitch, result == TimelineEventType.TftRoundHudWin
                ? (dimAugment ? (47, 46, 11) : (91, 89, 20))
                : (dimAugment ? (16, 11, 49) : (25, 14, 102)), box);
        return new(pixels, width, height, size);

        void Paint(int cx, (int B, int G, int R) color, bool filled, bool cards = false)
        {
            var w = 16 * size / 1080;
            var h = 14 * size / 1080;
            var top = 9 * size / 1080;
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var symbol = cards ? Cards : Swords;
                if (!filled && symbol[y * symbol.Length / h][x * symbol[0].Length / w] != '#') continue;
                var i = ((top + y) * width + cx - w / 2 + x) * 4;
                pixels[i] = (byte)color.B;
                pixels[i + 1] = (byte)color.G;
                pixels[i + 2] = (byte)color.R;
                pixels[i + 3] = 255;
            }
        }
    }

    // A pair of overlapping cards, rasterized independently of the classifier.
    private static readonly string[] Cards =
    [
        ".##########......", "###########......", "####...#####.....", "###.....####.....",
        "###......###.#...", "###......###.###.", "####....####.####", "#####.######.####",
        "############.###.", "############.###.", "############.###.", "############.###.",
        "############.##..", "###########..##..", ".#########...##..", "............###..",
        "...........###...", "....##########...", ".......#######...", "...........##...."
    ];
}
