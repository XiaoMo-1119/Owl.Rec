using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed class DarktidePatternConfig
{
    public List<string> HubPatterns { get; set; } = [];
    public List<string> MissionNamePatterns { get; set; } = [];
    public List<string> MissionStartPatterns { get; set; } = [];
    public List<string> MissionEndPatterns { get; set; } = [];
    public List<string> VictoryPatterns { get; set; } = [];
    public List<string> DefeatPatterns { get; set; } = [];

    public static DarktidePatternConfig LoadFromFile(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<DarktidePatternConfig>(json, OwlJsonOptions.Default);
                if (cfg is not null) return cfg;
            }
            catch { }
        }

        return new DarktidePatternConfig
        {
            HubPatterns = ["\\[PresenceManager\\] Activity changed \\w+ -> hub\\b"],
            MissionNamePatterns = ["\\[StateLoading\\] \\[_start_loading\\].*mission_name\\((?!nil\\))([\\w-]+)\\)"],
            MissionStartPatterns = ["\\[PresenceManager\\] Activity changed \\w+ -> mission\\b"],
            MissionEndPatterns =
            [
                "\\[PresenceManager\\] Activity changed (?:mission|end_of_round) -> (?:loading|main_menu)\\b",
                "\\[MechanismManager\\] Change mechanism .*->\"left_session\""
            ],
            VictoryPatterns = ["end_result[:=]\\s*won", "mission_completed"],
            DefeatPatterns = ["end_result[:=]\\s*lost", "mission_failed"]
        };
    }
}

public sealed record DarktideLineOutcome(
    bool IsHubTransition,
    bool IsMissionStart,
    bool IsMissionEnd,
    string? MissionName,
    string? Outcome,
    string? MatchedRule
);

public sealed class DarktideLogParser
{
    private readonly List<Regex> _hubRegexes;
    private readonly List<Regex> _missionNameRegexes;
    private readonly List<Regex> _startRegexes;
    private readonly List<Regex> _endRegexes;
    private readonly List<Regex> _victoryRegexes;
    private readonly List<Regex> _defeatRegexes;
    private string? _loadedMissionName;
    private bool _readingScore;

    public bool InMission { get; private set; }
    public string? CurrentMissionName { get; private set; }
    public string? LastOutcome { get; private set; }

    public DarktideLogParser(DarktidePatternConfig config)
    {
        _hubRegexes = Compile(config.HubPatterns);
        _missionNameRegexes = Compile(config.MissionNamePatterns);
        _startRegexes = Compile(config.MissionStartPatterns);
        _endRegexes = Compile(config.MissionEndPatterns);
        _victoryRegexes = Compile(config.VictoryPatterns);
        _defeatRegexes = Compile(config.DefeatPatterns);
    }

    public void Reset()
    {
        InMission = false;
        CurrentMissionName = null;
        LastOutcome = null;
        _loadedMissionName = null;
        _readingScore = false;
    }

    public DarktideLineOutcome ProcessLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return new DarktideLineOutcome(false, false, false, null, null, null);
        }

        foreach (var rx in _missionNameRegexes)
        {
            var name = rx.Match(line);
            if (name.Groups[1].Success)
                _loadedMissionName = name.Groups[1].Value;
        }

        if (InMission && line.Contains("[StateGameScore] _present_end_of_round_view", StringComparison.Ordinal))
            _readingScore = true;
        if (_readingScore)
        {
            var result = line.Trim();
            if (result is "round_won = true," or "round_won = false,")
            {
                LastOutcome = result == "round_won = true," ? "Win" : "Lose";
                return EndMission(false, "StateGameScore.round_won");
            }
            if (result == "}") _readingScore = false;
        }

        foreach (var rx in _victoryRegexes)
        {
            if (rx.IsMatch(line)) LastOutcome = "Win";
        }
        foreach (var rx in _defeatRegexes)
        {
            if (rx.IsMatch(line)) LastOutcome = "Lose";
        }

        foreach (var rx in _hubRegexes)
        {
            if (rx.IsMatch(line))
            {
                return EndMission(true, $"Hub:{rx}");
            }
        }

        foreach (var rx in _endRegexes)
        {
            if (rx.IsMatch(line))
            {
                return EndMission(false, $"End:{rx}");
            }
        }

        foreach (var rx in _startRegexes)
        {
            var match = rx.Match(line);
            if (match.Success)
            {
                string? extractedName = match.Groups.Count > 1 && match.Groups[1].Success
                    ? match.Groups[1].Value.Trim()
                    : null;

                if (!string.IsNullOrWhiteSpace(extractedName))
                {
                    CurrentMissionName = Path.GetFileName(extractedName);
                }

                if (!InMission)
                {
                    InMission = true;
                    CurrentMissionName ??= _loadedMissionName;
                    LastOutcome = null;
                    return new DarktideLineOutcome(false, true, false, CurrentMissionName, null, $"Start:{rx}");
                }

                return new DarktideLineOutcome(false, false, false, CurrentMissionName, null, $"Update:{rx}");
            }
        }

        return new DarktideLineOutcome(false, false, false, null, null, null);
    }

    private DarktideLineOutcome EndMission(bool hub, string rule)
    {
        var outcome = new DarktideLineOutcome(hub, false, InMission, CurrentMissionName, LastOutcome, rule);
        Reset();
        return outcome;
    }

    private static List<Regex> Compile(IEnumerable<string> patterns)
    {
        var list = new List<Regex>();
        foreach (var p in patterns)
        {
            try
            {
                list.Add(new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled));
            }
            catch { }
        }
        return list;
    }
}

