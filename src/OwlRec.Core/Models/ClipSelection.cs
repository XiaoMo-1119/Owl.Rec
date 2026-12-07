namespace OwlRec.Core.Models;

public sealed record SelectionNames(string Fallback, Dictionary<string, string> Events);

public sealed record VideoRange(double StartSeconds, double EndSeconds,
    double? GameStartSeconds = null, double? GameEndSeconds = null, string? SegmentId = null,
    string? SourceClipId = null)
{
    public double Duration => EndSeconds - StartSeconds;
}

internal static class ClipSelection
{
    internal static void Validate(IReadOnlyList<VideoRange> ranges)
    {
        if (ranges.Count == 0 || ranges.Any(r => r is null || !double.IsFinite(r.StartSeconds) ||
            !double.IsFinite(r.EndSeconds) || r.StartSeconds < 0 || r.Duration <= 0))
            throw new ArgumentException("無效的片段範圍。");
    }

    internal static void Rebase(ClipRecord source, ClipRecord output, IReadOnlyList<VideoRange> ranges, SelectionNames? names)
    {
        var meta = source.Metadata?.ForVideoRange(ranges[0].StartSeconds, ranges[0].EndSeconds);
        if (meta != null && source.Metadata?.Chapters is { Count: > 0 } && ranges[0].SegmentId != null)
        {
            meta.Chapters.Clear();
            meta.RecordingStartGameSeconds = null;
            double position = 0;
            foreach (var group in ranges.GroupBy(r => r.SegmentId))
            {
                var first = group.First();
                var last = group.Last();
                var end = position + group.Sum(r => r.Duration);
                var labels = source.Metadata.Chapters
                    .Where(c => c.GameEndSeconds > first.GameStartSeconds && c.GameStartSeconds < last.GameEndSeconds)
                    .Select(c => c.Label).Distinct();
                meta.Chapters.Add(new HighlightChapter(Guid.NewGuid().ToString("N"), string.Join(" · ", labels),
                    position, end, first.GameStartSeconds, last.GameEndSeconds));
                position = end;
            }
        }
        output.Metadata = meta;

        // Events in a discarded overlap belong on the surviving copy of the same game time.
        var selected = new List<TimelineEvent>();
        foreach (var ev in source.Events)
        {
            var gameTime = ev.GameTimeSeconds;
            var chapters = source.Metadata?.Chapters;
            if (chapters is { Count: > 0 } &&
                !chapters.Any(c => gameTime >= c.GameStartSeconds && gameTime <= c.GameEndSeconds))
            {
                // Legacy events may lack a clock, and the final buffer can stop just before GameEnd.
                var chapter = chapters.FirstOrDefault(c => ev.OffsetSeconds >= c.StartSeconds &&
                    ev.OffsetSeconds <= c.EndSeconds && c.EndSeconds > c.StartSeconds);
                if (chapter != null)
                {
                    var fraction = (ev.OffsetSeconds - chapter.StartSeconds) / (chapter.EndSeconds - chapter.StartSeconds);
                    gameTime = chapter.GameStartSeconds + fraction * (chapter.GameEndSeconds - chapter.GameStartSeconds);
                }
            }
            double position = 0;
            foreach (var r in ranges)
            {
                double? local = null;
                if (gameTime is double game && r.GameStartSeconds is double start &&
                    r.GameEndSeconds is double end && end > start)
                {
                    if (game >= start && game <= end) local = (game - start) / (end - start) * r.Duration;
                }
                else if (ev.OffsetSeconds >= r.StartSeconds && ev.OffsetSeconds <= r.EndSeconds)
                    local = ev.OffsetSeconds - r.StartSeconds;

                if (local.HasValue)
                {
                    selected.Add(ev with { OffsetSeconds = position + local.Value });
                    break;
                }
                position += r.Duration;
            }
        }
        SetTitleAndEvents(source, output, selected, names);
    }

    internal static void RebaseSession(
        ClipRecord representative, ClipRecord output,
        IReadOnlyList<(ClipRecord Clip, VideoRange Range)> parts,
        IReadOnlyList<ClipRecord> sessionClips, SelectionNames? names)
    {
        var meta = representative.Metadata?.Copy() ?? new ClipMetadata();
        meta.GameSessionId = null;
        meta.GameSessionRecordingMode = null;
        meta.GameSessionStartedAtUtc = null;
        meta.MatchStartedAtUtc = null;
        meta.MatchDurationSeconds = null;
        meta.RecordingStartGameSeconds = null;
        meta.RecordedAtUtc = null;
        meta.HasRebasedChapters = true;
        meta.Chapters = [];
        output.Metadata = meta;

        var seen = new HashSet<(DateTimeOffset Time, TimelineEventType Type, string Label)>();
        var selected = new List<TimelineEvent>();
        var sessionEvents = sessionClips.SelectMany(clip => clip.Events).ToList();
        double offset = 0;
        foreach (var (clip, range) in parts)
        {
            var chapter = clip.Metadata?.Chapters?.FirstOrDefault(item =>
                item.RecordedAtUtc.HasValue && range.StartSeconds >= item.StartSeconds - 0.001 &&
                range.StartSeconds < item.EndSeconds && range.EndSeconds <= item.EndSeconds + 0.001);
            var capturedAt = chapter?.RecordedAtUtc?.AddSeconds(range.StartSeconds - chapter.StartSeconds)
                ?? clip.Metadata?.RecordedAtUtc?.AddSeconds(range.StartSeconds)
                ?? throw new InvalidOperationException("找不到來源片段的錄影時間。");
            var until = capturedAt.AddSeconds(range.Duration);
            var labels = new List<string>();
            foreach (var ev in sessionEvents)
            {
                if (ev.TimestampUtc < capturedAt || ev.TimestampUtc > until ||
                    !seen.Add((ev.TimestampUtc, ev.EventType, ev.Label))) continue;
                var seconds = Math.Clamp((ev.TimestampUtc - capturedAt).TotalSeconds, 0, range.Duration);
                selected.Add(ev with
                {
                    OffsetSeconds = offset + seconds,
                    GameTimeSeconds = range.GameStartSeconds + seconds
                });
                labels.Add(ev.Label);
            }
            meta.Chapters.Add(new HighlightChapter(Guid.NewGuid().ToString("N"),
                string.Join(" · ", labels.Distinct()), offset, offset + range.Duration,
                range.GameStartSeconds, range.GameEndSeconds, capturedAt));
            offset += range.Duration;
        }
        SetTitleAndEvents(representative, output, selected, names);
    }

    private static void SetTitleAndEvents(ClipRecord source, ClipRecord output,
        IEnumerable<TimelineEvent> events, SelectionNames? names)
    {
        var ordered = events.OrderBy(ev => ev.OffsetSeconds).ToList();
        var eventNames = ordered.Select(ev => names?.Events?.GetValueOrDefault(ev.Id) ?? ev.Label)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Count() > 1 ? $"{group.Key}x{group.Count()}" : group.Key)
            .ToList();
        var subject = source.Metadata?.ChampionName?.Trim();
        if (string.IsNullOrEmpty(subject)) subject = source.GameName.Trim();
        var summary = eventNames.Count == 0 ? names?.Fallback : string.Join("+", eventNames);
        output.Title = string.IsNullOrWhiteSpace(summary) ? source.Title :
            string.IsNullOrEmpty(subject) ? summary : $"{subject} · {summary}";
        output.Events = ordered.Select(ev => ev with
        {
            Id = Guid.NewGuid().ToString("N"), ClipId = output.Id
        }).ToList();
    }
}
