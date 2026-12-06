using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed class CoalescedHighlightWindow
{
    public string GameId { get; init; } = string.Empty;
    public DateTimeOffset StartUtc { get; init; }
    public DateTimeOffset EndUtc { get; set; }
    public double? GameStartSeconds { get; set; }
    public double? GameEndSeconds { get; set; }
    public List<TimelineEvent> Events { get; } = [];
    public ClipMetadata? LatestMetadata { get; set; }
}

/// <summary>
/// Merges nearby auto-highlight events (e.g. Kill -> Double Kill -> Triple Kill) into one cohesive highlight window.
/// </summary>
public sealed class EventCoalescer
{
    private readonly object _gate = new();
    private CoalescedHighlightWindow? _pending;

    public int PreRollSeconds { get; set; } = 30;
    public int PostRollSeconds { get; set; } = 8;
    public int MaxWindowSeconds { get; set; } = 120;

    public event Action<CoalescedHighlightWindow>? WindowCompleted;

    public void PushEvent(DetectedGameEvent gameEvent)
    {
        CoalescedHighlightWindow? toFlush = null;
        var now = gameEvent.TimestampUtc;

        lock (_gate)
        {
            var timelineEv = new TimelineEvent(
                Guid.NewGuid().ToString("N"),
                string.Empty,
                gameEvent.EventType,
                gameEvent.Label,
                0,
                now,
                gameEvent.GameTimeSeconds);

            if (_pending is not null && !string.Equals(_pending.GameId, gameEvent.GameId, StringComparison.OrdinalIgnoreCase))
            {
                toFlush = _pending;
                _pending = null;
            }

            if (_pending is null)
            {
                var start = now.AddSeconds(-PreRollSeconds);
                var end = now.AddSeconds(PostRollSeconds);
                _pending = new CoalescedHighlightWindow
                {
                    GameId = gameEvent.GameId,
                    StartUtc = start,
                    EndUtc = end,
                    GameStartSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? Math.Max(0, gameEvent.GameTimeSeconds.Value - PreRollSeconds)
                        : null,
                    GameEndSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? gameEvent.GameTimeSeconds.Value + PostRollSeconds
                        : null,
                    LatestMetadata = gameEvent.MetadataSnapshot
                };
                _pending.Events.Add(timelineEv);
            }
            else if (now <= _pending.EndUtc)
            {
                var configuredWindow = PreRollSeconds + PostRollSeconds;
                var effectiveMaxWindow = configuredWindow > MaxWindowSeconds
                    ? configuredWindow + Math.Max(60, PostRollSeconds)
                    : MaxWindowSeconds;
                var maxEnd = _pending.StartUtc.AddSeconds(effectiveMaxWindow);
                var extended = now.AddSeconds(PostRollSeconds);
                _pending.EndUtc = extended < maxEnd ? extended : maxEnd;

                if (gameEvent.GameTimeSeconds.HasValue)
                {
                    var gEnd = gameEvent.GameTimeSeconds.Value + PostRollSeconds;
                    if (_pending.GameStartSeconds.HasValue)
                    {
                        var maxGEnd = _pending.GameStartSeconds.Value + effectiveMaxWindow;
                        _pending.GameEndSeconds = Math.Min(maxGEnd, Math.Max(_pending.GameEndSeconds ?? 0, gEnd));
                    }
                    else
                    {
                        _pending.GameStartSeconds = Math.Max(0, gameEvent.GameTimeSeconds.Value - PreRollSeconds);
                        _pending.GameEndSeconds = gEnd;
                    }
                }

                _pending.Events.Add(timelineEv);
                if (gameEvent.MetadataSnapshot is not null)
                {
                    _pending.LatestMetadata = gameEvent.MetadataSnapshot;
                }
            }
            else
            {
                toFlush = _pending;
                var start = now.AddSeconds(-PreRollSeconds);
                var end = now.AddSeconds(PostRollSeconds);
                _pending = new CoalescedHighlightWindow
                {
                    GameId = gameEvent.GameId,
                    StartUtc = start,
                    EndUtc = end,
                    GameStartSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? Math.Max(0, gameEvent.GameTimeSeconds.Value - PreRollSeconds)
                        : null,
                    GameEndSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? gameEvent.GameTimeSeconds.Value + PostRollSeconds
                        : null,
                    LatestMetadata = gameEvent.MetadataSnapshot
                };
                _pending.Events.Add(timelineEv);
            }
        }

        if (toFlush is not null)
        {
            WindowCompleted?.Invoke(toFlush);
        }
    }

    public void Tick(DateTimeOffset nowUtc)
    {
        CoalescedHighlightWindow? completed = null;
        lock (_gate)
        {
            if (_pending is not null && nowUtc >= _pending.EndUtc)
            {
                completed = _pending;
                _pending = null;
            }
        }

        if (completed is not null)
        {
            WindowCompleted?.Invoke(completed);
        }
    }

    public CoalescedHighlightWindow? FlushNow()
    {
        lock (_gate)
        {
            var current = _pending;
            _pending = null;
            return current;
        }
    }
}
