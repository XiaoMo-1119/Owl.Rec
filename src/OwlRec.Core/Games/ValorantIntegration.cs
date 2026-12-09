using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record ValorantParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class ValorantEventParser
{
    internal const string Id = "riot_valorant";
    private const string Name = "特戰英豪 (VALORANT)";
    private const string TitleName = "特戰英豪";
    private const RegexOptions LogOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex MapLoad = new(@"\bLogLoad:\s*LoadMap\b\s*:?\s*['""]?([\w/.-]+)", LogOptions);
    private static readonly Regex MatchEnd = new(@"\b(?:Transitioning\s+to\s+MainMenu|Match\s+Ended)\b", LogOptions);
    private static readonly Regex AgentLockPath = new(
        @"/pregame/v1/matches/(?<match>[a-f0-9-]{36})/lock/(?<agent>[a-f0-9-]{36})(?![a-f0-9/-])", LogOptions);
    private static readonly Regex AgentLockPost = new(@"\bPOST\b", LogOptions);
    private static readonly Regex AgentLockStatus = new(
        @"\b(?:HTTP/\d(?:\.\d)?|(?:response(?:\s*code)?|status(?:\s*code)?))\s*[:=]?\s*(?<status>[1-5]\d\d)\b", LogOptions);

    private DateTimeOffset? _matchStartUtc;
    private bool _presenceInGame;
    private bool _estimatedStart;
    private string? _map;
    private string? _queue;
    private string? _pendingAgent;
    private readonly Queue<Guid> _recentAcceptedLocks = new();
    internal string? CharacterName { get; private set; }
    private (int? Ally, int? Enemy) _score;

    public static bool TryParseLockfileContent(string content, out string port, out string password, out string protocol)
    {
        port = password = protocol = string.Empty;
        if (string.IsNullOrWhiteSpace(content)) return false;
        var parts = content.Trim().Split(':');
        if (parts.Length != 5 || string.IsNullOrWhiteSpace(parts[0]) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0 ||
            !ushort.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var portNumber) || portNumber == 0 ||
            string.IsNullOrWhiteSpace(parts[3]))
        {
            return false;
        }

        var scheme = parts[4].ToLowerInvariant();
        if (scheme is not ("https" or "http")) return false;

        port = portNumber.ToString(CultureInfo.InvariantCulture);
        password = parts[3];
        protocol = scheme;
        return true;
    }

    public static string GetFriendlyMapName(string? matchMap)
    {
        if (string.IsNullOrWhiteSpace(matchMap)) return "未知地圖";

        var path = matchMap.Trim().TrimEnd('/');
        var name = path[(path.LastIndexOf('/') + 1)..];
        var objectSeparator = name.IndexOf('.');
        if (objectSeparator > 0 &&
            name[..objectSeparator].Equals(name[(objectSeparator + 1)..], StringComparison.OrdinalIgnoreCase))
        {
            name = name[..objectSeparator];
        }

        return name.ToUpperInvariant() switch
        {
            "INFINITY" => "Abyss",
            "TRIAD" => "Haven",
            "DUALITY" => "Bind",
            "BONSAI" => "Split",
            "ASCENT" => "Ascent",
            "PORT" => "Icebox",
            "FOXTROT" => "Breeze",
            "CANYON" => "Fracture",
            "PITT" => "Pearl",
            "JAM" => "Lotus",
            "JULIETT" => "Sunset",
            "ROOK" => "Corrode",
            "" => "未知地圖",
            _ => name
        };
    }

    public ValorantParsedFrame? ParsePresencesJson(string json, string? selfPuuid, DateTimeOffset timestampUtc)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var presences = RiotLocalClient.Property(document.RootElement, "presences");
            if (presences.ValueKind != JsonValueKind.Array) return null;

            foreach (var entry in presences.EnumerateArray())
            {
                if (!string.Equals(RiotLocalClient.Text(entry, "product"), "valorant", StringComparison.OrdinalIgnoreCase) ||
                    (selfPuuid is not null &&
                     !string.Equals(RiotLocalClient.Text(entry, "puuid"), selfPuuid, StringComparison.OrdinalIgnoreCase)) ||
                    RiotLocalClient.Text(entry, "private") is not { Length: > 0 } encoded)
                {
                    continue;
                }

                try
                {
                    using var payload = JsonDocument.Parse(Convert.FromBase64String(encoded));
                    if (ParsePresence(payload.RootElement, timestampUtc, !string.IsNullOrWhiteSpace(selfPuuid)) is { } frame) return frame;
                }
                catch (JsonException) { }
                catch (FormatException) { }
            }
        }
        catch (JsonException) { }
        return null;
    }

    private ValorantParsedFrame? ParsePresence(JsonElement payload, DateTimeOffset timestampUtc, bool isSelf)
    {
        var match = RiotLocalClient.Property(payload, "matchPresenceData");
        var party = RiotLocalClient.Property(payload, "partyPresenceData");
        var state = (RiotLocalClient.Text(match, "sessionLoopState") ??
                     RiotLocalClient.Text(payload, "sessionLoopState"))?.ToUpperInvariant();
        if (state is not ("MENUS" or "PREGAME" or "INGAME")) return null;

        var map = RiotLocalClient.Text(match, "matchMap") ?? RiotLocalClient.Text(payload, "matchMap");
        var queue = RiotLocalClient.Text(party, "queueId") ?? RiotLocalClient.Text(match, "queueId") ??
                    RiotLocalClient.Text(payload, "queueId");
        var ally = GetScore("partyOwnerMatchScoreAllyTeam");
        var enemy = GetScore("partyOwnerMatchScoreEnemyTeam");

        if (state != "INGAME")
        {
            _presenceInGame = false;
            if (_matchStartUtc.HasValue && (string.IsNullOrWhiteSpace(map) || GetFriendlyMapName(map) == _map))
                UpdateScore(ally, enemy);

            var ended = EndMatch(timestampUtc, estimated: !isSelf);
            if (state == "MENUS") _pendingAgent = null;
            return new ValorantParsedFrame(null, [], ended);
        }

        // An unchanged INGAME presence can linger after the log reports a match end.
        if (_presenceInGame && !_matchStartUtc.HasValue) return new ValorantParsedFrame(null, [], null);
        _presenceInGame = true;
        if (isSelf)
        {
            var agent = ValorantAgentNames.Resolve(
                RiotLocalClient.Text(match, "agentId") ?? RiotLocalClient.Text(match, "characterId")
                ?? RiotLocalClient.Text(match, "agent") ?? RiotLocalClient.Text(payload, "agent"));
            if (agent is not null) CharacterName = agent;
        }

        if (!string.IsNullOrWhiteSpace(map)) _map = GetFriendlyMapName(map);
        if (!string.IsNullOrWhiteSpace(queue)) _queue = queue;
        var previous = _score;
        UpdateScore(ally, enemy);

        var started = StartMatch(timestampUtc, estimated: !isSelf);
        var events = new List<DetectedGameEvent>();
        if (started is null)
        {
            var scoreLabel = $"({_score.Ally ?? 0}-{_score.Enemy ?? 0})";
            if (_score.Ally > previous.Ally)
                events.Add(BuildEvent(TimelineEventType.Kill, $"回合勝利 {scoreLabel}", timestampUtc));
            if (_score.Enemy > previous.Enemy)
                events.Add(BuildEvent(TimelineEventType.Death, $"回合失利 {scoreLabel}", timestampUtc));

            var overtime = _score.Ally >= 12 && _score.Enemy >= 12;
            var reachedOvertime = overtime && !(previous.Ally >= 12 && previous.Enemy >= 12);
            var reachedMatchPoint = (_score.Ally == 12 && previous.Ally < 12) ||
                                    (_score.Enemy == 12 && previous.Enemy < 12);
            if (reachedOvertime || reachedMatchPoint)
            {
                var label = overtime ? "延長賽" : "賽點";
                events.Add(BuildEvent(TimelineEventType.Objective, $"{label} {scoreLabel}", timestampUtc));
            }
        }

        return new ValorantParsedFrame(started, events, null);

        int? GetScore(string key) => RiotLocalClient.Integer(match, key) ??
            RiotLocalClient.Integer(party, key) ?? RiotLocalClient.Integer(payload, key);
    }

    public DetectedGameEvent? ParseShooterLogLine(string line, DateTimeOffset timestampUtc)
    {
        if (line.Contains("/pregame/v1/", StringComparison.OrdinalIgnoreCase)) return null;
        var mapLoad = MapLoad.Match(line);
        if (mapLoad.Success)
        {
            var mapName = GetFriendlyMapName(mapLoad.Groups[1].Value);
            return new DetectedGameEvent(Id, TimelineEventType.MissionStart, mapName, timestampUtc,
                new ClipMetadata { MissionName = mapName });
        }

        return MatchEnd.IsMatch(line)
            ? new DetectedGameEvent(Id, TimelineEventType.MissionEnd, "對局結束", timestampUtc)
            : null;
    }

    internal MatchResultInfo? EndEstimatedMatchFromMenuMap(DateTimeOffset now) =>
        _estimatedStart ? EndMatch(now, completed: false, estimated: true) : null;

    internal void ObserveAgentLock(string line)
    {
        var path = AgentLockPath.Match(line);
        if (!path.Success || !AgentLockPost.IsMatch(line) ||
            !Guid.TryParseExact(path.Groups["match"].Value, "D", out var match) ||
            ValorantAgentNames.Resolve(path.Groups["agent"].Value) is not { } agent) return;
        var status = AgentLockStatus.Match(line);
        if (!status.Success || status.Groups["status"].Value[0] != '2' || _recentAcceptedLocks.Contains(match)) return;

        // A repeated success for a previous match must not populate the next one.
        if (_recentAcceptedLocks.Count == 8) _recentAcceptedLocks.Dequeue();
        _recentAcceptedLocks.Enqueue(match);
        if (_matchStartUtc.HasValue) CharacterName ??= agent;
        else _pendingAgent = agent;
    }

    internal MatchInfo? StartMatchFromLog(string map, DateTimeOffset timestampUtc)
    {
        if (_matchStartUtc.HasValue) return null;
        _map = map;
        _presenceInGame = true;
        return StartMatch(timestampUtc, estimated: true);
    }

    private MatchInfo? StartMatch(DateTimeOffset now, bool estimated)
    {
        if (_matchStartUtc.HasValue && (!_estimatedStart || estimated)) return null;
        _estimatedStart = estimated;
        CharacterName ??= _pendingAgent;
        _pendingAgent = null;
        _matchStartUtc = now;
        return new MatchInfo(Id, Name, GetTitle(), GetMetadata(now), now, 0) { IsEstimatedBoundary = estimated };
    }

    internal MatchResultInfo? EndMatch(DateTimeOffset now, bool completed = true, bool estimated = false)
    {
        if (!_matchStartUtc.HasValue) return null;

        var metadata = GetMetadata(now);
        var title = GetTitle();
        if (_score is (int ally, int enemy))
        {
            if (completed) metadata.Result = ally > enemy ? "Win" : ally < enemy ? "Lose" : null;
            title += $" ({ally}-{enemy})";
        }

        _matchStartUtc = null;
        _map = null;
        _queue = null;
        CharacterName = null;
        _score = default;
        return new MatchResultInfo(Id, Name, title, metadata, now, metadata.MatchDurationSeconds) { IsEstimatedBoundary = estimated };
    }

    private void UpdateScore(int? ally, int? enemy)
    {
        // Exit snapshots can reset the scoreboard before the last match score is read.
        if (ally >= 0 && ally >= (_score.Ally ?? 0)) _score.Ally = ally;
        if (enemy >= 0 && enemy >= (_score.Enemy ?? 0)) _score.Enemy = enemy;
    }

    private string GetTitle() => $"{TitleName} · {_map ?? GetFriendlyMapName(null)}";

    private ClipMetadata GetMetadata(DateTimeOffset now) => new()
    {
        GameMode = _queue,
        CharacterName = CharacterName,
        MissionName = _map ?? GetFriendlyMapName(null),
        Kills = _score.Ally,
        Deaths = _score.Enemy,
        MatchDurationSeconds = _matchStartUtc is { } start ? Math.Max(0, (now - start).TotalSeconds) : null
    };

    private DetectedGameEvent BuildEvent(TimelineEventType type, string label, DateTimeOffset now)
    {
        var metadata = GetMetadata(now);
        return new DetectedGameEvent(Id, type, label, now, metadata, metadata.MatchDurationSeconds);
    }
}

