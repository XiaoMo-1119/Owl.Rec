using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Services;

// Owned by the recorder's operation gate. Never reopen historical clips to infer a match.
internal sealed class TftLocalMatchCapture
{
    private DateTimeOffset? _start;
    private readonly Dictionary<string, double> _clips = new(StringComparer.Ordinal);
    private const int MaxClipsPerMatch = 512;

    internal void Begin(DateTimeOffset start)
    {
        _start = start;
        _clips.Clear();
    }

    internal void Clear()
    {
        _start = null;
        _clips.Clear();
    }

    internal void Track(ClipRecord clip, DateTimeOffset? highlightSessionStart)
    {
        if (_start is not { } start || clip.GameId != "tft") return;
        _clips.Remove(clip.Id); // Update an existing stitched capture's full extent on append.
        if (_clips.Count >= MaxClipsPerMatch || clip.Metadata?.MatchStartedAtUtc != start) return;

        var latestEnd = 0d;
        bool AddRange(DateTimeOffset? recordedAt, double duration)
        {
            if (recordedAt is not { } recorded || recorded < start || !double.IsFinite(duration) || duration <= 0)
                return false;
            var end = (recorded - start).TotalSeconds + duration;
            if (!double.IsFinite(end)) return false;
            latestEnd = Math.Max(latestEnd, end);
            return true;
        }

        if (clip.ClipType == ClipType.AutoHighlight)
        {
            if (highlightSessionStart != start || clip.Metadata.Chapters is not { Count: > 0 } parts ||
                !parts.All(part => AddRange(part.RecordedAtUtc, part.EndSeconds - part.StartSeconds))) return;
        }
        else if (clip.ClipType is not (ClipType.FullMatch or ClipType.ManualReplay) ||
                 clip.Metadata.RecordingMode == RecordingMode.FullGame ||
                 !AddRange(clip.Metadata.RecordedAtUtc, clip.DurationSeconds)) return;

        _clips.Add(clip.Id, latestEnd);
    }

    internal (TftLocalMatchLink Link, string[] ClipIds)? TakeCompleted(MatchResultInfo result)
    {
        if (result.GameId != "tft" || _start is not { } start || result.TftLocalMatch is not { } observation ||
            observation.StartedAtUtc != start || result.TimestampUtc <= start ||
            observation.Link is not { GameId: > 0, QueueId: > 0 } link) return null;

        var duration = (result.TimestampUtc - start).TotalSeconds;
        var linked = _clips.Where(entry => entry.Value <= duration).Select(entry => entry.Key).ToArray();
        Clear();
        return linked.Length > 0 ? (link, linked) : null;
    }
}
