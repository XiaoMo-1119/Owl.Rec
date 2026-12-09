namespace OwlRec.Core.Models;

// Private native handoff; never attach this to ClipMetadata or a bridge DTO.
public sealed class TftLocalMatchObservation(DateTimeOffset startedAtUtc, long gameId, int queueId,
    int? setNumber = null, bool confirmedFromStats = true)
{
    internal DateTimeOffset StartedAtUtc { get; } = startedAtUtc;
    internal TftLocalMatchLink Link { get; } = new(gameId, queueId, null, setNumber, confirmedFromStats);
}

internal sealed record TftLocalMatchLink(long GameId, int QueueId, string? Platform,
    int? SetNumber = null, bool ConfirmedFromStats = true);