public sealed class ValorantIntegration : IGameIntegration
{
    private readonly HttpClient _http = RiotLocalClient.CreateHttpClient();
    private readonly RiotMonitoringTask _monitor = new();
    private ValorantEventParser _parser = new();
    private string? _lockfileContent;
    private string? _selfPuuid;

    public string GameId => ValorantEventParser.Id;
    internal string? CharacterName => _parser.CharacterName;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public async Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        await StopMonitoringAsync();
        _parser = new ValorantEventParser();
        _monitor.Start(token => PollAsync(new RiotLogTail(processId), token), ct);
    }

    public async Task StopMonitoringAsync()
    {
        await _monitor.StopAsync();
        _lockfileContent = null;
        _selfPuuid = null;
        if (_parser.EndMatch(DateTimeOffset.UtcNow, completed: false) is { } end) MatchEnded?.Invoke(end);
    }

    private async Task PollAsync(RiotLogTail tail, CancellationToken ct)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var lockfile = Path.Combine(local, "Riot Games", "Riot Client", "Config", "lockfile");
        var log = Path.Combine(local, "VALORANT", "Saved", "Logs", "ShooterGame.log");

        while (!ct.IsCancellationRequested)
        {
            ValorantParsedFrame? presence = null;
            try
            {
                using var stream = new FileStream(lockfile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length <= 4096)
                {
                    using var reader = new StreamReader(stream);
                    presence = await PollPresenceAsync(await reader.ReadToEndAsync(ct), ct);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (HttpRequestException) { }
            catch (JsonException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

            if (presence is not null) Publish(presence);
            await tail.ReadNewLinesAsync(new FileInfo(log), line =>
            {
                _parser.ObserveAgentLock(line);
                // An explicit local log exit still matters while presence is stuck at INGAME.
                if (_parser.ParseShooterLogLine(line, DateTimeOffset.UtcNow) is not { } logEvent) return;

                if (logEvent.EventType == TimelineEventType.MissionStart)
                {
                    if (logEvent.Label.Equals("MainMenu", StringComparison.OrdinalIgnoreCase) ||
                        logEvent.Label.Equals("Lobby", StringComparison.OrdinalIgnoreCase))
                    {
                        if (presence is null && _parser.EndEstimatedMatchFromMenuMap(logEvent.TimestampUtc) is { } end) MatchEnded?.Invoke(end);
                    }
                    else if (presence is null && _parser.StartMatchFromLog(logEvent.Label, logEvent.TimestampUtc) is { } start)
                    {
                        MatchStarted?.Invoke(start);
                    }
                }
                else if (logEvent.EventType == TimelineEventType.MissionEnd)
                {
                    if (_parser.EndMatch(logEvent.TimestampUtc) is { } end) MatchEnded?.Invoke(end);
                }
            }, ct);
            await Task.Delay(1000, ct);
        }
    }

    private async Task<ValorantParsedFrame?> PollPresenceAsync(string lockfileContent, CancellationToken ct)
    {
        if (!ValorantEventParser.TryParseLockfileContent(lockfileContent, out var port, out var password, out var protocol) ||
            protocol != "https") return null;

        if (_lockfileContent != lockfileContent)
        {
            _lockfileContent = lockfileContent;
            _selfPuuid = null;
        }

        var address = $"https://127.0.0.1:{port}";
        var authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"riot:{password}")));
        if (string.IsNullOrWhiteSpace(_selfPuuid))
        {
            var sessionJson = await GetJsonAsync($"{address}/chat/v1/session", authorization, ct);
            using var session = JsonDocument.Parse(sessionJson);
            _selfPuuid = RiotLocalClient.Text(session.RootElement, "puuid");
            if (string.IsNullOrWhiteSpace(_selfPuuid)) return null;
        }

        var json = await GetJsonAsync($"{address}/chat/v4/presences", authorization, ct);
        return _parser.ParsePresencesJson(json, _selfPuuid, DateTimeOffset.UtcNow);
    }

    private async Task<string> GetJsonAsync(string uri, AuthenticationHeaderValue authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = authorization;
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    private void Publish(ValorantParsedFrame frame)
    {
        if (frame.MatchStarted is { } start) MatchStarted?.Invoke(start);
        foreach (var detected in frame.NewEvents) GameEventDetected?.Invoke(detected);
        if (frame.MatchEnded is { } end) MatchEnded?.Invoke(end);
    }

    public async ValueTask DisposeAsync()
    {
        await StopMonitoringAsync();
        _http.Dispose();
    }
}
