namespace OwlRec.Core.Models;

public sealed record VideoRange(double StartSeconds, double EndSeconds,
    double? GameStartSeconds = null, double? GameEndSeconds = null, string? SegmentId = null)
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

    internal static void Rebase(ClipRecord source, ClipRecord output, IReadOnlyList<VideoRange> ranges)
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
                    output.Events.Add(ev with { Id = Guid.NewGuid().ToString("N"), ClipId = output.Id,
                        OffsetSeconds = position + local.Value });
                    break;
                }
                position += r.Duration;
            }
        }
        output.Events.Sort((a, b) => a.OffsetSeconds.CompareTo(b.OffsetSeconds));
    }
}
