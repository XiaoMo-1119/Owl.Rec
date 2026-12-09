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
    private DateTimeOffset? _lastConfirmedActiveUtc;
    private static readonly TimeSpan ResultGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MissingStateGrace = TimeSpan.FromSeconds(8);
    private string? _opponentName;
    private string? _deckSummary;
    private sealed record DeckEvidence(string Names, DateTimeOffset MatchStartedUtc);
    private volatile DeckEvidence? _deckEvidence;
    private bool _initialSnapshotSeen;
    private int _lastLocalBoardCount;
    private int _lastEnemyBoardCount;
    private DateTimeOffset _lastClearUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLossUtc = DateTimeOffset.MinValue;
    private int? _lastSeenGameId;

    public bool IsPendingResult => _pendingResultSinceUtc.HasValue && _matchStartUtc.HasValue;

    // Riot documents static-decklist as the local player's own active deck.
    // Never identify the player from cards on the board (which may be copied or generated).
    private volatile bool _canReadPlayerDeck;
    internal bool CanReadPlayerDeck => _canReadPlayerDeck;
    internal string? CharacterName => _canReadPlayerDeck ? _deckEvidence?.Names : null;

    internal string? GetCharacterNameForRecording(DateTimeOffset recordedAtUtc) =>
        _canReadPlayerDeck && _deckEvidence is { } evidence && recordedAtUtc >= evidence.MatchStartedUtc
            ? evidence.Names : null;

    public bool ParseDecklistJson(string json)
    {
        if (!CanReadPlayerDeck || _matchStartUtc is not { } startedAt) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var deckCode = RiotLocalClient.Text(root, "DeckCode");
            var cards = RiotLocalClient.Property(root, "CardsInDeck");
            if (string.IsNullOrWhiteSpace(deckCode) || deckCode.Length > 512 ||
                cards.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var total = 0;
            foreach (var card in cards.EnumerateObject())
            {
                if (card.Value.ValueKind != JsonValueKind.Number ||
                    !card.Value.TryGetInt32(out var count) || count is <= 0 or > 255)
                {
                    continue;
                }
                total += count;
                if (LorDeckChampions.Find(card.Name) is { } name) names.Add(name);
            }

            if (total == 0) return false;
            _deckSummary = $"{total} 張牌組";
            _deckEvidence = names.Count == 0 ? null : new DeckEvidence(string.Join(" / ", names), startedAt);
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal ClipMetadata SnapshotMetadata(DateTimeOffset now) => BuildMetadata(now);

    internal MatchResultInfo? MarkFrameUnavailable(DateTimeOffset now)
    {
        _canReadPlayerDeck = false;
        if (IsPendingResult) return TryFinalizeStalePendingMatch(now);
        return _lastConfirmedActiveUtc is { } last && now - last >= MissingStateGrace
            ? EndMatch(last, completed: false)
            : null;
    }

    internal MatchResultInfo? StopAtObservedBoundary(DateTimeOffset now) =>
        EndMatch(_pendingResultSinceUtc ?? _lastConfirmedActiveUtc ?? now, completed: false);

    public void SeedLastGameResultJson(string? json)
    {
        _lastSeenGameId = null;
        if (json is null) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (RiotLocalClient.Integer(doc.RootElement, "GameID") is int gameId && gameId >= 0)
                _lastSeenGameId = gameId;
        }
        catch (JsonException) { }
    }

    public LorParsedFrame? ParsePositionalRectanglesJson(string json, DateTimeOffset timestampUtc)
    {
        _canReadPlayerDeck = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var state = RiotLocalClient.Text(root, "GameState");
            if (string.IsNullOrWhiteSpace(state)) return null;

            var player = RiotLocalClient.Text(root, "PlayerName");
            var opponent = RiotLocalClient.Text(root, "OpponentName");

            if (string.Equals(state, "Menus", StringComparison.OrdinalIgnoreCase))
            {
                if (_matchStartUtc.HasValue) _pendingResultSinceUtc ??= timestampUtc;
                return new LorParsedFrame(null, [], null);
            }

            // Unknown states and incomplete active frames are not match or menu boundaries.
            if (!string.Equals(state, "InProgress", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(player)) return null;

            // A sampled menu boundary separates decks and recordings even without a result.
            var previousMatch = _pendingResultSinceUtc is { } menuUtc ? EndMatch(menuUtc) : null;
            if (!string.IsNullOrWhiteSpace(opponent)) _opponentName = opponent;
            _lastConfirmedActiveUtc = timestampUtc;
            _canReadPlayerDeck = true;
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

            return new LorParsedFrame(started, events, previousMatch);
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

            // GameID counts completed games and has no link to the board endpoint.
            // Require an observed menu boundary and exactly one new completion from this match's baseline.
            if (RiotLocalClient.Integer(root, "GameID") is not int gameId ||
                _lastSeenGameId is not { } baseline || (long)gameId != (long)baseline + 1 ||
                _pendingResultSinceUtc is not { } endUtc || !_matchStartUtc.HasValue)
                return null;

            if (!root.TryGetProperty("LocalPlayerWon", out var wonEl) ||
                wonEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            _lastSeenGameId = gameId;
            var won = wonEl.GetBoolean();
            var label = won ? "對局勝利" : "對局落敗";
            var events = new List<DetectedGameEvent>();
            if (_matchStartUtc.HasValue)
            {
                var evtMeta = BuildMetadata(endUtc);
                evtMeta.Result = won ? "Win" : "Lose";
                events.Add(new DetectedGameEvent(Id, TimelineEventType.Objective, label, endUtc, evtMeta, evtMeta.MatchDurationSeconds));
            }

            var ended = EndMatch(endUtc, won, completed: true);
            return new LorParsedFrame(null, events, ended);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public MatchResultInfo? TryFinalizeStalePendingMatch(DateTimeOffset now)
    {
        if (_pendingResultSinceUtc is not { } menuUtc || !_matchStartUtc.HasValue) return null;
        if (now - menuUtc < ResultGrace) return null;
        return EndMatch(menuUtc, localPlayerWon: null, completed: true);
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
        _lastConfirmedActiveUtc = null;
        _opponentName = null;
        _deckSummary = null;
        _deckEvidence = null;
        _canReadPlayerDeck = false;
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
        CharacterName = _deckEvidence?.Names,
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
    private volatile LorEventParser _parser = new();
    private bool _deckFetchedForMatch;
    private DateTimeOffset _nextDeckReadUtc;

    public string GameId => LorEventParser.Id;
    internal string? GetCharacterNameForRecording(DateTimeOffset recordedAtUtc) =>
        _parser.GetCharacterNameForRecording(recordedAtUtc);
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public async Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        await StopMonitoringAsync();
        _parser = new LorEventParser();
        _deckFetchedForMatch = false;
        _monitor.Start(PollAsync, ct);
    }

    public async Task StopMonitoringAsync()
    {
        await _monitor.StopAsync();
        if (_parser.StopAtObservedBoundary(DateTimeOffset.UtcNow) is { } end)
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

                if (_parser.IsPendingResult) await PollPendingResultAsync(ct);

                if (await TryGetStringAsync($"{BaseUrl}/positional-rectangles", ct) is { } rectJson &&
                    _parser.ParsePositionalRectanglesJson(rectJson, DateTimeOffset.UtcNow) is { } frame)
                {
                    if (frame.MatchEnded is { } previous) MatchEnded?.Invoke(previous);

                    if (frame.MatchStarted is not null)
                    {
                        _parser.SeedLastGameResultJson(await TryGetStringAsync($"{BaseUrl}/game-result", ct));
                        _deckFetchedForMatch = false;
                        _nextDeckReadUtc = default;
                    }

                    if (!_deckFetchedForMatch && _parser.CanReadPlayerDeck && DateTimeOffset.UtcNow >= _nextDeckReadUtc)
                    {
                        _nextDeckReadUtc = DateTimeOffset.UtcNow.AddSeconds(2);
                        if (await TryGetStringAsync($"{BaseUrl}/static-decklist", ct) is { } deckJson)
                        {
                            _deckFetchedForMatch = _parser.ParseDecklistJson(deckJson);
                        }
                    }

                    if (frame.MatchStarted is { } started)
                    {
                        MatchStarted?.Invoke(started with { Metadata = _parser.SnapshotMetadata(started.TimestampUtc) });
                    }

                    foreach (var ev in frame.NewEvents)
                    {
                        GameEventDetected?.Invoke(ev);
                    }
                }
                else if (_parser.MarkFrameUnavailable(DateTimeOffset.UtcNow) is { } disconnected)
                {
                    MatchEnded?.Invoke(disconnected);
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

    private async Task PollPendingResultAsync(CancellationToken ct)
    {
        if (await TryGetStringAsync($"{BaseUrl}/game-result", ct) is { } json &&
            _parser.ParseGameResultJson(json, DateTimeOffset.UtcNow) is { } frame)
        {
            foreach (var ev in frame.NewEvents) GameEventDetected?.Invoke(ev);
            if (frame.MatchEnded is { } end) MatchEnded?.Invoke(end);
        }
        else if (_parser.TryFinalizeStalePendingMatch(DateTimeOffset.UtcNow) is { } staleEnd)
        {
            MatchEnded?.Invoke(staleEnd);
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
