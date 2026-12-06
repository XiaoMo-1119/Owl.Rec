using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record LorParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class LorEventParser
{
    internal const string Id = "riot_lor";
    internal const string Name = "符文大地傳說 (LoR)";
    private const string TitleName = "符文大地傳說";

    private static readonly Regex EvolvedChampionCode =
        new(@"^\d{2}[A-Z]{2}\d{3}T([23])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly HashSet<string> _leveledChampions = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private DateTimeOffset? _pendingResultSinceUtc;
    private string? _playerName;
    private string? _opponentName;
    private string? _deckSummary;
    private bool _initialSnapshotSeen;
    private int _lastLocalBoardCount;
    private int _lastEnemyBoardCount;
    private DateTimeOffset _lastClearUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLossUtc = DateTimeOffset.MinValue;
    private int? _lastSeenGameId;

    public bool IsPendingResult => _pendingResultSinceUtc.HasValue && _matchStartUtc.HasValue;

    public void ParseDecklistJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            var cardsObj = RiotLocalClient.Property(root, "CardsInDeck");
            if (cardsObj.ValueKind == JsonValueKind.Object)
            {
                var total = 0;
                foreach (var prop in cardsObj.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var count))
                    {
                        total += count;
                    }
                }
                if (total > 0)
                {
                    _deckSummary = $"{total} 張牌組";
                }
            }
        }
        catch (JsonException) { }
    }

    public void SeedLastGameResultJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (RiotLocalClient.Integer(doc.RootElement, "GameID") is int gameId)
            {
                _lastSeenGameId = gameId;
            }
        }
        catch (JsonException) { }
    }

    public LorParsedFrame? ParsePositionalRectanglesJson(string json, DateTimeOffset timestampUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var state = RiotLocalClient.Text(root, "GameState");
            if (string.IsNullOrWhiteSpace(state)) return null;

            var player = RiotLocalClient.Text(root, "PlayerName");
            var opponent = RiotLocalClient.Text(root, "OpponentName");
            if (!string.IsNullOrWhiteSpace(player)) _playerName = player;
            if (!string.IsNullOrWhiteSpace(opponent)) _opponentName = opponent;

            if (!string.Equals(state, "InProgress", StringComparison.OrdinalIgnoreCase))
            {
                if (_matchStartUtc.HasValue && !_pendingResultSinceUtc.HasValue)
                {
                    _pendingResultSinceUtc = timestampUtc;
                }
                return new LorParsedFrame(null, [], null);
            }

            _pendingResultSinceUtc = null;
            MatchInfo? started = null;
            var isFirstFrame = false;
            if (!_matchStartUtc.HasValue)
            {
                _matchStartUtc = timestampUtc;
                _leveledChampions.Clear();
                _initialSnapshotSeen = false;
                _lastLocalBoardCount = 0;
                _lastEnemyBoardCount = 0;
                isFirstFrame = true;
                started = new MatchInfo(Id, Name, BuildTitle(), BuildMetadata(timestampUtc), timestampUtc, 0);
            }

            var events = new List<DetectedGameEvent>();
            var rects = RiotLocalClient.Property(root, "Rectangles");
            var localCount = 0;
            var enemyCount = 0;

            if (rects.ValueKind == JsonValueKind.Array)
            {
                foreach (var rect in rects.EnumerateArray())
                {
                    var cardCode = RiotLocalClient.Text(rect, "CardCode");
                    if (string.IsNullOrWhiteSpace(cardCode) ||
                        string.Equals(cardCode, "face", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var isLocal = rect.TryGetProperty("LocalPlayer", out var localEl) &&
                                  localEl.ValueKind == JsonValueKind.True;
                    if (isLocal) localCount++;
                    else enemyCount++;

                    if (isLocal)
                    {
                        var evo = EvolvedChampionCode.Match(cardCode);
                        if (evo.Success && _leveledChampions.Add(cardCode) && _initialSnapshotSeen && !isFirstFrame)
                        {
                            var label = evo.Groups[1].Value == "3" ? "英雄三階升級" : "英雄升級";
                            events.Add(BuildEvent(TimelineEventType.Multikill, label, timestampUtc));
                        }
                    }
                }
            }

            if (_initialSnapshotSeen)
            {
                if (_lastEnemyBoardCount >= 3 && _lastEnemyBoardCount - enemyCount >= 3 &&
                    (timestampUtc - _lastClearUtc).TotalSeconds >= 15)
                {
                    _lastClearUtc = timestampUtc;
                    events.Add(BuildEvent(TimelineEventType.Kill, "清場優勢", timestampUtc));
                }

                if (_lastLocalBoardCount >= 3 && _lastLocalBoardCount - localCount >= 3 &&
                    (timestampUtc - _lastLossUtc).TotalSeconds >= 15)
                {
                    _lastLossUtc = timestampUtc;
                    events.Add(BuildEvent(TimelineEventType.Death, "場面受挫", timestampUtc));
                }
            }

            _lastLocalBoardCount = localCount;
            _lastEnemyBoardCount = enemyCount;
            _initialSnapshotSeen = true;

            return new LorParsedFrame(started, events, null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public LorParsedFrame? ParseGameResultJson(string json, DateTimeOffset timestampUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (RiotLocalClient.Integer(root, "GameID") is not int gameId) return null;
            if (_lastSeenGameId == gameId) return null;

            _lastSeenGameId = gameId;
            if (!root.TryGetProperty("LocalPlayerWon", out var wonEl) ||
                wonEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            var won = wonEl.GetBoolean();
            var label = won ? "對局勝利" : "對局落敗";
            var events = new List<DetectedGameEvent>();
            if (_matchStartUtc.HasValue)
            {
                var evtMeta = BuildMetadata(timestampUtc);
                evtMeta.Result = won ? "Win" : "Lose";
                events.Add(new DetectedGameEvent(Id, TimelineEventType.Objective, label, timestampUtc, evtMeta, evtMeta.MatchDurationSeconds));
            }

            var ended = EndMatch(timestampUtc, won, completed: true);
            return new LorParsedFrame(null, events, ended);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public MatchResultInfo? TryFinalizeStalePendingMatch(DateTimeOffset now)
    {
        if (!_pendingResultSinceUtc.HasValue || !_matchStartUtc.HasValue) return null;
        if ((now - _pendingResultSinceUtc.Value).TotalSeconds < 5) return null;
        return EndMatch(now, localPlayerWon: null, completed: true);
    }

    internal MatchResultInfo? EndMatch(DateTimeOffset now, bool? localPlayerWon = null, bool completed = true)
    {
        if (!_matchStartUtc.HasValue) return null;

        var meta = BuildMetadata(now);
        if (completed && localPlayerWon.HasValue)
        {
            meta.Result = localPlayerWon.Value ? "Win" : "Lose";
        }

        var title = BuildTitle();
        if (localPlayerWon is bool won)
        {
            title += won ? " (勝利)" : " (敗北)";
        }

        _matchStartUtc = null;
        _pendingResultSinceUtc = null;
        _opponentName = null;
        _deckSummary = null;
        _leveledChampions.Clear();
        _initialSnapshotSeen = false;
        _lastLocalBoardCount = 0;
        _lastEnemyBoardCount = 0;

        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds);
    }

    private string BuildTitle() => string.IsNullOrWhiteSpace(_opponentName)
        ? TitleName
        : $"{TitleName} · vs {_opponentName}";

    private ClipMetadata BuildMetadata(DateTimeOffset now) => new()
    {
        ChampionName = _playerName,
        GameMode = _deckSummary ?? "LoR 對戰",
        MissionName = _opponentName,
        MatchDurationSeconds = _matchStartUtc is { } start ? Math.Max(0, (now - start).TotalSeconds) : null
    };

    private DetectedGameEvent BuildEvent(TimelineEventType type, string label, DateTimeOffset now)
    {
        var meta = BuildMetadata(now);
        return new DetectedGameEvent(Id, type, label, now, meta, meta.MatchDurationSeconds);
    }
}

public sealed class LegendsOfRuneterraIntegration : IGameIntegration
{
    private const string BaseUrl = "http://127.0.0.1:21337";

    private readonly HttpClient _http = RiotLocalClient.CreateHttpClient();
    private readonly RiotMonitoringTask _monitor = new();
    private LorEventParser _parser = new();
    private bool _deckFetchedForMatch;
    private bool _resultSeeded;

    public string GameId => LorEventParser.Id;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public async Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        await StopMonitoringAsync();
        _parser = new LorEventParser();
        _deckFetchedForMatch = false;
        _resultSeeded = false;
        _monitor.Start(PollAsync, ct);
    }

    public async Task StopMonitoringAsync()
    {
        await _monitor.StopAsync();
        if (_parser.EndMatch(DateTimeOffset.UtcNow, completed: false) is { } end)
        {
            MatchEnded?.Invoke(end);
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_resultSeeded)
                {
                    if (await TryGetStringAsync($"{BaseUrl}/game-result", ct) is { } seedJson)
                    {
                        _parser.SeedLastGameResultJson(seedJson);
                        _resultSeeded = true;
                    }
                }

                if (await TryGetStringAsync($"{BaseUrl}/positional-rectangles", ct) is { } rectJson &&
                    _parser.ParsePositionalRectanglesJson(rectJson, DateTimeOffset.UtcNow) is { } frame)
                {
                    if (frame.MatchStarted is not null)
                    {
                        _deckFetchedForMatch = false;
                        if (await TryGetStringAsync($"{BaseUrl}/static-decklist", ct) is { } deckJson)
                        {
                            _parser.ParseDecklistJson(deckJson);
                            _deckFetchedForMatch = true;
                        }
                        MatchStarted?.Invoke(frame.MatchStarted);
                    }
                    else if (!_deckFetchedForMatch && frame.NewEvents.Count > 0)
                    {
                        if (await TryGetStringAsync($"{BaseUrl}/static-decklist", ct) is { } deckJson)
                        {
                            _parser.ParseDecklistJson(deckJson);
                            _deckFetchedForMatch = true;
                        }
                    }

                    foreach (var ev in frame.NewEvents)
                    {
                        GameEventDetected?.Invoke(ev);
                    }
                }

                if (_parser.IsPendingResult)
                {
                    if (await TryGetStringAsync($"{BaseUrl}/game-result", ct) is { } resJson &&
                        _parser.ParseGameResultJson(resJson, DateTimeOffset.UtcNow) is { } resFrame)
                    {
                        foreach (var ev in resFrame.NewEvents) GameEventDetected?.Invoke(ev);
                        if (resFrame.MatchEnded is not null) MatchEnded?.Invoke(resFrame.MatchEnded);
                    }
                    else if (_parser.TryFinalizeStalePendingMatch(DateTimeOffset.UtcNow) is { } staleEnd)
                    {
                        MatchEnded?.Invoke(staleEnd);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

            try
            {
                // Riot Game Client API docs recommend polling no faster than 1 Hz.
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<string?> TryGetStringAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        await StopMonitoringAsync();
        _http.Dispose();
    }
}
