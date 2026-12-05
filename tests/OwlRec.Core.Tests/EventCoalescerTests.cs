using OwlRec.Core.Games;
using OwlRec.Core.Models;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class EventCoalescerTests
{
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
}
