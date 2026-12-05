using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed class DarktidePatternConfig
{
    public List<string> HubPatterns { get; set; } = [];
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
            HubPatterns = ["hub_ship", "StateHub", "Mourningstar"],
            MissionStartPatterns = ["mission_name[:=]\\s*([\\w\\-]+)", "StateGameplay", "coop_complete_objective"],
            MissionEndPatterns = ["StateEndOfRound", "end_of_round", "StateMainMenu", "mission_completed", "mission_failed"],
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
    private readonly List<Regex> _startRegexes;
    private readonly List<Regex> _endRegexes;
    private readonly List<Regex> _victoryRegexes;
    private readonly List<Regex> _defeatRegexes;

    public bool InMission { get; private set; }
    public string? CurrentMissionName { get; private set; }
    public string? LastOutcome { get; private set; }

    public DarktideLogParser(DarktidePatternConfig config)
    {
        _hubRegexes = Compile(config.HubPatterns);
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
    }

    public DarktideLineOutcome ProcessLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return new DarktideLineOutcome(false, false, false, null, null, null);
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
                var ended = InMission;
                InMission = false;
                var prevMission = CurrentMissionName;
                CurrentMissionName = null;
                return new DarktideLineOutcome(true, false, ended, prevMission, LastOutcome, $"Hub:{rx}");
            }
        }

        foreach (var rx in _endRegexes)
        {
            if (rx.IsMatch(line))
            {
                var ended = InMission;
                InMission = false;
                var prevMission = CurrentMissionName;
                CurrentMissionName = null;
                return new DarktideLineOutcome(false, false, ended, prevMission, LastOutcome, $"End:{rx}");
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
                    LastOutcome = null;
                    return new DarktideLineOutcome(false, true, false, CurrentMissionName, null, $"Start:{rx}");
                }

                return new DarktideLineOutcome(false, false, false, CurrentMissionName, null, $"Update:{rx}");
            }
        }

        return new DarktideLineOutcome(false, false, false, null, null, null);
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
    private readonly List<DarktideDiagnosticEntry> _diagnostics = [];
    private readonly object _diagGate = new();

    private CancellationTokenSource? _cts;
    private Task? _tailTask;
    private string? _activeLogFile;

    public string GameId => "darktide";
    public string? ActiveLogFile => _activeLogFile;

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
                var action = res.IsMissionStart ? "任務開始" : res.IsMissionEnd ? "任務結束" : res.IsHubTransition ? "返回主城" : "更新任務資訊";
                entries.Add(new DarktideDiagnosticEntry(DateTimeOffset.UtcNow, line.Trim(), res.MatchedRule, action));
            }
        }

        return entries;
    }

    public Task StartMonitoringAsync(int processId, CancellationToken ct = default)
    {
        _parser.Reset();
        _activeLogFile = null;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _tailTask = Task.Run(() => TailLoopAsync(_cts.Token), CancellationToken.None);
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

    private async Task TailLoopAsync(CancellationToken ct)
    {
        var logsDir = GetDefaultConsoleLogsDirectory();
        long offset = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var latest = FindLatestLogFile(logsDir);
                if (!string.IsNullOrEmpty(latest) && !string.Equals(latest, _activeLogFile, StringComparison.OrdinalIgnoreCase))
                {
                    _activeLogFile = latest;
                    var fi = new FileInfo(latest);
                    // Start near end of existing log (last 32KB) so we catch current mission state without replaying hours of history.
                    offset = Math.Max(0, fi.Length - 32768);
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
                        {
                            HandleParsedLine(line);
                        }
                        offset = fs.Position;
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

    private void HandleParsedLine(string line)
    {
        var outcome = _parser.ProcessLine(line);
        if (outcome.MatchedRule is null) return;

        var now = DateTimeOffset.UtcNow;
        var actionLabel = outcome.IsMissionStart ? "任務開始" : outcome.IsMissionEnd ? "任務結束" : outcome.IsHubTransition ? "返回主城" : "狀態更新";

        lock (_diagGate)
        {
            if (_diagnostics.Count >= 50) _diagnostics.RemoveAt(0);
            _diagnostics.Add(new DarktideDiagnosticEntry(now, line.Trim(), outcome.MatchedRule, actionLabel));
        }

        if (outcome.IsMissionStart)
        {
            var meta = new ClipMetadata { MissionName = outcome.MissionName };
            MatchStarted?.Invoke(new MatchInfo(GameId, "戰鎚 40K：黑潮", BuildTitle(meta), meta, now));
            GameEventDetected?.Invoke(new DetectedGameEvent(
                GameId,
                TimelineEventType.MissionStart,
                string.IsNullOrEmpty(outcome.MissionName) ? "任務開始" : $"任務開始：{outcome.MissionName}",
                now,
                meta));
        }
        else if (outcome.IsMissionEnd)
        {
            var meta = new ClipMetadata
            {
                MissionName = outcome.MissionName,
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

    private static string? FindLatestLogFile(string logsDir)
    {
        if (!Directory.Exists(logsDir)) return null;
        return new DirectoryInfo(logsDir)
            .GetFiles("console-*.log")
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
