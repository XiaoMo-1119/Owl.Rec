namespace OwlRec.Core.Games;

public sealed class GenericGameIntegration : IGameIntegration
{
    public string GameId { get; }

#pragma warning disable CS0067
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
#pragma warning restore CS0067
    public event Action<DetectedGameEvent>? GameEventDetected;

    public GenericGameIntegration(string gameId)
    {
        GameId = gameId;
    }

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default) => Task.CompletedTask;

    public Task StopMonitoringAsync() => Task.CompletedTask;

    public void EmitExternalEvent(Models.TimelineEventType type, string label)
    {
        GameEventDetected?.Invoke(new DetectedGameEvent(GameId, type, label, DateTimeOffset.UtcNow));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
