using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class EventCoalescerTests
{
    [Fact]
    public void AugmentPostRollSurvivesOtherEventsWithoutChangingTheirDefault()
    {
        var t0 = DateTimeOffset.UtcNow;
        var coalescer = new EventCoalescer { PreRollSeconds = 5 };
        coalescer.PushEvent(new("tft", TimelineEventType.Assist, "升級", t0.AddSeconds(-3), null, 97));
        coalescer.PushEvent(new("tft", TimelineEventType.Objective, "增幅裝置 (Stage 2-1)", t0, null, 100),
            TftAugmentReviewer.PostRollSeconds, TftAugmentReviewer.PreRollSeconds);
        coalescer.PushEvent(new("tft", TimelineEventType.Assist, "升級", t0.AddSeconds(5), null, 105));
        var augment = Assert.IsType<CoalescedHighlightWindow>(coalescer.FlushNow());
        Assert.Equal(t0.AddSeconds(-25), augment.StartUtc);
        Assert.Equal(75, augment.GameStartSeconds);
        Assert.Equal(t0.AddSeconds(70), augment.EndUtc);
        Assert.Equal(170, augment.GameEndSeconds);

        coalescer.PushEvent(new("tft", TimelineEventType.Assist, "升級", t0.AddMinutes(2)));
        Assert.Equal(t0.AddSeconds(128), coalescer.FlushNow()!.EndUtc);
    }

    [Fact]
    public void CoalescesMultikillEventsIntoSingleExtendedWindow()
    {
        var coalescer = new EventCoalescer
        {
            PreRollSeconds = 15,
            PostRollSeconds = 8,
            MaxWindowSeconds = 120
        };

        CoalescedHighlightWindow? completed = null;
        coalescer.WindowCompleted += w => completed = w;

        var t0 = DateTimeOffset.UtcNow;
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Kill, "擊殺 Ashe", t0, null, 240.0));
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Multikill, "雙殺", t0.AddSeconds(3), null, 243.0));
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Multikill, "三殺", t0.AddSeconds(6), null, 246.0));

        // Not complete yet at t0 + 10 (end is t0 + 6 + 8 = t0 + 14)
        coalescer.Tick(t0.AddSeconds(10));
        Assert.Null(completed);

        // Completes at t0 + 14.5
        coalescer.Tick(t0.AddSeconds(14.5));
        Assert.NotNull(completed);
        Assert.Equal(3, completed.Events.Count);
        Assert.Equal(t0.AddSeconds(-15), completed.StartUtc);
        Assert.Equal(t0.AddSeconds(14), completed.EndUtc);
        Assert.Equal(225.0, completed.GameStartSeconds);
        Assert.Equal(254.0, completed.GameEndSeconds);
        Assert.Equal(246.0, completed.Events[2].GameTimeSeconds);
    }

    [Fact]
    public void EnforcesMaxWindowCap()
    {
        var coalescer = new EventCoalescer
        {
            PreRollSeconds = 10,
            PostRollSeconds = 10,
            MaxWindowSeconds = 30
        };

        CoalescedHighlightWindow? completed = null;
        coalescer.WindowCompleted += w => completed = w;

        var t0 = DateTimeOffset.UtcNow;
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Kill, "Kill 1", t0));
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Kill, "Kill 2", t0.AddSeconds(9)));
        coalescer.PushEvent(new DetectedGameEvent("lol", TimelineEventType.Kill, "Kill 3", t0.AddSeconds(18)));

        coalescer.Tick(t0.AddSeconds(21));
        Assert.NotNull(completed);
        Assert.Equal(30, (completed.EndUtc - completed.StartUtc).TotalSeconds, 1);
    }

    [Fact]
    public void AllowsUpTo180SecondsPreAndPostRollWithoutTruncatingToDefaultMaxWindow()
    {
        var coalescer = new EventCoalescer
        {
            PreRollSeconds = 180,
            PostRollSeconds = 180
        };

        CoalescedHighlightWindow? completed = null;
        coalescer.WindowCompleted += w => completed = w;

        var t0 = DateTimeOffset.Parse("2026-12-06T03:00:00Z");
        coalescer.PushEvent(new DetectedGameEvent("apex_legends", TimelineEventType.Kill, "擊殺敵人", t0));

        // Second event 170s later must still receive its full 180s post-roll
        coalescer.PushEvent(new DetectedGameEvent("apex_legends", TimelineEventType.Kill, "擊殺第二名敵人", t0.AddSeconds(170)));

        // Still open right before second event's 180s post-roll expires (t0 + 170 + 180 = t0 + 350)
        coalescer.Tick(t0.AddSeconds(349));
        Assert.Null(completed);

        // Completes cleanly at t0 + 351 with Start=t0-180, End=t0+350 (530s total)
        coalescer.Tick(t0.AddSeconds(351));
        Assert.NotNull(completed);
        Assert.Equal(t0.AddSeconds(350), completed!.EndUtc);
        Assert.Equal(530, (completed.EndUtc - completed.StartUtc).TotalSeconds, 1);
    }
}
