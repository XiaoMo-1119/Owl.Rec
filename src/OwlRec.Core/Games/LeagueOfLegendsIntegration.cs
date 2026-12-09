using System.Net.Http;
using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record LeagueParsedFrame(
    bool MatchActive,
    bool GameEnded,
    string? GameEndResult,
    ClipMetadata Metadata,
    List<DetectedGameEvent> NewEvents,
    bool IsTftMode = false
);

public sealed class LeagueEventParser
{
    private readonly HashSet<int> _seenEventIds = [];
    private bool _matchStartedEmitted;
    private bool _gameEndEmitted;

    public void Reset()
    {
        _seenEventIds.Clear();
        _matchStartedEmitted = false;
        _gameEndEmitted = false;
    }

    public LeagueParsedFrame ParseAllGameData(string json, DateTimeOffset timestampUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var activeIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("activePlayer", out var activePlayer))
        {
            TryAddName(activePlayer, "riotIdGameName", activeIdentifiers);
            TryAddName(activePlayer, "riotId", activeIdentifiers);
            TryAddName(activePlayer, "summonerName", activeIdentifiers);
        }

        string? championName = null;
        string? championId = null;
        int kills = 0, deaths = 0, assists = 0;

        var allPlayerIds = new HashSet<string>(activeIdentifiers, StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("allPlayers", out var allPlayers) && allPlayers.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in allPlayers.EnumerateArray())
            {
                TryAddName(p, "riotIdGameName", allPlayerIds);
                TryAddName(p, "riotId", allPlayerIds);
                TryAddName(p, "summonerName", allPlayerIds);

                if (string.IsNullOrEmpty(championName) && IsSelfPlayer(p, activeIdentifiers))
                {
                    championName = p.TryGetProperty("championName", out var champEl) ? champEl.GetString() : null;
                    var rawChamp = p.TryGetProperty("rawChampionName", out var rawEl) ? rawEl.GetString() : null;
                    championId = ExtractChampionId(rawChamp, championName);

                    if (p.TryGetProperty("scores", out var scores))
                    {
                        kills = scores.TryGetProperty("kills", out var k) ? k.GetInt32() : 0;
                        deaths = scores.TryGetProperty("deaths", out var d) ? d.GetInt32() : 0;
                        assists = scores.TryGetProperty("assists", out var a) ? a.GetInt32() : 0;
                    }
                }
            }
        }

        string? gameMode = null;
        double? currentGameTime = null;
        if (root.TryGetProperty("gameData", out var gameData))
        {
            if (gameData.TryGetProperty("gameMode", out var modeEl))
            {
                gameMode = modeEl.GetString();
            }
            if (gameData.TryGetProperty("gameTime", out var gtEl) && gtEl.ValueKind == JsonValueKind.Number)
            {
                currentGameTime = gtEl.GetDouble();
            }
        }

        var isTft = !string.IsNullOrWhiteSpace(gameMode) &&
                    gameMode.StartsWith("TFT", StringComparison.OrdinalIgnoreCase);

        var metadata = new ClipMetadata
        {
            ChampionName = championName,
            ChampionId = championId,
            Kills = kills,
            Deaths = deaths,
            Assists = assists,
            GameMode = gameMode,
            MatchDurationSeconds = currentGameTime
        };

        if (isTft)
        {
            return new LeagueParsedFrame(false, false, null, metadata, [], IsTftMode: true);
        }

        var newEvents = new List<DetectedGameEvent>();
        var gameEnded = false;
        string? gameEndResult = null;
        var hasEvents = false;

        if (root.TryGetProperty("events", out var eventsObj) &&
            eventsObj.TryGetProperty("Events", out var eventsArr) &&
            eventsArr.ValueKind == JsonValueKind.Array)
        {
            hasEvents = eventsArr.GetArrayLength() > 0;
            foreach (var ev in eventsArr.EnumerateArray())
            {
                if (!ev.TryGetProperty("EventID", out var idEl) || !ev.TryGetProperty("EventName", out var nameEl))
                {
                    continue;
                }

                var eventId = idEl.GetInt32();
                if (!_seenEventIds.Add(eventId))
                {
                    continue;
                }

                var eventName = nameEl.GetString() ?? string.Empty;
                double? eventGameTime = ev.TryGetProperty("EventTime", out var etEl) && etEl.ValueKind == JsonValueKind.Number
                    ? etEl.GetDouble()
                    : currentGameTime;
                var eventTimestamp = currentGameTime.HasValue && eventGameTime.HasValue
                    ? timestampUtc.AddSeconds(-Math.Max(0, currentGameTime.Value - eventGameTime.Value))
                    : timestampUtc;

                switch (eventName)
                {
                    case "GameStart":
                        _matchStartedEmitted = true;
                        break;

                    case "ChampionKill":
                        var rawKiller = GetStr(ev, "KillerName");
                        var rawVictim = GetStr(ev, "VictimName");
                        var killer = FormatEntityName(rawKiller, allPlayerIds);
                        var victim = FormatEntityName(rawVictim, allPlayerIds);
                        var assisters = GetStrList(ev, "Assisters");

                        if (MatchesSelf(rawKiller, activeIdentifiers))
                        {
                            var killLabel = string.IsNullOrEmpty(victim) ? "擊殺" : $"擊殺 {victim}";
                            newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Kill, killLabel, eventTimestamp, metadata, eventGameTime));
                        }
                        else if (MatchesSelf(rawVictim, activeIdentifiers))
                        {
                            var deathLabel = string.IsNullOrEmpty(killer) ? "陣亡" : $"陣亡 ({killer})";
                            newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Death, deathLabel, eventTimestamp, metadata, eventGameTime));
                        }
                        else if (assisters.Any(a => MatchesSelf(a, activeIdentifiers)))
                        {
                            var assistLabel = string.IsNullOrEmpty(victim) ? "助攻" : $"助攻 ({victim})";
                            newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Assist, assistLabel, eventTimestamp, metadata, eventGameTime));
                        }
                        break;

                    case "Multikill":
                        var mkKiller = GetStr(ev, "KillerName");
                        var streak = ev.TryGetProperty("KillStreak", out var ks) ? ks.GetInt32() : 2;
                        if (MatchesSelf(mkKiller, activeIdentifiers))
                        {
                            var label = streak switch
                            {
                                2 => "雙殺",
                                3 => "三殺",
                                4 => "四殺",
                                5 => "五殺 PENTA",
                                _ => $"{streak} 連殺"
                            };
                            newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Multikill, label, eventTimestamp, metadata, eventGameTime));
                        }
                        break;

                    case "DragonKill":
                    case "BaronKill":
                    case "HeraldKill":
                    case "HordeKill":
                        var objKiller = GetStr(ev, "KillerName");
                        if (MatchesSelf(objKiller, activeIdentifiers))
                        {
                            var stolen = ev.TryGetProperty("Stolen", out var st) && st.GetString()?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
                            var objName = eventName switch
                            {
                                "DragonKill" => "飛龍",
                                "BaronKill" => "巴龍",
                                "HeraldKill" => "預示者",
                                _ => "虛空幼蟲"
                            };
                            var label = stolen ? $"搶下{objName}" : $"擊殺{objName}";
                            newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Objective, label, eventTimestamp, metadata, eventGameTime));
                        }
                        break;

                    case "GameEnd":
                        if (!_gameEndEmitted)
                        {
                            _gameEndEmitted = true;
                            gameEnded = true;
                            gameEndResult = GetStr(ev, "Result");
                            metadata.Result = gameEndResult;
                            if (string.Equals(gameEndResult, "Win", StringComparison.OrdinalIgnoreCase))
                            {
                                newEvents.Add(new DetectedGameEvent("lol", TimelineEventType.Victory, "遊戲勝利",
                                    eventTimestamp, metadata, eventGameTime));
                            }
                            if (eventGameTime.HasValue)
                            {
                                metadata.MatchDurationSeconds = Math.Max(0, eventGameTime.Value);
                            }
                        }
                        break;
                }
            }
        }

        var matchActive = _matchStartedEmitted || hasEvents || !string.IsNullOrEmpty(championName);
        return new LeagueParsedFrame(matchActive, gameEnded, gameEndResult, metadata, newEvents);
    }

    private static void TryAddName(JsonElement obj, string prop, ISet<string> set)
    {
        if (obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var val = el.GetString();
            if (!string.IsNullOrWhiteSpace(val))
            {
                set.Add(val);
                var hashIdx = val.IndexOf('#');
                if (hashIdx > 0)
                {
                    set.Add(val[..hashIdx]);
                }
            }
        }
    }

    private static bool IsSelfPlayer(JsonElement player, IReadOnlySet<string> selfIds)
    {
        return MatchesSelf(GetStr(player, "riotIdGameName"), selfIds) ||
               MatchesSelf(GetStr(player, "riotId"), selfIds) ||
               MatchesSelf(GetStr(player, "summonerName"), selfIds);
    }

    private static bool MatchesSelf(string? candidate, IReadOnlySet<string> selfIds)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (selfIds.Contains(candidate)) return true;
        var hashIdx = candidate.IndexOf('#');
        return hashIdx > 0 && selfIds.Contains(candidate[..hashIdx]);
    }

    private static string? ExtractChampionId(string? rawChampionName, string? championName)
    {
        if (!string.IsNullOrWhiteSpace(rawChampionName))
        {
            const string prefix = "game_character_displayname_";
            var id = rawChampionName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? rawChampionName[prefix.Length..]
                : rawChampionName;
            if (!string.IsNullOrWhiteSpace(id))
            {
                return id.Trim();
            }
        }

        if (!string.IsNullOrWhiteSpace(championName) && championName.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == ' ' || c == '\'')))
        {
            return new string(championName.Where(char.IsLetterOrDigit).ToArray());
        }

        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex TurretP0Regex =
        new(@"_P0(?:_|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex InternalTurretRegex =
        new(@"^(?:Turret_|(?:Order|Chaos)Turret(?:Shrine|_))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex InternalInhibRegex =
        new(@"^(?:Barracks_|Inhibitor_|Inhib_)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex InternalMinionRegex =
        new(@"^(?:Minion_|(?:Order|Chaos|Super|Cannon)Minion(?:_|\d))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex InternalEntityIdRegex =
        new(@"(?:^(?:Turret|Minion|SRU|HA_AP|TFT\d*|Barracks|Inhibitor|Inhib|Nexus|OrderTurret|ChaosTurret|Cherry|Strawberry|Kiwi|NPC|Monster|Creep)_|(?:_L\d+_P\d+|_\d{5,}))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string FormatEntityName(string? rawName, IReadOnlySet<string>? knownPlayerIds = null)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return string.Empty;
        var s = rawName.Trim();

        if (knownPlayerIds is not null && MatchesSelf(s, knownPlayerIds))
        {
            return s;
        }

        if (InternalTurretRegex.IsMatch(s))
        {
            if (s.Contains("Shrine", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("Fountain", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("Obelisk", StringComparison.OrdinalIgnoreCase) ||
                TurretP0Regex.IsMatch(s))
            {
                return "溫泉防禦塔";
            }
            return "防禦塔";
        }

        if (InternalMinionRegex.IsMatch(s))
        {
            return "小兵";
        }

        if (InternalInhibRegex.IsMatch(s))
        {
            return "兵營";
        }

        if (s.StartsWith("Nexus_", StringComparison.OrdinalIgnoreCase))
        {
            return "主堡";
        }

        if (s.StartsWith("SRU_", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("HA_AP_", StringComparison.OrdinalIgnoreCase))
        {
            if (s.Contains("Baron", StringComparison.OrdinalIgnoreCase)) return "巴龍";
            if (s.Contains("Dragon", StringComparison.OrdinalIgnoreCase)) return "飛龍";
            if (s.Contains("Herald", StringComparison.OrdinalIgnoreCase)) return "預示者";
            if (s.Contains("Horde", StringComparison.OrdinalIgnoreCase)) return "虛空幼蟲";
            if (s.Contains("Atakhan", StringComparison.OrdinalIgnoreCase)) return "亞塔坎";
            if (s.Contains("Red", StringComparison.OrdinalIgnoreCase)) return "紅 Buff";
            if (s.Contains("Blue", StringComparison.OrdinalIgnoreCase)) return "藍 Buff";
            if (s.Contains("Rift", StringComparison.OrdinalIgnoreCase) && s.Contains("Crab", StringComparison.OrdinalIgnoreCase)) return "河道迅捷蟹";
            return "野怪";
        }

        if (InternalEntityIdRegex.IsMatch(s))
        {
            return "中立單位";
        }

        return s;
    }

    private static string GetStr(JsonElement el, string prop)
    {
        return el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;
    }

    private static List<string> GetStrList(JsonElement el, string prop)
    {
        var list = new List<string>();
        if (el.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                {
                    list.Add(s);
                }
            }
        }
        return list;
    }
}

public sealed class LeagueOfLegendsIntegration : IGameIntegration
{
    private const string EndpointUrl = "https://127.0.0.1:2999/liveclientdata/allgamedata";
    private readonly HttpClient _http;
    private readonly LeagueEventParser _parser = new();
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private bool _inMatch;
    private bool _probeTftOnly;
    private bool _tftDetected;
    private volatile ClipMetadata? _latestMetadata;

    public string GameId => "lol";
    internal ClipMetadata? LatestMetadata => _latestMetadata;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;
    public event Action<string?>? TftModeDetected;

    public LeagueOfLegendsIntegration() : this(new HttpClient(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (req, _, _, _) =>
            req.RequestUri is not null &&
            req.RequestUri.Host == "127.0.0.1" &&
            req.RequestUri.Port == 2999
    }) { Timeout = TimeSpan.FromSeconds(2) })
    {
    }

    internal LeagueOfLegendsIntegration(HttpClient http) => _http = http;

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default) =>
        StartMonitoringAsync(processId, executablePath: null, probeTftOnly: false, ct);

    internal Task StartMonitoringAsync(int processId, string? executablePath, bool probeTftOnly = false, CancellationToken ct = default)
    {
        _parser.Reset();
        _inMatch = false;
        _probeTftOnly = probeTftOnly;
        _tftDetected = false;
        _latestMetadata = null;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _pollTask = Task.Run(() => PollLoopAsync(processId, executablePath, _cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopMonitoringAsync()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            if (_pollTask is not null)
            {
                try { await _pollTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _cts.Dispose();
            _cts = null;
            _pollTask = null;
        }

        if (_inMatch)
        {
            _inMatch = false;
            MatchEnded?.Invoke(new MatchResultInfo(
                GameId,
                "英雄聯盟",
                BuildMatchTitle(_latestMetadata),
                _latestMetadata,
                DateTimeOffset.UtcNow,
                _latestMetadata?.MatchDurationSeconds));
        }
    }

    internal async Task PollLoopAsync(int processId, string? executablePath, CancellationToken ct)
    {
        var logDirectories = ResolveR3dLogDirectories(executablePath);
        var tail = new RiotLogTail(processId);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var json = await _http.GetStringAsync(EndpointUrl, ct);
                var now = DateTimeOffset.UtcNow;
                var frame = _parser.ParseAllGameData(json, now);

                if (frame.IsTftMode)
                {
                    if (!_tftDetected)
                    {
                        _tftDetected = true;
                        TftModeDetected?.Invoke(frame.Metadata.GameMode);
                    }
                    break;
                }

                if (!_probeTftOnly)
                {
                    _latestMetadata = frame.Metadata;
                    var attachedAfterMatch = frame.GameEnded && !_inMatch;

                    if (frame.MatchActive && !_inMatch)
                    {
                        _inMatch = true;
                        MatchStarted?.Invoke(new MatchInfo(
                            GameId,
                            "英雄聯盟",
                            BuildMatchTitle(frame.Metadata),
                            frame.Metadata,
                            now,
                            frame.Metadata.MatchDurationSeconds));
                    }

                    foreach (var ev in frame.NewEvents)
                    {
                        GameEventDetected?.Invoke(ev with { SuppressNotification = attachedAfterMatch });
                    }

                    if (frame.GameEnded && _inMatch)
                    {
                        _inMatch = false;
                        MatchEnded?.Invoke(new MatchResultInfo(
                            GameId,
                            "英雄聯盟",
                            BuildMatchTitle(frame.Metadata),
                            frame.Metadata,
                            now,
                            frame.Metadata.MatchDurationSeconds));
                        // The endpoint keeps serving this match's full event history after GameEnd.
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // API unavailable between client lobby and loading screen; probe latest r3dlog for early TFT detection.
                if (!_tftDetected)
                {
                    var latestLog = FindLatestR3dLog(logDirectories);
                    var foundTft = false;
                    await tail.ReadNewLinesAsync(latestLog, line =>
                    {
                        if (!foundTft && LooksLikeTftLogLine(line))
                        {
                            foundTft = true;
                        }
                    }, ct);

                    if (foundTft)
                    {
                        _tftDetected = true;
                        TftModeDetected?.Invoke("TFT");
                        break;
                    }
                }
            }

            try
            {
                await Task.Delay(_inMatch ? 1500 : 750, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static bool LooksLikeTftLogLine(string line) =>
        line.Contains("Map22", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Teamfight Tactics", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("GameMode: TFT", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("gameMode=TFT", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Mutator: TFT", StringComparison.OrdinalIgnoreCase);

    private static string[] ResolveR3dLogDirectories(string? executablePath)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = Path.GetDirectoryName(executablePath);
        for (var i = 0; i < 4 && !string.IsNullOrEmpty(current); i++)
        {
            dirs.Add(Path.Combine(current, "Logs", "GameLogs"));
            dirs.Add(Path.Combine(current, "Logs"));
            current = Path.GetDirectoryName(current);
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            dirs.Add(Path.Combine(drive.RootDirectory.FullName, "Riot Games", "League of Legends", "Logs", "GameLogs"));
        }

        return dirs.ToArray();
    }

    private static FileInfo? FindLatestR3dLog(IEnumerable<string> directories)
    {
        FileInfo? newest = null;
        foreach (var dir in directories)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*r3dlog.txt", SearchOption.AllDirectories))
                {
                    if (newest is null || file.LastWriteTimeUtc > newest.LastWriteTimeUtc)
                    {
                        newest = file;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return newest;
    }

    private static string BuildMatchTitle(ClipMetadata? meta)
    {
        if (meta is null || string.IsNullOrWhiteSpace(meta.ChampionName))
        {
            return $"英雄聯盟 對局 {DateTimeOffset.Now:MM/dd HH:mm}";
        }

        var resultTag = meta.Result switch
        {
            "Win" => "勝利",
            "Lose" => "敗北",
            _ => string.Empty
        };

        var kda = $"{meta.Kills ?? 0}/{meta.Deaths ?? 0}/{meta.Assists ?? 0}";
        return string.IsNullOrEmpty(resultTag)
            ? $"{meta.ChampionName} ({kda})"
            : $"{meta.ChampionName} · {resultTag} ({kda})";
    }

    public async ValueTask DisposeAsync()
    {
        await StopMonitoringAsync();
        _http.Dispose();
    }
}
