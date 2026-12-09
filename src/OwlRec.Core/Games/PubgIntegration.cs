using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record PubgParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class PubgEventParser
{
    internal const string Id = "pubg";
    internal const string Name = "PUBG: BATTLEGROUNDS";
    private const RegexOptions HudOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex ChickenDinnerBanner = new(
        @"\bWINNER\s+WINNER\s+CHICKEN\s+DINNER\b|大吉大利.{0,4}今晚吃[雞鸡]|#\s*1\s*/\s*\d+|第\s*1\s*名",
        HudOptions);

    private static readonly Regex SelfEliminatedBanner = new(
        @"\bBETTER\s+LUCK\s+NEXT\s+TIME\b|\bYOU\s+WERE\s+KILLED\b|再接再[厲厉]|你已被淘汰|你被.{1,24}[擊击][殺杀]|小[隊队]已被消[滅灭]|已被消[滅灭]",
        HudOptions);

    // A personal death is not a squad result: teammates can still revive or win.
    private static readonly Regex DefeatScreen = new(
        @"\bBETTER\s+LUCK\s+NEXT\s+TIME\b|再接再[厲厉]|小[隊队]已被消[滅灭]", HudOptions);

    private static readonly Regex SelfKnockedBanner = new(
        @"\bYOU\s+WERE\s+KNOCKED\b|你已被?[擊击]倒|已被[擊击]倒",
        HudOptions);

    private static readonly Regex EnemyHeadshot = new(
        @"\bHEADSHOT\b|爆[頭头]",
        HudOptions);

    private static readonly Regex EnemyKill = new(
        @"\bYOU\s+KILLED\b|\bHEADSHOT\s+KILL\b|\b\d+\s*KILLS?\b|你[擊击][殺杀]了|已[擊击][殺杀]|已淘汰|爆[頭头][擊击][殺杀]",
        HudOptions);

    private static readonly Regex EnemyKnock = new(
        @"\b(?:YOU\s+)?KNOCKED\s+OUT\b|你[擊击]倒了|已[擊击]倒",
        HudOptions);

    private static readonly Regex Assisted = new(
        @"\bASSIST\b|助攻",
        HudOptions);

    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private int _kills;
    private int _deaths;
    private int _assists;
    private DateTimeOffset? _lastStreakKillUtc;
    private int _killStreak;
    private bool _resultBannerConsumed;

    public PubgParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text)) return new PubgParsedFrame(null, [], null);

        var events = new List<DetectedGameEvent>();
        MatchInfo? started = null;
        MatchResultInfo? ended = null;

        // Strict precedence: win / self-elimination / self-knocked checked before enemy kills.
        if (ChickenDinnerBanner.IsMatch(text))
        {
            if ((!_resultBannerConsumed || _matchStartUtc.HasValue) && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Objective, "大吉大利，今晚吃雞", timestampUtc));
                ended = EndMatch(timestampUtc, "Win", completed: true);
            }
            return new PubgParsedFrame(started, events, ended);
        }

        if (SelfEliminatedBanner.IsMatch(text))
        {
            if (_resultBannerConsumed && !_matchStartUtc.HasValue)
            {
                return new PubgParsedFrame(null, [], null);
            }

            if (AllowEvent("death", timestampUtc, 15))
            {
                started ??= EnsureMatchStarted(timestampUtc);
                _deaths++;
                events.Add(BuildEvent(TimelineEventType.Death, "已被淘汰", timestampUtc));
            }
            if (DefeatScreen.IsMatch(text) && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                ended = EndMatch(timestampUtc, "Lose", completed: true);
            }
            return new PubgParsedFrame(started, events, ended);
        }

        if (SelfKnockedBanner.IsMatch(text))
        {
            if (AllowEvent("death", timestampUtc, 10))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Death, "已被擊倒", timestampUtc));
            }
            return new PubgParsedFrame(started, events, ended);
        }

        if (EnemyKill.IsMatch(text))
        {
            if (AllowEvent("kill", timestampUtc, 7))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                _kills++;
                var isHs = EnemyHeadshot.IsMatch(text);
                events.Add(BuildEvent(TimelineEventType.Kill, isHs ? "爆頭擊殺" : "擊殺對手", timestampUtc));

                if (_lastStreakKillUtc is { } prev && (timestampUtc - prev).TotalSeconds <= 20)
                {
                    _killStreak++;
                }
                else
                {
                    _killStreak = 1;
                }
                _lastStreakKillUtc = timestampUtc;

                if (_killStreak >= 2)
                {
                    var streakLabel = _killStreak switch
                    {
                        2 => "雙殺",
                        3 => "三殺",
                        4 => "四殺",
                        _ => $"{_killStreak} 連殺"
                    };
                    events.Add(BuildEvent(TimelineEventType.Multikill, streakLabel, timestampUtc));
                }
            }
        }
        else if (EnemyKnock.IsMatch(text) && AllowEvent("knock", timestampUtc, 7))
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

        return new PubgParsedFrame(started, events, ended);
    }

    public MatchResultInfo? EndMatch(DateTimeOffset now, string? result = null, bool completed = false)
    {
        if (!_matchStartUtc.HasValue) return null;
        var meta = BuildMetadata(now);
        meta.Result = result ?? (completed ? "Win" : null);
        var title = meta.Result switch
        {
            "Win" => "PUBG 吃雞勝利",
            "Lose" => "PUBG 對局結算",
            _ => Name
        };

        _matchStartUtc = null;
        _kills = 0;
        _deaths = 0;
        _assists = 0;
        _killStreak = 0;
        _lastStreakKillUtc = null;
        // The first observed combat banner is never proof of the opening of a PUBG match.
        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds)
            { IsEstimatedBoundary = true };
    }

    private MatchInfo EnsureMatchStarted(DateTimeOffset now)
    {
        if (_matchStartUtc.HasValue)
        {
            return new MatchInfo(Id, Name, Name, BuildMetadata(now), now, (now - _matchStartUtc.Value).TotalSeconds)
                { IsEstimatedBoundary = true };
        }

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

public sealed class PubgIntegration : IGameIntegration
{
    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.16, 0.10, 0.68, 0.34), // Center-upper Chicken Dinner / Match End banner
        new NormalizedRect(0.24, 0.56, 0.52, 0.24)  // Center-lower personal knock / kill banner (excludes top-right global feed)
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly RiotMonitoringTask _monitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: 2);
    private PubgEventParser _parser = new();
    private bool _disposed;

    public string GameId => PubgEventParser.Id;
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
            _parser = new PubgEventParser();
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
                var hudTexts = await _ocr.ScanProcessRegionsAsync(processId, HudRegions, ct);
                foreach (var hudText in hudTexts)
                {
                    var frame = _parser.ParseHudText(hudText, DateTimeOffset.UtcNow);
                    EmitFrame(frame, ref matchEmitStart);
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

    private void EmitFrame(PubgParsedFrame frame, ref bool matchEmitStart)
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