public sealed class DarktideIntegration : IGameIntegration
{
    private readonly DarktidePatternConfig _config;
    private readonly DarktideLogParser _parser;
    private readonly DarktideLocalCharacter _character = new();
    private readonly List<DarktideDiagnosticEntry> _diagnostics = [];
    private readonly object _diagGate = new();

    private CancellationTokenSource? _cts;
    private Task? _tailTask;
    private string? _activeLogFile;
    private volatile DarktideLocalCharacter.CharacterSelection? _missionCharacter;

    public string GameId => "darktide";
    public string? ActiveLogFile => _activeLogFile;
    internal string? CurrentArchetype => _missionCharacter is { } mission
        ? ResolveMissionArchetype(mission)
        : ResolveMissionArchetype(_character.Current);

    private static string CharacterSettingsPath =>
        Path.Combine(Path.GetDirectoryName(GetDefaultConsoleLogsDirectory())!, "user_settings.config");

    private string? ResolveMissionArchetype(DarktideLocalCharacter.CharacterSelection? mission) =>
        _character.ResolveArchetype(CharacterSettingsPath, mission);

    public event Action<MatchInfo>? MatchStarted;
    public event Action<MatchResultInfo>? MatchEnded;
    public event Action<DetectedGameEvent>? GameEventDetected;

    public DarktideIntegration(string patternsConfigPath)
    {
        _config = DarktidePatternConfig.LoadFromFile(patternsConfigPath);
        _parser = new DarktideLogParser(_config);
    }

    public static string GetDefaultConsoleLogsDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Fatshark",
            "Darktide",
            "console_logs");
    }

    public IReadOnlyList<DarktideDiagnosticEntry> GetRecentDiagnostics()
    {
        lock (_diagGate)
        {
            return _diagnostics.ToList();
        }
    }

    public List<DarktideDiagnosticEntry> TestParseLogFile(string filePath)
    {
        var testParser = new DarktideLogParser(_config);
        var entries = new List<DarktideDiagnosticEntry>();
        if (!File.Exists(filePath)) return entries;

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        string? line;
        while ((line = sr.ReadLine()) is not null)
        {
            var res = testParser.ProcessLine(line);
            if (res.MatchedRule is not null)
            {
                var action = res.IsMissionStart ? "對局開始" : res.IsMissionEnd ? "任務結束" : res.IsHubTransition ? "返回主城" : "更新任務資訊";
                entries.Add(new DarktideDiagnosticEntry(DateTimeOffset.UtcNow, line.Trim(), res.MatchedRule, action));
            }
        }

        return entries;
    }

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        using var process = Process.GetProcessById(processId);
        var startedUtc = process.StartTime.ToUniversalTime();
        _parser.Reset();
        _character.Reset();
        _missionCharacter = null;
        _activeLogFile = null;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cts.Token;
        _tailTask = Task.Run(() => TailLoopAsync(startedUtc, token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopMonitoringAsync()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            if (_tailTask is not null)
            {
                try { await _tailTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _cts.Dispose();
            _cts = null;
            _tailTask = null;
        }

        if (_parser.InMission)
        {
            var meta = new ClipMetadata
            {
                MissionName = _parser.CurrentMissionName,
                CharacterName = CurrentArchetype,
                Outcome = _parser.LastOutcome,
                Result = _parser.LastOutcome
            };
            MatchEnded?.Invoke(new MatchResultInfo(
                GameId,
                "戰鎚 40K：黑潮",
                BuildTitle(meta),
                meta,
                DateTimeOffset.UtcNow));
            _parser.Reset();
        }
    }

    private async Task TailLoopAsync(DateTime startedUtc, CancellationToken ct)
    {
        var logsDir = GetDefaultConsoleLogsDirectory();
        long offset = 0;
        var bootstrap = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var latest = FindLatestLogFile(logsDir, startedUtc);
                if (!string.IsNullOrEmpty(latest) && !string.Equals(latest, _activeLogFile, StringComparison.OrdinalIgnoreCase))
                {
                    _activeLogFile = latest;
                    offset = 0;
                }

                if (!string.IsNullOrEmpty(_activeLogFile) && File.Exists(_activeLogFile))
                {
                    using var fs = new FileStream(_activeLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length < offset) offset = 0;
                    if (fs.Length > offset)
                    {
                        fs.Seek(offset, SeekOrigin.Begin);
                        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                        string? line;
                        while ((line = await sr.ReadLineAsync(ct)) is not null)
                            ProcessObservedLine(line, bootstrap);
                        offset = fs.Position;
                        if (bootstrap)
                        {
                            bootstrap = false;
                            if (_parser.InMission)
                                HandleParsedLine("Current mission", new DarktideLineOutcome(
                                    false, true, false, _parser.CurrentMissionName, null, "Current mission"));
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Log file may rotate or not exist yet.
            }

            try
            {
                await Task.Delay(750, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal void ProcessObservedLine(string line, bool bootstrap = false)
    {
        var obs = _character.ObserveLogLine(line);
        var outcome = _parser.ProcessLine(line);
        if (outcome.IsMissionStart) _missionCharacter = _character.Current;
        else if (_parser.InMission && !outcome.IsMissionEnd)
        {
            if (obs == DarktideLocalCharacter.ObservationKind.LocalAbility &&
                _character.Current.Archetype is { } abilityRole &&
                ResolveMissionArchetype(_missionCharacter) is null)
            {
                _missionCharacter = (_missionCharacter ?? _character.Current) with { Archetype = abilityRole };
            }
            else if (obs is DarktideLocalCharacter.ObservationKind.StorefrontMapping or DarktideLocalCharacter.ObservationKind.EorCharacterId &&
                     _missionCharacter is { Archetype: null } missionChar &&
                     ResolveMissionArchetype(_character.Current) is { } resolvedRole)
            {
                _missionCharacter = missionChar with
                {
                    Id = missionChar.Id ?? _character.Current.Id,
                    Archetype = resolvedRole
                };
            }
        }
        if (!bootstrap) HandleParsedLine(line, outcome);
        if (outcome.IsMissionEnd) _missionCharacter = null;
    }

    private void HandleParsedLine(string line, DarktideLineOutcome outcome)
    {
        if (outcome.MatchedRule is null) return;

        var now = DateTimeOffset.UtcNow;
        var actionLabel = outcome.IsMissionStart ? "對局開始" : outcome.IsMissionEnd ? "任務結束" : outcome.IsHubTransition ? "返回主城" : "狀態更新";

        lock (_diagGate)
        {
            if (_diagnostics.Count >= 50) _diagnostics.RemoveAt(0);
            _diagnostics.Add(new DarktideDiagnosticEntry(now, line.Trim(), outcome.MatchedRule, actionLabel));
        }

        if (outcome.IsMissionStart)
        {
            var archetype = ResolveMissionArchetype(_missionCharacter);
            if (_missionCharacter is { } mission) _missionCharacter = mission with { Archetype = archetype };
            var meta = new ClipMetadata { MissionName = outcome.MissionName, CharacterName = archetype };
            MatchStarted?.Invoke(new MatchInfo(GameId, "戰鎚 40K：黑潮", BuildTitle(meta), meta, now));
        }
        else if (outcome.IsMissionEnd)
        {
            var meta = new ClipMetadata
            {
                MissionName = outcome.MissionName,
                CharacterName = ResolveMissionArchetype(_missionCharacter),
                Outcome = outcome.Outcome,
                Result = outcome.Outcome
            };
            GameEventDetected?.Invoke(new DetectedGameEvent(
                GameId,
                TimelineEventType.MissionEnd,
                outcome.Outcome == "Win" ? "任務完成" : outcome.Outcome == "Lose" ? "任務失敗" : "任務結束",
                now,
                meta));
            MatchEnded?.Invoke(new MatchResultInfo(GameId, "戰鎚 40K：黑潮", BuildTitle(meta), meta, now));
        }
    }

    private static string? FindLatestLogFile(string logsDir, DateTime startedUtc)
    {
        if (!Directory.Exists(logsDir)) return null;
        return new DirectoryInfo(logsDir)
            .GetFiles("console-*.log")
            .Where(f => f.CreationTimeUtc >= startedUtc.AddSeconds(-2))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()
            ?.FullName;
    }

    private static string BuildTitle(ClipMetadata meta)
    {
        var mission = string.IsNullOrWhiteSpace(meta.MissionName) ? "任務實錄" : meta.MissionName;
        var outcome = meta.Outcome switch
        {
            "Win" => " · 完成",
            "Lose" => " · 失敗",
            _ => string.Empty
        };
        return $"黑潮：{mission}{outcome}";
    }

    public async ValueTask DisposeAsync()
    {
        await StopMonitoringAsync();
    }
}
