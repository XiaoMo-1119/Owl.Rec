using System.Text.Json.Serialization;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record MatchInfo(
    string GameId,
    string GameName,
    string? TitleHint,
    ClipMetadata? Metadata,
    DateTimeOffset TimestampUtc,
    double? GameTimeSeconds = null
)
{
    [JsonIgnore]
    internal bool IsEstimatedBoundary { get; init; }
}

public sealed record MatchResultInfo(
    string GameId,
    string GameName,
    string? TitleHint,
    ClipMetadata? Metadata,
    DateTimeOffset TimestampUtc,
    double? GameTimeSeconds = null
)
{
    [JsonIgnore]
    public TftLocalMatchObservation? TftLocalMatch { get; init; }

    [JsonIgnore]
    internal bool IsEstimatedBoundary { get; init; }

    [JsonIgnore]
    internal bool IsAbandonedBoundary { get; init; }

    [JsonIgnore]
    internal string? ConfirmedTftQueueMode { get; init; }
}

public sealed record DetectedGameEvent(
    string GameId,
    TimelineEventType EventType,
    string Label,
    DateTimeOffset TimestampUtc,
    ClipMetadata? MetadataSnapshot = null,
    double? GameTimeSeconds = null,
    bool SuppressNotification = false
)
{
    [JsonIgnore]
    public TftOwnedUpgradeObservation? TftOwnedUpgrade { get; init; }
}

public interface IGameIntegration : IAsyncDisposable
{
    string GameId { get; }
    event Action<MatchInfo>? MatchStarted;
    event Action<MatchResultInfo>? MatchEnded;
    event Action<DetectedGameEvent>? GameEventDetected;

    Task StartMonitoringAsync(int processId, CancellationToken ct = default);
    Task StopMonitoringAsync();
}
