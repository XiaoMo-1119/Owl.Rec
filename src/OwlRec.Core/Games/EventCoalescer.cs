using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed class CoalescedHighlightWindow
{
    public string GameId { get; init; } = string.Empty;
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public double? GameStartSeconds { get; set; }
    public double? GameEndSeconds { get; set; }
    public List<TimelineEvent> Events { get; } = [];
    public ClipMetadata? LatestMetadata { get; set; }
    internal IDisposable? BufferPin { get; set; }
}

/// <summary>
/// Merges nearby auto-highlight events (e.g. Kill -> Double Kill -> Triple Kill) into one cohesive highlight window.
/// </summary>
public sealed class EventCoalescer(Func<DateTimeOffset, IDisposable>? pinFrom = null)
{
    private readonly object _gate = new();
    private CoalescedHighlightWindow? _pending;

    public int PreRollSeconds { get; set; } = 30;
    public int PostRollSeconds { get; set; } = 8;
    public int MaxWindowSeconds { get; set; } = 120;

    public event Action<CoalescedHighlightWindow>? WindowCompleted;

    public void PushEvent(DetectedGameEvent gameEvent, int minimumPostRollSeconds = 0, int minimumPreRollSeconds = 0)
    {
        CoalescedHighlightWindow? toFlush = null;
        var now = gameEvent.TimestampUtc;
        var preRoll = Math.Max(PreRollSeconds, minimumPreRollSeconds);
        var postRoll = Math.Max(PostRollSeconds, minimumPostRollSeconds);

        lock (_gate)
        {
            var timelineEv = new TimelineEvent(
                Guid.NewGuid().ToString("N"),
                string.Empty,
                gameEvent.EventType,
                gameEvent.Label,
                0,
                now,
                gameEvent.GameTimeSeconds) { TftOwnedUpgrade = gameEvent.TftOwnedUpgrade };

            if (_pending is not null && !string.Equals(_pending.GameId, gameEvent.GameId, StringComparison.OrdinalIgnoreCase))
            {
                toFlush = _pending;
                _pending = null;
            }

            if (_pending is null)
            {
                var start = now.AddSeconds(-preRoll);
                var end = now.AddSeconds(postRoll);
                _pending = new CoalescedHighlightWindow
                {
                    GameId = gameEvent.GameId,
                    StartUtc = start,
                    EndUtc = end,
                    BufferPin = pinFrom?.Invoke(start),
                    GameStartSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? Math.Max(0, gameEvent.GameTimeSeconds.Value - preRoll)
                        : null,
                    GameEndSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? gameEvent.GameTimeSeconds.Value + postRoll
                        : null,
                    LatestMetadata = gameEvent.MetadataSnapshot
                };
                _pending.Events.Add(timelineEv);
            }
            else if (now <= _pending.EndUtc)
            {
                var start = now.AddSeconds(-preRoll);
                if (minimumPreRollSeconds > 0 && start < _pending.StartUtc)
                {
                    _pending.StartUtc = start;
                    var previousPin = _pending.BufferPin;
                    _pending.BufferPin = pinFrom?.Invoke(start);
                    previousPin?.Dispose();
                    if (gameEvent.GameTimeSeconds is { } gameTime)
                        _pending.GameStartSeconds = Math.Max(0, gameTime - preRoll);
                }
                var configuredWindow = preRoll + postRoll;
                var effectiveMaxWindow = configuredWindow > MaxWindowSeconds
                    ? configuredWindow + Math.Max(60, postRoll)
                    : MaxWindowSeconds;
                var maxEnd = _pending.StartUtc.AddSeconds(effectiveMaxWindow);
                var extended = now.AddSeconds(postRoll);
                if (minimumPostRollSeconds > 0 && extended > maxEnd) maxEnd = extended;
                var cappedEnd = extended < maxEnd ? extended : maxEnd;
                if (cappedEnd > _pending.EndUtc) _pending.EndUtc = cappedEnd;

                if (gameEvent.GameTimeSeconds.HasValue)
                {
                    var gEnd = gameEvent.GameTimeSeconds.Value + postRoll;
                    if (_pending.GameStartSeconds.HasValue)
                    {
                        var maxGEnd = _pending.GameStartSeconds.Value + effectiveMaxWindow;
                        if (minimumPostRollSeconds > 0) maxGEnd = Math.Max(maxGEnd, gEnd);
                        _pending.GameEndSeconds = Math.Max(_pending.GameEndSeconds ?? 0, Math.Min(maxGEnd, gEnd));
                    }
                    else
                    {
                        _pending.GameStartSeconds = Math.Max(0, gameEvent.GameTimeSeconds.Value - preRoll);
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
                var start = now.AddSeconds(-preRoll);
                var end = now.AddSeconds(postRoll);
                _pending = new CoalescedHighlightWindow
                {
                    GameId = gameEvent.GameId,
                    StartUtc = start,
                    EndUtc = end,
                    BufferPin = pinFrom?.Invoke(start),
                    GameStartSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? Math.Max(0, gameEvent.GameTimeSeconds.Value - preRoll)
                        : null,
                    GameEndSeconds = gameEvent.GameTimeSeconds.HasValue
                        ? gameEvent.GameTimeSeconds.Value + postRoll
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
