using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;
using Frame = OwlRec.Core.Games.TftShopReviewer.ObservedShopFrame;
using Slot = OwlRec.Core.Games.TftShopReviewer.ObservedSlot;
using Boundary = OwlRec.Core.Games.TftShopReviewer.ShopBoundary;

namespace OwlRec.Core.Tests;

public sealed class TftShopStageCoverageTests
{
    [Fact]
    public void BoundariesConsumeDistinctStagesAndRealChapterStartsOnce()
    {
        var clip = new ClipRecord
        {
            DurationSeconds = 20,
            Events =
            [
                Stage("4-2", 6.20),
                Stage("4-1", 0),
                Stage("4-2", 7.20),
                Stage("4-3", double.NaN),
                Stage("4-4", 19.5),
                Stage("5-1", 22)
            ],
            Metadata = new()
            {
                Chapters = [new("a", "", 0, 6.48), new("b", "", 6.51, 20)]
            }
        };
        var windows = new TftShopReviewer.ShopObservationBoundaries(clip);
        Assert.Equal(Boundary.None, windows.Advance(0));
        Assert.Equal(Boundary.None, windows.Advance(6.0));
        Assert.Equal(Boundary.Stage, windows.Advance(6.3));
        Assert.Equal(Boundary.None, windows.Advance(6.5)); // predecessor's end isn't a second boundary
        Assert.Equal(Boundary.ClipCut, windows.Advance(7));
        Assert.Equal(Boundary.None, windows.Advance(7.5)); // duplicated Stage 4-2
        Assert.Equal(Boundary.Stage, windows.Advance(19.5));
        Assert.Equal(Boundary.None, windows.Advance(22));
    }

    [Fact]
    public void BrightOpeningCanWaitForAnAugmentOverlayToCloseAndRemainsBounded()
    {
        var probe = new TftShopReviewer.BrightShopOpeningProbe();
        probe.Reset(true, 6);
        Assert.True(probe.IsImmediate(6.5));
        Assert.True(probe.CanRead(24)); // First unobscured shop appears 18 seconds into 3-2.
        Assert.False(probe.IsImmediate(24));
        probe.RecordAttempt(24);
        Assert.False(probe.CanRead(25.5));
        Assert.True(probe.CanRead(26));
        probe.RecordAttempt(26);
        probe.RecordAttempt(29);
        Assert.False(probe.CanRead(67));
        // The opening-attempt budget does not stop tracking a proven visible shop.
        Assert.True(probe.CanContinue(verifiedActiveNames: true));
        Assert.False(probe.CanContinue(verifiedActiveNames: false));
        probe.Reset(false, 70); // A cut without a stage cannot relax the geometry gate.
        Assert.False(probe.CanRead(80));
        Assert.False(probe.CanContinue(verifiedActiveNames: true));
        probe.Reset(true, 90);
        Assert.True(probe.CanRead(91));
    }

    [Fact]
    public void OutcomeLabelsCannotStartShopWindowsOrInventARound()
    {
        var resultOnly = new TimelineEvent("result", "synthetic-board", TimelineEventType.TftRoundNonWin,
            "Stage 3-2", 15, DateTimeOffset.UnixEpoch);
        var clip = new ClipRecord { DurationSeconds = 28, Events = [Stage("3-3", 21), resultOnly] };
        var windows = new TftShopReviewer.ShopObservationBoundaries(clip);
        Assert.Equal(Boundary.None, windows.Advance(15));
        Assert.Equal(Boundary.Stage, windows.Advance(21));
        var cards = Slots("Ahri", "Mel").OfType<Slot>().ToArray();
        var rounds = TftShopReviewer.BuildShopRounds([new(22, null, null, cards)], clip.Events);
        Assert.Equal("3-3", Assert.Single(rounds).Stage);
        Assert.False(windows.HasStartingStage);
        Assert.True(new TftShopReviewer.ShopObservationBoundaries(new ClipRecord
        {
            DurationSeconds = 28, Events = [Stage("3-2", 0)]
        }).HasStartingStage);
    }

    [Theory]
    [InlineData(4, 81, false, false)] // Genuine bright-HUD frames miss the regular threshold.
    [InlineData(4, 81, true, true)]   // The stage-opening check can see its four dark dividers.
    [InlineData(3, 81, true, false)]  // A bright overlay without all four dividers is not enough.
    [InlineData(4, 92, true, false)]
    [InlineData(3, 70, false, true)]
    public void BrightHudRequiresTheStageOpeningGateAndAllFourDividers(
        int dividers, double topMean, bool opening, bool expected) =>
        Assert.Equal(expected, TftShopReviewer.HasShopBarGeometry(dividers, topMean, opening));

