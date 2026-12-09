using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record ApexParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class ApexEventParser
{
    internal const string Id = "apex_legends";
    internal const string Name = "Apex Legends";
    private const RegexOptions HudOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex PreMatchChampionBanner = new(
        @"\bTHIS\s+IS\s+YOUR\s+CHAMPION\b|\bCHAMPION\s+SQUAD\b|目前冠[軍军]|冠[軍军]小[隊队]|捍[衛卫]者小[隊队]",
        HudOptions);

    private static readonly Regex ChampionBanner = new(
        @"\bYOU\s+ARE\s+THE\s+APEX\s+CHAMPIONS?\b|\bAPEX\s+CHAMPIONS?\b|你是\s*(?:APEX\s*)?冠[軍军]|APEX\s*冠[軍军]|[獲获]得冠[軍军]|成为冠[軍军]",
        HudOptions);

    private static readonly Regex SquadEliminatedSelf = new(
        @"\bSQUAD\s+ELIMINATED\b|\bYOU\s+WERE\s+ELIMINATED\b|小[隊队]已被淘汰|小[隊队]已淘汰|你已被淘汰|已被淘汰",
        HudOptions);

    private static readonly Regex KnockedSelf = new(
        @"\bYOU\s+WERE\s+KNOCKED\b|已被[擊击]倒",
        HudOptions);

    private static readonly Regex SquadWipedEnemy = new(
        @"\bSQUAD\s+WIPED\b|小[隊队]全[滅灭]|全[滅灭]小[隊队]|消[滅灭]小[隊队]",
        HudOptions);

    private static readonly Regex KillLeader = new(
        @"\b(?:NEW\s+)?KILL\s+LEADER\b|新(?:的)?[擊击][殺杀]王|[擊击][殺杀]王",
        HudOptions);

    private static readonly Regex EliminatedEnemy = new(
        @"\bELIMINATED\b|已?淘汰|已?[擊击][殺杀]|已?消[滅灭]",
        HudOptions);

    private static readonly Regex KnockedEnemy = new(
        @"\bKNOCKED\s+DOWN\b|已?[擊击]倒",
        HudOptions);

    private static readonly Regex Assisted = new(
        @"\bASSIST(?:ED)?\b|助攻",
        HudOptions);

    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private bool _confirmedStart;
    private bool _hasLocalTelemetry;
    private bool _resultBannerConsumed;
    private DateTimeOffset _recentKillUtc = DateTimeOffset.MinValue;
    private int _killStreak;
    private int _kills;
    private int _deaths;
    private int _assists;
    private string? _mapName;
    private string? _playlist;
    private string? _localPlayerName;
    private readonly Dictionary<string, string> _selectedLegends = new(StringComparer.OrdinalIgnoreCase);
    private string? _hudNameCandidate;
    private bool _hudSpectatingObserved;
    private bool _localNameFromHud;
    internal string? CharacterName { get; private set; }

    public ApexParsedFrame ParseLiveApiJsonLine(string jsonLine, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(jsonLine)) return new ApexParsedFrame(null, [], null);

        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new ApexParsedFrame(null, [], null);

            var category = (RiotLocalClient.Text(root, "category") ??
                            RiotLocalClient.Text(root, "event") ??
                            RiotLocalClient.Text(root, "type"))?.Trim();
            if (string.IsNullOrWhiteSpace(category)) return new ApexParsedFrame(null, [], null);

            var details = RiotLocalClient.Property(root, "eventDetails");
            if (details.ValueKind != JsonValueKind.Object) details = root;

            // Observer switches identify the person being watched, not this player.
            var eventType = category.ToLowerInvariant();
            if (eventType == "observerswitched") return new ApexParsedFrame(null, [], null);

            if (RiotLocalClient.Text(details, "localPlayerName") is { Length: > 0 } localName)
            {
                if (!IsSelf(localName) || _localNameFromHud)
                    CharacterName = _selectedLegends.GetValueOrDefault(localName);
                _localNameFromHud = false;
                _hasLocalTelemetry = true;
                _localPlayerName = localName;
                if (CharacterName is null && _selectedLegends.TryGetValue(localName, out var knownLegend))
                    CharacterName = knownLegend;
            }
            if (RiotLocalClient.Text(details, "map") is { Length: > 0 } map)
            {
                _mapName = map;
            }
            if (RiotLocalClient.Text(details, "playlistName") is { Length: > 0 } playlist)
            {
                _playlist = playlist;
            }

            var events = new List<DetectedGameEvent>();
            MatchInfo? started = null;
            MatchResultInfo? ended = null;

            // LiveAPI includes the current character in Player snapshots, even if selection was missed.
            ObserveLegend(RiotLocalClient.Property(details, "player"), details, eventType == "characterselected");
            ObserveLegend(RiotLocalClient.Property(details, "attacker"), default);
            ObserveLegend(RiotLocalClient.Property(details, "victim"), default);
            ObserveLegend(RiotLocalClient.Property(details, "assistant"), default);

            switch (eventType)
            {
                case "matchsetup":
                case "matchstatestart":
                    _resultBannerConsumed = false;
                    started = EnsureMatchStarted(timestampUtc, confirmed: eventType == "matchstatestart" && _hasLocalTelemetry);
                    break;

                case "playerdowned":
                case "playerknockdown":
                {
                    var victim = ExtractPlayerName(details, "victim", "victimName");
                    var attacker = ExtractPlayerName(details, "attacker", "attackerName");
                    if (IsSelf(victim))
                    {
                        if (AllowEvent("death", timestampUtc, 10))
                        {
                            _resultBannerConsumed = false;
                            events.Add(BuildEvent(TimelineEventType.Death, "已被擊倒", timestampUtc));
                        }
                    }
                    else if (IsSelf(attacker) || (_localPlayerName is null && string.IsNullOrWhiteSpace(attacker)))
                    {
                        if (AllowEvent("knock", timestampUtc, 7))
                        {
                            _resultBannerConsumed = false;
                            started ??= EnsureMatchStarted(timestampUtc);
                            events.Add(BuildEvent(TimelineEventType.Kill, "擊倒對手", timestampUtc));
                        }
                    }
                    break;
                }

                case "playerkilled":
                {
                    var victim = ExtractPlayerName(details, "victim", "victimName");
                    var attacker = ExtractPlayerName(details, "attacker", "attackerName");
                    if (IsSelf(victim))
                    {
                        if (AllowEvent("death", timestampUtc, 10))
                        {
                            _resultBannerConsumed = false;
                            _deaths++;
                            events.Add(BuildEvent(TimelineEventType.Death, "陣亡", timestampUtc));
                        }
                    }
                    else if (IsSelf(attacker) || (_localPlayerName is null && string.IsNullOrWhiteSpace(attacker)))
                    {
                        if (AllowEvent("kill", timestampUtc, 6))
                        {
                            _resultBannerConsumed = false;
                            started ??= EnsureMatchStarted(timestampUtc);
                            RecordKillAndStreak(events, "擊殺對手", timestampUtc);
                        }
                    }
                    break;
                }

                case "playerassist":
                {
                    var assistant = ExtractPlayerName(details, "assistant", "assistantName") ??
                                    ExtractPlayerName(details, "attacker", "attackerName") ??
                                    ExtractPlayerName(details, "player", "playerName");
                    if ((IsSelf(assistant) || (_localPlayerName is null && string.IsNullOrWhiteSpace(assistant))) &&
                        AllowEvent("assist", timestampUtc, 6))
                    {
                        _resultBannerConsumed = false;
                        started ??= EnsureMatchStarted(timestampUtc);
                        _assists++;
                        events.Add(BuildEvent(TimelineEventType.Assist, "助攻", timestampUtc));
                    }
                    break;
                }

                case "squadeliminated":
                {
                    var attacker = ExtractPlayerName(details, "attacker", "attackerName");
                    if ((IsSelf(attacker) || (_localPlayerName is null && string.IsNullOrWhiteSpace(attacker))) &&
                        AllowEvent("multikill", timestampUtc, 10))
                    {
                        _resultBannerConsumed = false;
                        started ??= EnsureMatchStarted(timestampUtc);
                        events.Add(BuildEvent(TimelineEventType.Multikill, "小隊全滅", timestampUtc));
                    }
                    break;
                }

                case "matchstateend":
                case "winnerdetermined":
                    if (_matchStartUtc.HasValue)
                    {
                        var won = details.TryGetProperty("localPlayerWon", out var w) && w.ValueKind == JsonValueKind.True;
                        _resultBannerConsumed = true;
                        ended = EndMatch(timestampUtc, won ? "Win" : null, completed: true);
                    }
                    break;
            }

            return new ApexParsedFrame(started, events, ended);
        }
        catch (JsonException)
        {
            return new ApexParsedFrame(null, [], null);
        }
    }

    public ApexParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text)) return new ApexParsedFrame(null, [], null);

        var events = new List<DetectedGameEvent>();
        MatchInfo? started = null;
        MatchResultInfo? ended = null;

        // Strip only lines containing pre-match champion intro banners so they never trigger Victory
        // without discarding other valid combat/result lines in the same crop.
        var filteredLines = text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !PreMatchChampionBanner.IsMatch(line))
            .ToArray();
        if (filteredLines.Length == 0)
        {
            return new ApexParsedFrame(null, [], null);
        }
        text = string.Join('\n', filteredLines);

        // Strict precedence: win/loss & self-elimination banners checked BEFORE enemy kill tokens.
        if (ChampionBanner.IsMatch(text))
        {
            if (!_resultBannerConsumed && _matchStartUtc.HasValue && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                events.Add(BuildEvent(TimelineEventType.Objective, "APEX 冠軍", timestampUtc));
                if (!_confirmedStart) ended = EndMatch(timestampUtc, "Win", completed: true, estimated: true);
            }
            return new ApexParsedFrame(started, events, ended);
        }

        if (SquadEliminatedSelf.IsMatch(text))
        {
            var isSquadWipeLoss = text.Contains("SQUAD", StringComparison.OrdinalIgnoreCase) ||
                                  text.Contains("小隊") || text.Contains("小队");
            if (isSquadWipeLoss && (!_matchStartUtc.HasValue || _resultBannerConsumed))
            {
                return new ApexParsedFrame(null, [], null);
            }

            if (AllowEvent("death", timestampUtc, 12))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                _deaths++;
                events.Add(BuildEvent(TimelineEventType.Death, "小隊已被淘汰", timestampUtc));
            }
            if (isSquadWipeLoss && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                if (!_confirmedStart) ended = EndMatch(timestampUtc, "Lose", completed: true, estimated: true);
            }
            return new ApexParsedFrame(started, events, ended);
        }

        if (KnockedSelf.IsMatch(text))
        {
            if (AllowEvent("death", timestampUtc, 10))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Death, "已被擊倒", timestampUtc));
            }
            return new ApexParsedFrame(started, events, ended);
        }

        if (SquadWipedEnemy.IsMatch(text) && AllowEvent("multikill", timestampUtc, 10))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Multikill, "小隊全滅", timestampUtc));
        }

        if (KillLeader.IsMatch(text) && AllowEvent("objective", timestampUtc, 20))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "成為擊殺王", timestampUtc));
        }

        if (EliminatedEnemy.IsMatch(text))
        {
            if (AllowEvent("kill", timestampUtc, 7))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                RecordKillAndStreak(events, "擊殺對手", timestampUtc);
            }
        }
        else if (KnockedEnemy.IsMatch(text) && AllowEvent("knock", timestampUtc, 7))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Kill, "擊倒對手", timestampUtc));
        }

        if (Assisted.IsMatch(text) && AllowEvent("assist", timestampUtc, 7))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            _assists++;
            events.Add(BuildEvent(TimelineEventType.Assist, "助攻", timestampUtc));
        }

        return new ApexParsedFrame(started, events, ended);
    }

    internal MatchResultInfo? EndMatch(DateTimeOffset now, string? result = null, bool completed = true, bool estimated = false)
    {
        if (!_matchStartUtc.HasValue) return null;

        var meta = BuildMetadata(now);
        if (completed && !string.IsNullOrWhiteSpace(result))
        {
            meta.Result = result;
        }

        var title = string.IsNullOrWhiteSpace(_mapName) ? Name : $"{Name} · {_mapName}";
        if (meta.Result is "Win") title += " (APEX 冠軍)";

        _matchStartUtc = null;
        _confirmedStart = false;
        _hasLocalTelemetry = false;
        _recentKillUtc = DateTimeOffset.MinValue;
        _killStreak = 0;
        _kills = 0;
        _deaths = 0;
        _assists = 0;
        _mapName = null;
        _playlist = null;
        CharacterName = null;
        _selectedLegends.Clear();
        _hudNameCandidate = null;
        _hudSpectatingObserved = false;
        if (_localNameFromHud) _localPlayerName = null;
        _localNameFromHud = false;

        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds) { IsEstimatedBoundary = estimated };
    }

    private MatchInfo? EnsureMatchStarted(DateTimeOffset now, bool confirmed = false)
    {
        if (_matchStartUtc.HasValue && (_confirmedStart || !confirmed)) return null;
        _confirmedStart = confirmed;

        _matchStartUtc = now;
        var title = string.IsNullOrWhiteSpace(_mapName) ? Name : $"{Name} · {_mapName}";
        return new MatchInfo(Id, Name, title, BuildMetadata(now), now, 0) { IsEstimatedBoundary = !confirmed };
    }

    private void RecordKillAndStreak(List<DetectedGameEvent> events, string killLabel, DateTimeOffset now)
    {
        _kills++;
        if ((now - _recentKillUtc).TotalSeconds <= 12)
        {
            _killStreak++;
        }
        else
        {
            _killStreak = 1;
        }
        _recentKillUtc = now;

        events.Add(BuildEvent(TimelineEventType.Kill, killLabel, now));
        if (_killStreak >= 2 && AllowEvent($"streak_{_killStreak}", now, 10))
        {
            var streakLabel = _killStreak switch
            {
                2 => "雙殺",
                3 => "三殺",
                4 => "四殺",
                _ => "連殺"
            };
            events.Add(BuildEvent(TimelineEventType.Multikill, streakLabel, now));
        }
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

    private bool IsSelf(string? candidate) =>
        !string.IsNullOrWhiteSpace(_localPlayerName) &&
        string.Equals(candidate, _localPlayerName, StringComparison.OrdinalIgnoreCase);

    private void ObserveLegend(JsonElement player, JsonElement details, bool confirmedSelection = false)
    {
        var playerName = RiotLocalClient.Text(player, "name") ?? RiotLocalClient.Text(details, "playerName");
        if (string.IsNullOrWhiteSpace(playerName)) return;

        if (RiotLocalClient.Property(player, "isLocal").ValueKind == JsonValueKind.True ||
            RiotLocalClient.Property(player, "is_local").ValueKind == JsonValueKind.True ||
            (confirmedSelection && RiotLocalClient.Property(details, "is_local").ValueKind == JsonValueKind.True))
        {
            _localPlayerName = playerName;
            _localNameFromHud = false;
            _hasLocalTelemetry = true;
            CharacterName = _selectedLegends.GetValueOrDefault(playerName);
        }

        var character = RiotLocalClient.Text(player, "character") ??
            RiotLocalClient.Text(player, "legendName") ?? RiotLocalClient.Text(details, "legendName");
        if (character?.Trim() is not { Length: > 0 and <= 64 } legend) return;

        // A confirmed selection supersedes snapshots that may have been queued earlier.
        if (confirmedSelection) _selectedLegends[playerName] = legend;
        else _selectedLegends.TryAdd(playerName, legend);
        if (IsSelf(playerName)) CharacterName = _selectedLegends[playerName];
    }

    internal void ObserveSpectatorHud()
    {
        _hudSpectatingObserved = true;
        _hudNameCandidate = null;
        if (!_localNameFromHud) return;
        _localPlayerName = null;
        _localNameFromHud = false;
        CharacterName = null;
    }

    internal void ObserveOwnHudName(string text)
    {
        if (_hudSpectatingObserved || !_matchStartUtc.HasValue ||
            _localPlayerName is not null || _selectedLegends.Count == 0) return;
        var candidates = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(name => _selectedLegends.ContainsKey(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (candidates.Length != 1)
        {
            _hudNameCandidate = null;
            return;
        }
        var name = candidates[0];
        if (string.Equals(_hudNameCandidate, name, StringComparison.OrdinalIgnoreCase))
        {
            _localPlayerName = name;
            _localNameFromHud = true;
            CharacterName = _selectedLegends[name];
        }
        _hudNameCandidate = name;
    }

    private static string? ExtractPlayerName(JsonElement obj, string nestedProp, string flatProp)
    {
        if (RiotLocalClient.Text(obj, flatProp) is { Length: > 0 } flat) return flat;
        var nested = RiotLocalClient.Property(obj, nestedProp);
        return RiotLocalClient.Text(nested, "name");
    }

    private ClipMetadata BuildMetadata(DateTimeOffset now) => new()
    {
        GameMode = _playlist,
        CharacterName = CharacterName,
        MissionName = _mapName,
        Kills = _kills > 0 ? _kills : null,
        Deaths = _deaths > 0 ? _deaths : null,
        Assists = _assists > 0 ? _assists : null,
        MatchDurationSeconds = _matchStartUtc is { } start ? Math.Max(0, (now - start).TotalSeconds) : null
    };

    private DetectedGameEvent BuildEvent(TimelineEventType type, string label, DateTimeOffset now)
    {
        var meta = BuildMetadata(now);
        return new DetectedGameEvent(Id, type, label, now, meta, meta.MatchDurationSeconds);
    }
}

public sealed class ApexLegendsIntegration : IGameIntegration
{
    private static readonly Regex SpectatorBanner = new(@"\bSPECTAT(?:ING|OR)\b|[觀观][戰战]中",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.18, 0.12, 0.64, 0.36), // Center-upper/mid banner (Champion / Squad Eliminated / Kill Leader)
        new NormalizedRect(0.22, 0.52, 0.56, 0.30), // Center-lower combat feed
        new NormalizedRect(0.04, 0.890, 0.23, 0.063) { PreserveLines = true }, // Local player's bottom squad card
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly RiotMonitoringTask _monitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: HudRegions.Count);
    private ApexEventParser _parser = new();
    private bool _disposed;

    public string GameId => ApexEventParser.Id;
    internal string? CharacterName => _parser.CharacterName;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public async Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_disposed) return;
            await StopMonitoringCoreAsync();
            _parser = new ApexEventParser();
            _ocr.Reset();
            _monitor.Start(token => MonitorAsync(processId, token), ct);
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
            await _monitor.StopAsync();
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

    private async Task MonitorAsync(int processId, CancellationToken ct)
    {
        var tail = new RiotLogTail(processId);
        var liveApiDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Saved Games", "Respawn", "Apex", "assets", "temp", "live_api");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(liveApiDir))
                {
                    var newest = FindNewestLiveApiFile(liveApiDir);
                    await tail.ReadNewLinesAsync(newest, line =>
                    {
                        var frame = _parser.ParseLiveApiJsonLine(line, DateTimeOffset.UtcNow);
                        EmitFrame(frame);
                    }, ct);
                }

                var hudTexts = await _ocr.ScanProcessRegionsIndexedAsync(processId, HudRegions, ct);
                var spectating = hudTexts.Any(item => SpectatorBanner.IsMatch(item.Text));
                if (spectating) _parser.ObserveSpectatorHud();
                foreach (var (index, text, unchanged) in hudTexts)
                {
                    if (index == 2)
                    {
                        _parser.ObserveOwnHudName(spectating ? string.Empty : text);
                        continue;
                    }
                    if (unchanged) continue;
                    var frame = _parser.ParseHudText(text, DateTimeOffset.UtcNow);
                    EmitFrame(frame);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }

            try
            {
                await Task.Delay(500, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void EmitFrame(ApexParsedFrame frame)
    {
        if (frame.MatchStarted is not null)
        {
            MatchStarted?.Invoke(frame.MatchStarted);
        }

        foreach (var ev in frame.NewEvents)
        {
            GameEventDetected?.Invoke(ev);
        }

        if (frame.MatchEnded is not null)
        {
            MatchEnded?.Invoke(frame.MatchEnded);
        }
    }

    private static FileInfo? FindNewestLiveApiFile(string dir)
    {
        try
        {
            return new DirectoryInfo(dir)
                .EnumerateFiles()
                .Where(f => !f.Name.Equals("config.json", StringComparison.OrdinalIgnoreCase) &&
                            (f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                             f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                             f.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.CreationTimeUtc)
                .FirstOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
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
