using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Services;

// Owned by the recorder's operation gate. Never reopen historical clips to infer a match.
internal sealed class TftLocalMatchCapture
{
    private DateTimeOffset? _start;
    private readonly Dictionary<string, CaptureExtent> _clips = new(StringComparer.Ordinal);
    private sealed record CaptureExtent(double LatestStart, double LatestEnd, bool Stitched, bool QueueOnlyPreroll);
    private sealed record CompletedCapture(DateTimeOffset Start, DateTimeOffset End, TftLocalMatchLink? Link, string[] ClipIds);
    internal sealed record QueueModeEvidence(DateTimeOffset Start, string Mode, string[] ClipIds);
    private CompletedCapture? _completed;
    // FFmpeg exports whole two-second buffer segments for highlights. The last
    // stitched part may end slightly past the cue without mixing in the next match.
    private const double StitchedSegmentEndPaddingSeconds = 2.5;
    // The normal highlight look-back is 30s. Only the first section may
    // overlap match entry, and only the public category may use that clip.
    private const double MaxQueuePrerollSeconds = 30;
    private const int MaxClipsPerMatch = 512;

    internal void Begin(DateTimeOffset start)
    {
        _start = start;
        _clips.Clear();
        _completed = null;
    }

    internal void Clear()
    {
        _start = null;
        _clips.Clear();
        _completed = null;
    }

    internal void Track(ClipRecord clip, DateTimeOffset? highlightSessionStart)
    {
        if (_start is not { } start || clip.GameId != "tft") return;
        _clips.Remove(clip.Id); // Update an existing stitched capture's full extent on append.
        if (_clips.Count >= MaxClipsPerMatch || clip.Metadata?.MatchStartedAtUtc != start) return;

        var latestStart = 0d;
        var latestEnd = 0d;
        var queueOnlyPreroll = false;
        bool AddRange(DateTimeOffset? recordedAt, double duration, bool allowEntryOverlap = false)
        {
            if (recordedAt is not { } recorded || !double.IsFinite(duration) || duration <= 0)
                return false;
            var offset = (recorded - start).TotalSeconds;
            var end = offset + duration;
            if (!double.IsFinite(end)) return false;
            if (offset < 0)
            {
                if (!allowEntryOverlap || offset < -MaxQueuePrerollSeconds || end <= 0) return false;
                queueOnlyPreroll = true;
            }
            latestStart = Math.Max(latestStart, offset);
            latestEnd = Math.Max(latestEnd, end);
            return true;
        }

        if (clip.ClipType == ClipType.AutoHighlight)
        {
            if (highlightSessionStart != start || clip.Metadata.Chapters is not { Count: > 0 } parts) return;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (!AddRange(part.RecordedAtUtc, part.EndSeconds - part.StartSeconds, allowEntryOverlap: i == 0)) return;
            }
        }
        else if (clip.ClipType is not (ClipType.FullMatch or ClipType.ManualReplay) ||
                 clip.Metadata.RecordingMode == RecordingMode.FullGame ||
                 !AddRange(clip.Metadata.RecordedAtUtc, clip.DurationSeconds)) return;

        _clips.Add(clip.Id, new(latestStart, latestEnd, clip.ClipType == ClipType.AutoHighlight, queueOnlyPreroll));
    }

    internal (TftLocalMatchLink Link, string[] ClipIds)? TakeCompleted(MatchResultInfo result) => TakeCompleted(result, out _);

    internal (TftLocalMatchLink Link, string[] ClipIds)? TakeCompleted(MatchResultInfo result, out QueueModeEvidence? queueMode)
    {
        queueMode = null;
        if (result.GameId != "tft" || _start is not { } start || result.TimestampUtc <= start) return null;
        var link = result.TftLocalMatch?.Link;
        if (result.TftLocalMatch is { } observation &&
            (observation.StartedAtUtc != start || link is not { GameId: > 0, QueueId: > 0 })) return null;

        var duration = (result.TimestampUtc - start).TotalSeconds;
        var linked = _clips.Where(entry => !entry.Value.QueueOnlyPreroll && entry.Value.LatestEnd <= duration)
            .Select(entry => entry.Key).ToArray();
        bool FitsCompletedCapture(CaptureExtent extent) => extent.LatestEnd <= duration ||
            extent.Stitched && extent.LatestStart < duration &&
            extent.LatestEnd <= duration + StitchedSegmentEndPaddingSeconds;
        var lateIds = _clips.Where(entry => !entry.Value.QueueOnlyPreroll && FitsCompletedCapture(entry.Value))
            .Select(entry => entry.Key).ToArray();
        if (TftQueueMode.Known(result.ConfirmedTftQueueMode) is { } mode)
        {
            var queueIds = _clips.Where(entry => FitsCompletedCapture(entry.Value)).Select(entry => entry.Key).ToArray();
            if (queueIds.Length > 0) queueMode = new(start, mode, queueIds);
        }
        _completed = result.Metadata?.TftFinalBoard is null && lateIds.Length > 0
            ? new(start, result.TimestampUtc, link, lateIds) : null;
        _start = null;
        _clips.Clear();
        return link is not null && linked.Length > 0 ? (link, linked) : null;
    }

    internal IReadOnlyList<string> TakeLateBoard(TftLateFinalBoard board)
    {
        if (_completed is not { } capture || capture.Start != board.StartedAtUtc || capture.End != board.EndedAtUtc ||
            capture.Link is { } link && (link.GameId != board.Link.GameId || link.QueueId != board.Link.QueueId))
            return [];
        _completed = null;
        return capture.ClipIds;
    }
}