    [Theory]
    [InlineData(4, 99.12, 29.1, 33.1, true)]
    [InlineData(3, 99.12, 29.1, 33.1, false)]
    [InlineData(4, 112, 30, 46, false)]
    [InlineData(4, 130, 30, 31, false)]
    [InlineData(4, 99, 6, 7, false)]
    public void BrightSkinNeedsBothDarkGoldFlanks(int dividers, double top, double left, double right, bool expected) =>
        Assert.Equal(expected, TftShopReviewer.HasBrightGoldPlate(dividers, top, left, right));

    [Fact]
    public void EconomyPollingSamplesEachDigitRegionWithoutPadding()
    {
        var frame = Enumerable.Repeat((byte)100, 1260 * 208).ToArray();
        var before = TftShopReviewer.SampleGoldXpSignature(frame);
        Assert.Equal(95, before.Length);
        Assert.All(before, value => Assert.Equal(100, value));
        frame[20 * 1260 + 151] = 210;
        frame[24 * 1260 + 704] = 205;
        var changed = TftShopReviewer.SampleGoldXpSignature(frame);
        Assert.Contains((byte)210, changed);
        Assert.Contains((byte)205, changed);
    }

    [Fact]
    public void DuplicateGuardKeepsADistinctShopWithTwoRepeatedSlots()
    {
        bool[] full = [true, true, true, true, true];
        bool[] purchased = [true, true, true, false, true];
        var original = Slots("Ahri", "Mel", "Kayle", "Leona", "Ekko");
        Assert.True(TftShopReviewer.HasSameRecognizedShop(full, original, full, Slots("Ahri", "Mel", null, null, "Ekko")));
        Assert.True(TftShopReviewer.HasSameRecognizedShop(full, original, purchased, Slots("Ahri", "Mel", "Kayle", null, "Ekko")));
        Assert.False(TftShopReviewer.HasSameRecognizedShop(full, original, full, Slots("Ahri", "Mel", "Yasuo", "Leona", "Ziggs")));
        Assert.False(TftShopReviewer.HasSameRecognizedShop(purchased, original, full, original));
        Assert.False(TftShopReviewer.HasSameRecognizedShop(full, original, full, Slots("Ahri", null, null, null, null)));
    }

    [Fact]
    public void FirstShopInLaterStageOrRecordingChapterIsNotAVisualReroll()
    {
        IReadOnlyList<Slot> Shop(params string[] names) => Slots(names).OfType<Slot>().ToArray();
        Frame[] frames =
        [
            new(0, null, null, Shop("Ahri", "Mel")),
            new(4, null, null, Shop("Ahri", "Mel"), StartsNewShopObservation: true),
            new(5, null, null, Shop("Ahri", "Leona")),
            new(7, null, null, Shop("Leona", "Yasuo"), StartsNewShopObservation: true),
            new(8, null, null, Shop("Leona", "Kayle")),
            new(9, null, null, Shop("Kayle", "Ahri"))
        ];
        var rounds = TftShopReviewer.BuildShopRounds(frames, [Stage("4-1", 0), Stage("4-2", 4)]);
        Assert.Equal(2, rounds.Count);
        Assert.Single(rounds[0].Snapshots);
        Assert.Equal(5, rounds[1].Snapshots.Count); // retain chapter baseline as a visible snapshot
        Assert.Equal(3, rounds[1].RollCount); // only the three in-window visual refreshes
        Assert.Equal(0, rounds[1].RollGoldSpent);
        Assert.True(rounds[1].IsRollDown);
    }

    [Fact]
    public void OpeningShopBeforeMarkerStaysWithTheActualPrecedingStage()
    {
        var cards = Slots("Ahri", "Mel").OfType<Slot>().ToArray();
        var rounds = TftShopReviewer.BuildShopRounds(
            [
                new(224, 10, null, cards, StartsNewShopObservation: true),
                new(226, 15, null, cards, GoldIsFresh: false, StartsNewShopObservation: true)
            ],
            [Stage("2-1", 217), Stage("2-2", 225.95)]);

        Assert.Collection(rounds,
            round => { Assert.Equal("2-1", round.Stage); Assert.Equal(224, Assert.Single(round.Snapshots).OffsetSeconds); },
            round => { Assert.Equal("2-2", round.Stage); Assert.Equal(226, Assert.Single(round.Snapshots).OffsetSeconds); });
        Assert.All(rounds, round => { Assert.Equal(0, round.RollCount); Assert.Equal(0, round.RollGoldSpent); });
    }

    private static Slot?[] Slots(params string?[] names) => names.Select((name, index) =>
        name is not null ? new Slot(index + 1, name, 1, false) : null).ToArray();

    private static TimelineEvent Stage(string stage, double offset) => new(stage, "synthetic-board",
        TimelineEventType.Objective, $"Stage {stage}", offset, DateTimeOffset.UnixEpoch);
}
