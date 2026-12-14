using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record Cs2ParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class Cs2EventParser
{
    internal const string Id = "cs2";
    internal const string Name = "Counter-Strike 2";
    private const RegexOptions HudOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex HudMatchVictory = new(@"\bMATCH\s+VICTORY\b|比賽[勝胜]利|對局[勝胜]利", HudOptions);
    private static readonly Regex HudMatchDefeat = new(@"\bMATCH\s+DEFEAT\b|比賽落[敗败]|對局落[敗败]|戰[敗败]", HudOptions);
    private static readonly Regex HudAce = new(@"\bACE\b|五[殺杀]", HudOptions);
    private static readonly Regex HudMvp = new(@"\bMVP\b|最有價值玩家", HudOptions);
    private static readonly Regex HudBombPlanted = new(@"\bBOMB\s+HAS\s+BEEN\s+PLANTED\b|炸[彈弹]已(?:安[置装]|部署)", HudOptions);
    private static readonly Regex HudBombDefused = new(@"\bBOMB\s+HAS\s+BEEN\s+DEFUSED\b|炸[彈弹]已被?拆除", HudOptions);
    private static readonly Regex HudRoundResult = new(@"\b(?:COUNTER-TERRORISTS|TERRORISTS)\s+WIN\b|反恐小[組组][獲获][勝胜]|恐怖[份分]子[獲获][勝胜]", HudOptions);
    private static readonly Regex HudMatchPoint = new(@"\bMATCH\s+POINT\b|[賽赛][點点]", HudOptions);

    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private string? _mapName;
    private string? _mode;
    private string? _playerTeam;
    private int _lastRound = -1;
    private string? _lastRoundPhase;
    private string? _lastBombState;
    private bool _roundEndEmitted;
    private bool _openingConfirmed;
    private bool _gsiPhaseKnown;
    private bool _sawWarmup;
    private int _prevKills;
    private int _prevDeaths;
    private int _prevAssists;
    private int _prevMvps;
    private int _prevRoundKills;
    private int _prevRoundKillHs;

    public Cs2ParsedFrame ParseGsiJson(string json, DateTimeOffset timestampUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseGsiSnapshot(doc.RootElement, timestampUtc);
        }
        catch (JsonException)
        {
            return new Cs2ParsedFrame(null, [], null);
        }
    }

    internal Cs2ParsedFrame ParseGsiSnapshot(JsonElement root, DateTimeOffset timestampUtc)
    {
        try
        {
            var provider = RiotLocalClient.Property(root, "provider");
            var map = RiotLocalClient.Property(root, "map");
            var round = RiotLocalClient.Property(root, "round");
            var player = RiotLocalClient.Property(root, "player");
            var state = RiotLocalClient.Property(player, "state");
            var matchStats = RiotLocalClient.Property(player, "match_stats");

            var providerSteamId = RiotLocalClient.Text(provider, "steamid");
            var playerSteamId = RiotLocalClient.Text(player, "steamid");
            var isLocalPlayer = string.IsNullOrWhiteSpace(providerSteamId) ||
                                string.IsNullOrWhiteSpace(playerSteamId) ||
                                string.Equals(providerSteamId, playerSteamId, StringComparison.OrdinalIgnoreCase);

            var mapName = RiotLocalClient.Text(map, "name");
            var mode = RiotLocalClient.Text(map, "mode");
            var mapPhase = RiotLocalClient.Text(map, "phase");
            var roundNum = RiotLocalClient.Integer(map, "round");
            var roundPhase = RiotLocalClient.Text(round, "phase");
            var bombState = RiotLocalClient.Text(round, "bomb");
            var winTeam = RiotLocalClient.Text(round, "win_team");

            bool Phase(string value) => string.Equals(mapPhase, value, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(mapName) && string.IsNullOrWhiteSpace(mapPhase) &&
                !string.IsNullOrWhiteSpace(RiotLocalClient.Text(
                    RiotLocalClient.Property(RiotLocalClient.Property(root, "previously"), "map"), "name")))
            {
                // GSI is a full snapshot; the previous map disappeared. This is an
                // interrupted recording, not proof of the competitive match result.
                _sawWarmup = false;
                _gsiPhaseKnown = true;
                return new Cs2ParsedFrame(null, [], AbandonGsiMatch(timestampUtc));
            }
            if (Phase("warmup"))
            {
                // Round-over/win_team can be present during warmup. Never treat it as a live round.
                _sawWarmup = true;
                _gsiPhaseKnown = true;
                return new Cs2ParsedFrame(null, [], AbandonGsiMatch(timestampUtc));
            }
            if (_matchStartUtc.HasValue && !string.IsNullOrWhiteSpace(_mapName) &&
                !string.IsNullOrWhiteSpace(mapName) && !string.Equals(mapName, _mapName, StringComparison.OrdinalIgnoreCase))
            {
                // The previous map disappeared without a final score. Do not attach
                // the new map's result to that abandoned session.
                _sawWarmup = false;
                return new Cs2ParsedFrame(null, [], AbandonGsiMatch(timestampUtc));
            }
            if (!Phase("live") && !Phase("gameover")) return new Cs2ParsedFrame(null, [], null);
            _gsiPhaseKnown = true;
            if (Phase("gameover") && !_matchStartUtc.HasValue)
            {
                _sawWarmup = false;
                return new Cs2ParsedFrame(null, [], null);
            }
            if (!string.IsNullOrWhiteSpace(mapName)) _mapName = mapName;
            if (!string.IsNullOrWhiteSpace(mode)) _mode = mode;

            if (isLocalPlayer)
            {
                var team = RiotLocalClient.Text(player, "team");
                if (!string.IsNullOrWhiteSpace(team)) _playerTeam = team;
            }

            if (roundNum.HasValue && roundNum.Value != _lastRound)
            {
                if (_lastRound > 0 && roundNum.Value < _lastRound)
                {
                    ResetMatchCounters();
                }
                _lastRound = roundNum.Value;
                _lastBombState = null;
                _roundEndEmitted = false;
                _prevRoundKills = 0;
                _prevRoundKillHs = 0;
            }

            if (!string.Equals(roundPhase, _lastRoundPhase, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(roundPhase, "freezetime", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(roundPhase, "live", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(_lastRoundPhase, "over", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastBombState = null;
                        _roundEndEmitted = false;
                        _prevRoundKills = 0;
                        _prevRoundKillHs = 0;
                    }
                }
                _lastRoundPhase = roundPhase;
            }

            var events = new List<DetectedGameEvent>();
            MatchInfo? started = null;
            MatchResultInfo? ended = null;

            if (string.Equals(mapPhase, "live", StringComparison.OrdinalIgnoreCase))
            {
                // A live heartbeat in round 8 proves gameplay, not the start of this match.
                var opening = roundNum == 0 && !string.IsNullOrWhiteSpace(providerSteamId) &&
                    string.Equals(providerSteamId, playerSteamId, StringComparison.OrdinalIgnoreCase) &&
                    (_playerTeam is "CT" or "T") &&
                    (_sawWarmup || string.Equals(roundPhase, "freezetime", StringComparison.OrdinalIgnoreCase));
                started = EnsureMatchStarted(timestampUtc, opening);
                _sawWarmup = false;
            }

            var isLiveOrRoundOver = string.Equals(mapPhase, "live", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(mapPhase, "gameover", StringComparison.OrdinalIgnoreCase);

            if (isLiveOrRoundOver && isLocalPlayer)
            {
                var kills = RiotLocalClient.Integer(matchStats, "kills") ?? _prevKills;
                var deaths = RiotLocalClient.Integer(matchStats, "deaths") ?? _prevDeaths;
                var assists = RiotLocalClient.Integer(matchStats, "assists") ?? _prevAssists;
                var mvps = RiotLocalClient.Integer(matchStats, "mvps") ?? _prevMvps;
                var roundKills = RiotLocalClient.Integer(state, "round_kills") ?? _prevRoundKills;
                var roundKillHs = RiotLocalClient.Integer(state, "round_killhs") ?? _prevRoundKillHs;

                var killDelta = Math.Max(0, roundKills > _prevRoundKills ? roundKills - _prevRoundKills : kills - _prevKills);
                var hsDelta = Math.Max(0, roundKillHs - _prevRoundKillHs);
                var deathDelta = Math.Max(0, deaths - _prevDeaths);
                var assistDelta = Math.Max(0, assists - _prevAssists);
                var mvpDelta = Math.Max(0, mvps - _prevMvps);

                _prevKills = Math.Max(_prevKills, kills);
                _prevDeaths = Math.Max(_prevDeaths, deaths);
                _prevAssists = Math.Max(_prevAssists, assists);
                _prevMvps = Math.Max(_prevMvps, mvps);
                _prevRoundKills = Math.Max(_prevRoundKills, roundKills);
                _prevRoundKillHs = Math.Max(_prevRoundKillHs, roundKillHs);

                if (killDelta > 0)
                {
                    var killLabel = hsDelta > 0 ? "爆頭擊殺" : "擊殺敵人";
                    events.Add(BuildEvent(TimelineEventType.Kill, killLabel, timestampUtc));

                    if (roundKills >= 2)
                    {
                        var mkLabel = roundKills switch
                        {
                            2 => "雙殺",
                            3 => "三殺",
                            4 => "四殺 4K",
                            >= 5 => "五殺 ACE",
                            _ => $"{roundKills} 連殺"
                        };
                        events.Add(BuildEvent(TimelineEventType.Multikill, mkLabel, timestampUtc));
                    }
                }

                if (deathDelta > 0)
                {
                    events.Add(BuildEvent(TimelineEventType.Death, "陣亡", timestampUtc));
                }

                if (assistDelta > 0)
                {
                    events.Add(BuildEvent(TimelineEventType.Assist, "助攻", timestampUtc));
                }

                if (mvpDelta > 0)
                {
                    events.Add(BuildEvent(TimelineEventType.Objective, "回合 MVP", timestampUtc));
                }
            }

            if (isLiveOrRoundOver && !string.IsNullOrWhiteSpace(bombState) &&
                !string.Equals(bombState, _lastBombState, StringComparison.OrdinalIgnoreCase))
            {
                _lastBombState = bombState;
                if (string.Equals(bombState, "planted", StringComparison.OrdinalIgnoreCase))
                {
                    events.Add(BuildEvent(TimelineEventType.Objective, "安裝 C4", timestampUtc));
                }
                else if (string.Equals(bombState, "defused", StringComparison.OrdinalIgnoreCase))
                {
                    events.Add(BuildEvent(TimelineEventType.Objective, "拆除 C4", timestampUtc));
                }
            }

            if (string.Equals(roundPhase, "over", StringComparison.OrdinalIgnoreCase) &&
                !_roundEndEmitted &&
                !string.IsNullOrWhiteSpace(winTeam) &&
                !string.IsNullOrWhiteSpace(_playerTeam))
            {
                _roundEndEmitted = true;
                var wonRound = string.Equals(winTeam, _playerTeam, StringComparison.OrdinalIgnoreCase);
                events.Add(BuildEvent(
                    wonRound ? TimelineEventType.Objective : TimelineEventType.Death,
                    wonRound ? "回合勝利" : "回合失利",
                    timestampUtc));
            }

            if (string.Equals(mapPhase, "gameover", StringComparison.OrdinalIgnoreCase))
            {
                var ctScore = RiotLocalClient.Integer(RiotLocalClient.Property(map, "team_ct"), "score");
                var tScore = RiotLocalClient.Integer(RiotLocalClient.Property(map, "team_t"), "score");
                string? result = null;
                if (ctScore.HasValue && tScore.HasValue && !string.IsNullOrWhiteSpace(_playerTeam))
                {
                    if (ctScore.Value == tScore.Value)
                    {
                        result = "Tie";
                    }
                    else
                    {
                        var ctWon = ctScore.Value > tScore.Value;
                        var playerCt = _playerTeam.Equals("CT", StringComparison.OrdinalIgnoreCase);
                        result = (ctWon == playerCt) ? "Win" : "Lose";
                    }
                }
                if (result == "Win")
                {
                    events.Add(BuildEvent(TimelineEventType.Objective, "對局勝利", timestampUtc));
                }
                ended = EndMatch(timestampUtc, result, completed: true);
            }

            return new Cs2ParsedFrame(started, events, ended);
        }
        catch (JsonException)
        {
            return new Cs2ParsedFrame(null, [], null);
        }
    }

    public Cs2ParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text) || (_gsiPhaseKnown && !_matchStartUtc.HasValue))
            return new Cs2ParsedFrame(null, [], null);

        var events = new List<DetectedGameEvent>();
        MatchInfo? started = null;
        MatchResultInfo? ended = null;

        if (!_gsiPhaseKnown && !_matchStartUtc.HasValue && (HudMatchVictory.IsMatch(text) || HudMatchDefeat.IsMatch(text)))
            return new Cs2ParsedFrame(null, [], null);

        if (!_gsiPhaseKnown && HudMatchVictory.IsMatch(text) && AllowEvent("matchEnd", timestampUtc, 20))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "對局勝利", timestampUtc));
            ended = EndMatch(timestampUtc, "Win", completed: true);
            return new Cs2ParsedFrame(started, events, ended);
        }

        if (!_gsiPhaseKnown && HudMatchDefeat.IsMatch(text) && AllowEvent("matchEnd", timestampUtc, 20))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Death, "對局落敗", timestampUtc));
            ended = EndMatch(timestampUtc, "Lose", completed: true);
            return new Cs2ParsedFrame(started, events, ended);
        }

        if (HudAce.IsMatch(text) && AllowEvent("ace", timestampUtc, 15))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Multikill, "五殺 ACE", timestampUtc));
        }

        if (HudMvp.IsMatch(text) && AllowEvent("mvp", timestampUtc, 15))
        {
            _prevMvps++;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "回合 MVP", timestampUtc));
        }

        if (HudBombDefused.IsMatch(text) && AllowEvent("bombDefuse", timestampUtc, 15))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "拆除 C4", timestampUtc));
        }
        else if (HudBombPlanted.IsMatch(text) && AllowEvent("bombPlant", timestampUtc, 15))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "安裝 C4", timestampUtc));
        }

        if (HudMatchPoint.IsMatch(text) && AllowEvent("matchPoint", timestampUtc, 30))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "賽點", timestampUtc));
        }
        else if (HudRoundResult.IsMatch(text) && AllowEvent("round", timestampUtc, 12))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "回合結算", timestampUtc));
        }

        return new Cs2ParsedFrame(started, events, ended);
    }

    public MatchResultInfo? EndMatch(DateTimeOffset now, string? result = null, bool completed = false)
    {
        if (!_matchStartUtc.HasValue) return null;
        var meta = BuildMetadata(now);
        meta.Result = result ?? meta.Result;
        var title = string.IsNullOrWhiteSpace(_mapName)
            ? Name
            : result switch
            {
                "Win" => $"CS2 · {_mapName} 勝利",
                "Lose" => $"CS2 · {_mapName} 落敗",
                _ => $"CS2 · {_mapName}"
            };

        var estimated = !completed || !_openingConfirmed;
        ResetMatchCounters();
        _matchStartUtc = null;
        _openingConfirmed = false;
        _playerTeam = null;
        _mapName = null;
        _mode = null;
        _cooldowns.Clear();
        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds)
            { IsEstimatedBoundary = estimated };
    }

    private MatchResultInfo? AbandonGsiMatch(DateTimeOffset now)
    {
        var wasConfirmed = _openingConfirmed;
        var end = EndMatch(now);
        return end is null ? null : end with { IsAbandonedBoundary = wasConfirmed };
    }

    private void ResetMatchCounters()
    {
        _lastRound = -1;
        _lastRoundPhase = null;
        _lastBombState = null;
        _roundEndEmitted = false;
        _prevKills = 0;
        _prevDeaths = 0;
        _prevAssists = 0;
        _prevMvps = 0;
        _prevRoundKills = 0;
        _prevRoundKillHs = 0;
    }

    private MatchInfo? EnsureMatchStarted(DateTimeOffset now, bool confirmed = false)
    {
        if (_matchStartUtc.HasValue && (_openingConfirmed || !confirmed)) return null;
        _openingConfirmed = confirmed;
        _matchStartUtc = now;
        var title = string.IsNullOrWhiteSpace(_mapName) ? Name : $"CS2 · {_mapName}";
        return new MatchInfo(Id, Name, title, BuildMetadata(now), now, 0) { IsEstimatedBoundary = !confirmed };
    }

    private bool AllowEvent(string key, DateTimeOffset now, double cooldownSeconds)
    {
        if (_cooldowns.TryGetValue(key, out var last) && (now - last).TotalSeconds < cooldownSeconds)
        {
            return false;
        }
        _cooldowns[key] = now;
        return true;
    }

    private ClipMetadata BuildMetadata(DateTimeOffset now) => new()
    {
        GameMode = _mode,
        MissionName = _mapName,
        Kills = _prevKills > 0 ? _prevKills : null,
        Deaths = _prevDeaths > 0 ? _prevDeaths : null,
        Assists = _prevAssists > 0 ? _prevAssists : null,
        MatchDurationSeconds = _matchStartUtc is { } start ? Math.Max(0, (now - start).TotalSeconds) : null
    };

    private DetectedGameEvent BuildEvent(TimelineEventType type, string label, DateTimeOffset now)
    {
        var meta = BuildMetadata(now);
        return new DetectedGameEvent(Id, type, label, now, meta, meta.MatchDurationSeconds);
    }
}

