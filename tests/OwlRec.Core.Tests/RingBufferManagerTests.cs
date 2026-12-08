using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class RingBufferManagerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "owlrec_ring_" + Guid.NewGuid().ToString("N"));

    public RingBufferManagerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void PinHandleProtectsSegmentsFromExpiredPruning()
    {
        var ring = new RingBufferManager();
        var t0 = DateTimeOffset.UtcNow.AddSeconds(-120);

        for (var i = 1; i <= 5; i++)
        {
            var file = Path.Combine(_tempDir, $"seg_{i:D8}.ts");
            File.WriteAllBytes(file, [1, 2, 3, 4]);
            ring.RegisterActiveSegment(i, file, t0.AddSeconds((i - 1) * 2));
        }
        ring.FinalizeAll(t0.AddSeconds(10));

        // Pin segments 1..2
        using (var pin = ring.PinRange(t0, t0.AddSeconds(3)))
        {
            var deleted = ring.PruneExpiredSegments(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));
            Assert.Equal(3, deleted.Count); // seg 3,4,5 deleted; seg 1,2 protected
            Assert.True(File.Exists(Path.Combine(_tempDir, "seg_00000001.ts")));
            Assert.True(File.Exists(Path.Combine(_tempDir, "seg_00000002.ts")));
        }

        // After disposing pin, remaining expired segments are pruned
        var deletedAfter = ring.PruneExpiredSegments(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));
        Assert.Equal(2, deletedAfter.Count);
        Assert.False(File.Exists(Path.Combine(_tempDir, "seg_00000001.ts")));
    }

    [Fact]
    public void GetSegmentsForRangeReturnsOrderedFilesAndStartTime()
    {
        var ring = new RingBufferManager();
        var t0 = DateTimeOffset.UtcNow.AddSeconds(-20);

        for (var i = 1; i <= 4; i++)
        {
            var file = Path.Combine(_tempDir, $"seg_{i:D8}.ts");
            File.WriteAllBytes(file, [10, 20, 30]);
            ring.RegisterActiveSegment(i, file, t0.AddSeconds((i - 1) * 2));
        }
        ring.FinalizeAll(t0.AddSeconds(8));

        var (files, firstStart) = ring.GetSegmentsForRange(t0.AddSeconds(2.5), t0.AddSeconds(5.5));
        Assert.Equal(2, files.Count);
        Assert.EndsWith("seg_00000002.ts", files[0]);
        Assert.EndsWith("seg_00000003.ts", files[1]);
        Assert.Equal(t0.AddSeconds(2), firstStart);
    }

    [Fact]
    public void MergedHighlightKeepsItsEarliestVideoUntilExport()
    {
        var ring = new RingBufferManager();
        var coalescer = new EventCoalescer(ring.PinFrom) { PreRollSeconds = 12, PostRollSeconds = 8 };
        var start = DateTimeOffset.UtcNow.AddMinutes(-2);
        var file = Path.Combine(_tempDir, "old-segment.ts");
        File.WriteAllBytes(file, [1, 2, 3]);
        ring.RegisterActiveSegment(1, file, start);
        ring.FinalizeAll(start.AddSeconds(2));

        for (var seconds = 12; seconds < 105; seconds += 7)
        {
            coalescer.PushEvent(new DetectedGameEvent(
                "overwatch2", TimelineEventType.Kill, "Elimination", start.AddSeconds(seconds)));
        }

        Assert.Empty(ring.PruneExpiredSegments(start.AddSeconds(105), TimeSpan.FromSeconds(60)));
        var highlight = Assert.IsType<CoalescedHighlightWindow>(coalescer.FlushNow());
        Assert.Equal(start, highlight.StartUtc);
        Assert.Equal(file, Assert.Single(ring.GetSegmentsForRange(highlight.StartUtc, highlight.EndUtc).FilePaths));
        highlight.BufferPin!.Dispose();
        Assert.Single(ring.PruneExpiredSegments(start.AddSeconds(105), TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public async Task BufferedManualRecording_ReturnsFalseWhenIdleAndFinalizeRestoresTargetMode()
    {
        var paths = new AppPaths(_tempDir);
        await using var recorder = new UnifiedSegmentRecorder(paths, new MonitorLocator());

        Assert.False(await recorder.BeginBufferedManualRecordingAsync(DateTimeOffset.UtcNow));

        await recorder.FinalizeMatchAsync(
            overrideTitle: null,
            matchMetadata: null,
            matchEndUtc: DateTimeOffset.UtcNow,
            keepBufferRunning: true,
            restoreMode: RecordingMode.ManualOnly);
        Assert.Equal(RecordingMode.ManualOnly, recorder.CurrentMode);

        await recorder.FinalizeMatchAsync(
            overrideTitle: null,
            matchMetadata: null,
            matchEndUtc: DateTimeOffset.UtcNow,
            keepBufferRunning: true,
            restoreMode: RecordingMode.ReplayBufferAndHighlights);
        Assert.Equal(RecordingMode.ReplayBufferAndHighlights, recorder.CurrentMode);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
