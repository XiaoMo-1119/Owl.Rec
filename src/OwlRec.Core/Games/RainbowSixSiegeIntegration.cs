using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record R6ParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class R6EventParser
{
    internal const string Id = "r6_siege";
    internal const string Name = "Rainbow Six Siege";
    private const RegexOptions HudOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex MatchVictoryBanner = new(
        @"\b(?:MATCH|FLAWLESS)\s+VICTORY\b|\bVICTORY\b|比[賽赛][勝胜]利|對局[勝胜]利|[獲获][勝胜]|完[勝胜]",
        HudOptions);

    private static readonly Regex MatchDefeatBanner = new(
        @"\bMATCH\s+DEFEAT\b|\bDEFEAT\b|比[賽赛]落[敗败]|對局落[敗败]|落[敗败]|[戰战][敗败]",
        HudOptions);

    private static readonly Regex ExplicitMatchResult = new(
        @"^\s*(?:(?<win>(?:MATCH|FLAWLESS)\s+VICTORY|(?:比[賽赛]|[對对]局)[勝胜]利)|MATCH\s+DEFEAT|(?:比[賽赛]|[對对]局)落[敗败])[\s!！.。]*$",
        HudOptions | RegexOptions.Multiline);

    private static readonly Regex RoundWonBanner = new(
        @"\bROUND\s+\d*\s*WON\b|回合[勝胜]利|本回合[獲获][勝胜]",
        HudOptions);

    private static readonly Regex RoundLostBanner = new(
        @"\bROUND\s+\d*\s*LOST\b|回合失[敗败]|回合失利",
        HudOptions);

    private static readonly Regex MatchPointBanner = new(
        @"\b(?:MATCH\s+POINT|OVERTIME(?:\s+MATCH\s+POINT)?)\b|[賽赛][點点]|延[長长][賽赛]|加[時时][賽赛]",
        HudOptions);

    private static readonly Regex SelfKilledBanner = new(
        @"\b(?:YOU\s+WERE\s+KILLED|KILLED\s+BY)\b|你已被[擊击][殺杀]|已被[擊击][殺杀]|已[陣阵]亡",
        HudOptions);

    private static readonly Regex ObjectiveDefuser = new(
        @"\b(?:DEFUSER\s+(?:PLANTED|DISABLED)|BOMB\s+DEFUSED)\b|安[裝装]拆[彈弹]器|拆[彈弹]器已(?:部署|安[置装]|解除)|解除拆[彈弹]器|炸[彈弹]已拆除",
        HudOptions);

    private static readonly Regex PersonalHeadshot = new(
        @"\+\s*\d+.*\bHEADSHOT\b|\bHEADSHOT\b|爆[頭头]",
        HudOptions);

    private static readonly Regex PersonalKill = new(
        @"\+\s*\d+.*(?:\bKILL\b|\bHEADSHOT\b|[擊击][殺杀]|爆[頭头])|\bCONFIRM\s+KILL\b|確[認认][擊击][殺杀]",
        HudOptions);

    private static readonly Regex PersonalInjure = new(
        @"\+\s*\d+.*\bINJURE\b|[擊击][傷伤][敵敌]人",
        HudOptions);

    private static readonly Regex PersonalAssist = new(
        @"\+\s*\d+.*\bASSIST\b|\bKILL\s+ASSIST\b|[擊击][殺杀]助攻",
        HudOptions);

    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private int _kills;
    private int _deaths;
    private int _assists;
    private int _roundKills;
    private DateTimeOffset? _lastRoundKillUtc;

    public R6ParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc) => ParseHudText(text, timestampUtc, true);

    internal R6ParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc, bool matchBannerRegion)
    {
        if (string.IsNullOrWhiteSpace(text)) return new R6ParsedFrame(null, [], null);

        var events = new List<DetectedGameEvent>();
        MatchInfo? started = null;
        MatchResultInfo? ended = null;

        var explicitResult = matchBannerRegion ? ExplicitMatchResult.Match(text) : Match.Empty;
        // A match-specific result wins over a round result in the same OCR crop.
        if (matchBannerRegion && !explicitResult.Success && RoundWonBanner.IsMatch(text))
        {
            _roundKills = 0;
            if (AllowEvent("roundResult", timestampUtc, 15))
            {
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Objective, "回合勝利", timestampUtc));
            }
            return new R6ParsedFrame(started, events, ended);
        }

        if (matchBannerRegion && !explicitResult.Success && RoundLostBanner.IsMatch(text))
        {
            _roundKills = 0;
            if (AllowEvent("roundResult", timestampUtc, 15))
            {
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Death, "回合失利", timestampUtc));
            }
            return new R6ParsedFrame(started, events, ended);
        }

        if (matchBannerRegion && (explicitResult.Success ? explicitResult.Groups["win"].Success : MatchVictoryBanner.IsMatch(text)))
        {
            if (_matchStartUtc.HasValue)
            {
                events.Add(BuildEvent(TimelineEventType.Objective, "對局勝利", timestampUtc));
                ended = EndMatch(timestampUtc, "Win", completed: true, estimatedBoundary: !explicitResult.Success);
            }
            return new R6ParsedFrame(started, events, ended);
        }

        if (matchBannerRegion && (explicitResult.Success || MatchDefeatBanner.IsMatch(text)))
        {
            if (_matchStartUtc.HasValue)
            {
                events.Add(BuildEvent(TimelineEventType.Death, "對局落敗", timestampUtc));
                ended = EndMatch(timestampUtc, "Lose", completed: true, estimatedBoundary: !explicitResult.Success);
            }
            return new R6ParsedFrame(started, events, ended);
        }

        if (SelfKilledBanner.IsMatch(text))
        {
            if (AllowEvent("death", timestampUtc, 10))
            {
                _roundKills = 0;
                started ??= EnsureMatchStarted(timestampUtc);
                _deaths++;
                events.Add(BuildEvent(TimelineEventType.Death, "陣亡", timestampUtc));
            }
            return new R6ParsedFrame(started, events, ended);
        }

        if (MatchPointBanner.IsMatch(text) && AllowEvent("matchPoint", timestampUtc, 35))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "賽點 / 延長賽", timestampUtc));
        }

        if (ObjectiveDefuser.IsMatch(text) && AllowEvent("defuser", timestampUtc, 18))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            var label = text.Contains("DISABLED", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("DEFUSED", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("解除") || text.Contains("拆除")
                ? "解除拆彈器"
                : "安裝拆彈器";
            events.Add(BuildEvent(TimelineEventType.Objective, label, timestampUtc));
        }

        if (PersonalKill.IsMatch(text))
        {
            if (AllowEvent("kill", timestampUtc, 6))
            {
                started ??= EnsureMatchStarted(timestampUtc);
                _kills++;
                var isHs = PersonalHeadshot.IsMatch(text);
                events.Add(BuildEvent(TimelineEventType.Kill, isHs ? "爆頭擊殺" : "擊殺對手", timestampUtc));

                if (_lastRoundKillUtc is { } prev && (timestampUtc - prev).TotalSeconds <= 40)
                {
                    _roundKills++;
                }
                else
                {
                    _roundKills = 1;
                }
                _lastRoundKillUtc = timestampUtc;

                if (_roundKills >= 2)
                {
                    var mkLabel = _roundKills switch
                    {
                        2 => "雙殺",
                        3 => "三殺",
                        4 => "四殺 4K",
                        >= 5 => "五殺 ACE",
                        _ => $"{_roundKills} 連殺"
                    };
                    events.Add(BuildEvent(TimelineEventType.Multikill, mkLabel, timestampUtc));
                }
            }
        }
        else if (PersonalInjure.IsMatch(text) && AllowEvent("injure", timestampUtc, 6))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Kill, "擊傷對手", timestampUtc));
        }

        if (PersonalAssist.IsMatch(text) && AllowEvent("assist", timestampUtc, 6))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            _assists++;
            events.Add(BuildEvent(TimelineEventType.Assist, "助攻", timestampUtc));
        }

        return new R6ParsedFrame(started, events, ended);
    }

    public MatchResultInfo? EndMatch(DateTimeOffset now, string? result = null, bool completed = false, bool estimatedBoundary = false)
    {
        if (!_matchStartUtc.HasValue) return null;
        var meta = BuildMetadata(now);
        meta.Result = result ?? (completed ? "Win" : null);
        var title = meta.Result switch
        {
            "Win" => "Rainbow Six Siege 勝利",
            "Lose" => "Rainbow Six Siege 落敗",
            _ => Name
        };

        _matchStartUtc = null;
        _kills = 0;
        _deaths = 0;
        _assists = 0;
        _roundKills = 0;
        _lastRoundKillUtc = null;
        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds) { IsEstimatedBoundary = estimatedBoundary };
    }

    private MatchInfo? EnsureMatchStarted(DateTimeOffset now)
    {
        if (_matchStartUtc.HasValue) return null;

        _matchStartUtc = now;
        return new MatchInfo(Id, Name, Name, BuildMetadata(now), now, 0) { IsEstimatedBoundary = true };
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

public sealed class RainbowSixSiegeIntegration : IGameIntegration
{
    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.20, 0.12, 0.60, 0.30), // Center-upper Round Won/Lost, Match Victory/Defeat, Defuser banner
        new NormalizedRect(0.64, 0.34, 0.32, 0.36), // Mid-right personal score popup (+100 KILL, +20 HEADSHOT, +50 INJURE, +75 ASSIST)
        new NormalizedRect(0.22, 0.56, 0.56, 0.26)  // Lower-center death / killed-by banner
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly RiotMonitoringTask _monitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: 3);
    private R6EventParser _parser = new();
    private bool _disposed;

    public string GameId => R6EventParser.Id;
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
            _parser = new R6EventParser();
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
        var matchEmitStart = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var hudTexts = await _ocr.ScanProcessRegionsIndexedAsync(processId, HudRegions, ct);
                foreach (var hudText in hudTexts)
                {
                    if (hudText.Unchanged || string.IsNullOrWhiteSpace(hudText.Text)) continue;
                    var frame = _parser.ParseHudText(hudText.Text, DateTimeOffset.UtcNow, matchBannerRegion: hudText.RegionIndex == 0);
                    EmitFrame(frame, ref matchEmitStart);
                    if (frame.MatchEnded is not null) break;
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

    private void EmitFrame(R6ParsedFrame frame, ref bool matchEmitStart)
    {
        if (frame.MatchStarted is not null && !matchEmitStart)
        {
            matchEmitStart = true;
            MatchStarted?.Invoke(frame.MatchStarted);
        }

        foreach (var ev in frame.NewEvents)
        {
            GameEventDetected?.Invoke(ev);
        }

        if (frame.MatchEnded is not null)
        {
            matchEmitStart = false;
            MatchEnded?.Invoke(frame.MatchEnded);
        }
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