public sealed class Cs2Integration : IGameIntegration
{
    internal const int GsiPort = 41928;
    internal const string GsiToken = "owlrec-cs2-gsi";
    private static readonly TimeSpan GsiStartupGrace = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan GsiTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HudPollInterval = TimeSpan.FromMilliseconds(950);

    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.20, 0.08, 0.60, 0.30), // Top-center round win / bomb / MVP / victory banner
        new NormalizedRect(0.22, 0.56, 0.56, 0.26)  // Lower-center elimination / match point feed
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly RiotMonitoringTask _ocrMonitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: HudRegions.Count, preferNativeResolution: true);
    private Cs2EventParser _parser = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _httpCts;
    private Task? _httpTask;
    private long _lastGsiPacketTimestamp;
    private bool _disposed;

    public string GameId => Cs2EventParser.Id;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default) =>
        StartMonitoringAsync(processId, executablePath: null, ct);

    internal async Task StartMonitoringAsync(int processId, string? executablePath, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_disposed) return;
            await StopMonitoringCoreAsync();

            TryEnsureGsiConfigFile(executablePath);

            _parser = new Cs2EventParser();
            _ocr.Reset();
            Volatile.Write(ref _lastGsiPacketTimestamp, 0);

            StartGsiListener();
            var listening = _listener is not null;
            _ocrMonitor.Start(token => PollOcrFallbackAsync(processId, listening, token), ct);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopMonitoringAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            await StopMonitoringCoreAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopMonitoringCoreAsync()
    {
        try
        {
            if (_httpCts is not null)
            {
                _httpCts.Cancel();
            }
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            _listener = null;
            if (_httpTask is not null)
            {
                try { await _httpTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                _httpTask = null;
            }
            _httpCts?.Dispose();
            _httpCts = null;

            await _ocrMonitor.StopAsync();
        }
        finally
        {
            _ocr.ReleaseCaptureResources();
        }

        if (_parser.EndMatch(DateTimeOffset.UtcNow, completed: false) is { } end)
        {
            MatchEnded?.Invoke(end);
        }
    }

    internal static bool TryEnsureGsiConfigFile(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;

        try
        {
            var dir = Path.GetDirectoryName(executablePath);
            string? cfgDir = null;
            for (var i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
            {
                var candidate = Path.Combine(dir, "csgo", "cfg");
                if (Directory.Exists(candidate))
                {
                    cfgDir = candidate;
                    break;
                }
                var nestedCandidate = Path.Combine(dir, "game", "csgo", "cfg");
                if (Directory.Exists(nestedCandidate))
                {
                    cfgDir = nestedCandidate;
                    break;
                }
                dir = Path.GetDirectoryName(dir);
            }

            if (cfgDir is null) return false;

            var cfgPath = Path.Combine(cfgDir, "gamestate_integration_owlrec.cfg");
            var desired = $$"""
                "Owl.Rec CS2 Integration v1"
                {
                    "uri"           "http://127.0.0.1:{{GsiPort}}/"
                    "timeout"       "5.0"
                    "buffer"        "0.1"
                    "throttle"      "0.2"
                    "heartbeat"     "5.0"
                    "auth"
                    {
                        "token"     "{{GsiToken}}"
                    }
                    "data"
                    {
                        "provider"              "1"
                        "map"                   "1"
                        "round"                 "1"
                        "player_id"             "1"
                        "player_state"          "1"
                        "player_match_stats"    "1"
                    }
                }
                """;

            if (File.Exists(cfgPath) && string.Equals(File.ReadAllText(cfgPath), desired, StringComparison.Ordinal))
            {
                return true;
            }

            File.WriteAllText(cfgPath, desired, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartGsiListener()
    {
        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add($"http://127.0.0.1:{GsiPort}/");
            listener.Start();
            _listener = listener;
            _httpCts = new CancellationTokenSource();
            var token = _httpCts.Token;
            _httpTask = Task.Run(() => ListenGsiAsync(listener, token), CancellationToken.None);
        }
        catch
        {
            try { listener.Close(); } catch { }
            _listener = null;
        }
    }

    private async Task ListenGsiAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync().WaitAsync(ct);
                await HandleGsiContextAsync(ctx, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch { }
        }
    }

    private async Task HandleGsiContextAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            using var packet = await ReadGsiPacketAsync(ctx.Request, ct);
            var receivedUtc = DateTimeOffset.UtcNow;
            if (packet is not null) Volatile.Write(ref _lastGsiPacketTimestamp, Stopwatch.GetTimestamp());

            // Acknowledge receipt before event subscribers can start recording or saving clips.
            try
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.Close();
            }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            if (packet is not null)
            {
                lock (_emitGate)
                {
                    if (!ct.IsCancellationRequested)
                        EmitFrame(_parser.ParseGsiSnapshot(packet.RootElement, receivedUtc));
                }
            }
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static async Task<JsonDocument?> ReadGsiPacketAsync(HttpListenerRequest request, CancellationToken ct)
    {
        if (request.HttpMethod != "POST") return null;
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            var packet = JsonDocument.Parse(body);
            var auth = RiotLocalClient.Property(packet.RootElement, "auth");
            var token = RiotLocalClient.Text(auth, "token");
            if (string.IsNullOrWhiteSpace(token) || string.Equals(token, GsiToken, StringComparison.Ordinal))
                return packet;
            packet.Dispose();
        }
        catch (JsonException) { }
        return null;
    }

    internal static bool ShouldScanHud(bool listening, TimeSpan sinceMonitoringStarted, TimeSpan? sinceLastPacket) =>
        sinceLastPacket is { } age ? age >= GsiTimeout : !listening || sinceMonitoringStarted >= GsiStartupGrace;

    private async Task PollOcrFallbackAsync(int processId, bool listening, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var ocrInUse = false;

        bool HudNeeded()
        {
            var lastPacket = Volatile.Read(ref _lastGsiPacketTimestamp);
            var now = Stopwatch.GetTimestamp();
            return ShouldScanHud(listening, Stopwatch.GetElapsedTime(started, now),
                lastPacket != 0 ? Stopwatch.GetElapsedTime(lastPacket, now) : null);
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (HudNeeded())
                {
                    ocrInUse = true;
                    var hudTexts = await _ocr.ScanProcessRegionsAsync(processId, HudRegions, ct);
                    if (hudTexts.Count > 0)
                    {
                        lock (_emitGate)
                        {
                            // A GSI packet may arrive while Windows OCR is awaiting recognition.
                            if (HudNeeded())
                            {
                                var capturedUtc = DateTimeOffset.UtcNow;
                                foreach (var hudText in hudTexts)
                                    EmitFrame(_parser.ParseHudText(hudText, capturedUtc));
                            }
                        }
                    }
                }
                else if (ocrInUse)
                {
                    _ocr.ReleaseCaptureResources();
                    ocrInUse = false;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

            try
            {
                await Task.Delay(HudPollInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private readonly object _emitGate = new();

    // The parser emits each actual transition once (and can upgrade an estimated
    // opening). Keep parse and delivery in order across the GSI and OCR readers.
    private void EmitFrame(Cs2ParsedFrame frame)
    {
        if (frame.MatchStarted is not null) MatchStarted?.Invoke(frame.MatchStarted);
        foreach (var ev in frame.NewEvents) GameEventDetected?.Invoke(ev);
        if (frame.MatchEnded is not null) MatchEnded?.Invoke(frame.MatchEnded);
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await StopMonitoringCoreAsync();
            }
            finally
            {
                _ocr.Dispose();
            }
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }
    }
}
