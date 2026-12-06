using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

public sealed record Overwatch2ParsedFrame(
    MatchInfo? MatchStarted,
    IReadOnlyList<DetectedGameEvent> NewEvents,
    MatchResultInfo? MatchEnded);

public sealed class Overwatch2EventParser
{
    internal const string Id = "overwatch2";
    internal const string Name = "鬥陣特攻 2 (Overwatch 2)";
    private const RegexOptions HudOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex VictoryBanner = new(@"\bVICTORY\b|勝\s*利|胜\s*利", HudOptions);
    private static readonly Regex DefeatBanner = new(@"\bDEFEAT\b|敗\s*北|戰\s*敗|战\s*败", HudOptions);
    private static readonly Regex DrawBanner = new(@"\bDRAW\b|平\s*手|平\s*局", HudOptions);
    private static readonly Regex PotgBanner = new(@"\bPLAY\s+OF\s+THE\s+GAME\b|全[場场]最佳", HudOptions);
    private static readonly Regex TeamKillBanner = new(@"\bTEAM\s+KILL\b|[團团][滅灭]", HudOptions);

    private static readonly Regex SextupleBanner = new(@"\bSEXTUPLE\s+KILL\b|六連?[殺杀]", HudOptions);
    private static readonly Regex QuintupleBanner = new(@"\bQUINTUPLE\s+KILL\b|五連?[殺杀]", HudOptions);
    private static readonly Regex QuadrupleBanner = new(@"\bQUADRUPLE\s+KILL\b|四連?[殺杀]", HudOptions);
    private static readonly Regex TripleBanner = new(@"\bTRIPLE\s+KILL\b|三連?[殺杀]", HudOptions);
    private static readonly Regex DoubleBanner = new(@"\bDOUBLE\s+KILL\b|[雙双]連?[殺杀]", HudOptions);

    private static readonly Regex ObjectiveBanner = new(
        @"\bOVERTIME\b|\bOBJECTIVE\s+CAPTURED\b|\bCHECKPOINT\s+REACHED\b|延[長长][賽赛]|加[時时]|[佔占][領领]目[標标]|[抵到][達达][檢检]查[點点]",
        HudOptions);

    // Checked BEFORE EliminationBanner so "ELIMINATED BY <enemy>" never falsely registers as a kill.
    private static readonly Regex DeathBanner = new(
        @"\bELIMINATED\s+BY\b|\bKILL\s+CAM\b|被.+[消擊击][滅灭殺杀]|[擊击][殺杀][鏡镜][頭头]|[陣阵]亡回放",
        HudOptions);

    private static readonly Regex EliminationBanner = new(@"\bELIMINATED\b|消[滅灭]", HudOptions);
    private static readonly Regex SavedBanner = new(@"\bSAVED\b|拯救", HudOptions);
    private static readonly Regex AssistedBanner = new(@"\bASSISTED\b|助攻", HudOptions);
    private static readonly Regex WorkshopMatchStart = new(@"\bMATCH\s+START(?:ED)?\b|對局開始|对局开始", HudOptions);

    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _matchStartUtc;
    private bool _resultBannerConsumed;
    private int _eliminations;
    private int _deaths;
    private int _assists;

    public Overwatch2ParsedFrame ParseWorkshopLogLine(string line, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(line)) return new Overwatch2ParsedFrame(null, [], null);

        if (WorkshopMatchStart.IsMatch(line))
        {
            _resultBannerConsumed = false;
            return new Overwatch2ParsedFrame(EnsureMatchStarted(timestampUtc), [], null);
        }

        return ParseHudText(line, timestampUtc);
    }

    public Overwatch2ParsedFrame ParseHudText(string text, DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Overwatch2ParsedFrame(null, [], null);

        var events = new List<DetectedGameEvent>();
        MatchInfo? started = null;
        MatchResultInfo? ended = null;

        if (VictoryBanner.IsMatch(text))
        {
            if ((!_resultBannerConsumed || _matchStartUtc.HasValue) && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                started ??= EnsureMatchStarted(timestampUtc);
                events.Add(BuildEvent(TimelineEventType.Objective, "對局勝利", timestampUtc));
                ended = EndMatch(timestampUtc, "Win", completed: true);
            }
            return new Overwatch2ParsedFrame(started, events, ended);
        }

        if (DefeatBanner.IsMatch(text))
        {
            if ((!_resultBannerConsumed || _matchStartUtc.HasValue) && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                started ??= EnsureMatchStarted(timestampUtc);
                ended = EndMatch(timestampUtc, "Lose", completed: true);
            }
            return new Overwatch2ParsedFrame(started, events, ended);
        }

        if (DrawBanner.IsMatch(text))
        {
            if ((!_resultBannerConsumed || _matchStartUtc.HasValue) && AllowEvent("matchEnd", timestampUtc, 20))
            {
                _resultBannerConsumed = true;
                started ??= EnsureMatchStarted(timestampUtc);
                ended = EndMatch(timestampUtc, null, completed: true);
            }
            return new Overwatch2ParsedFrame(started, events, ended);
        }

        if (PotgBanner.IsMatch(text) && AllowEvent("potg", timestampUtc, 20))
        {
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Objective, "全場最佳 (POTG)", timestampUtc));
        }

        if (TeamKillBanner.IsMatch(text) && AllowEvent("teamKill", timestampUtc, 12))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Multikill, "團滅 (Team Kill)", timestampUtc));
        }

        var multikillLabel =
            SextupleBanner.IsMatch(text) ? "六殺" :
            QuintupleBanner.IsMatch(text) ? "五殺" :
            QuadrupleBanner.IsMatch(text) ? "四殺" :
            TripleBanner.IsMatch(text) ? "三殺" :
            DoubleBanner.IsMatch(text) ? "雙殺" : null;

        if (multikillLabel is not null && AllowEvent($"mk_{multikillLabel}", timestampUtc, 9))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            events.Add(BuildEvent(TimelineEventType.Multikill, multikillLabel, timestampUtc));
        }

        if (ObjectiveBanner.IsMatch(text) && AllowEvent("objective", timestampUtc, 15))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            var label = Regex.IsMatch(text, @"OVERTIME|延[長长][賽赛]|加[時时]", HudOptions) ? "延長賽" : "目標點推進";
            events.Add(BuildEvent(TimelineEventType.Objective, label, timestampUtc));
        }

        if (DeathBanner.IsMatch(text))
        {
            if (AllowEvent("death", timestampUtc, 10))
            {
                _resultBannerConsumed = false;
                started ??= EnsureMatchStarted(timestampUtc);
                _deaths++;
                events.Add(BuildEvent(TimelineEventType.Death, "陣亡", timestampUtc));
            }
            return new Overwatch2ParsedFrame(started, events, ended);
        }

        if (EliminationBanner.IsMatch(text) && AllowEvent("kill", timestampUtc, 6))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            _eliminations++;
            events.Add(BuildEvent(TimelineEventType.Kill, "消滅對手", timestampUtc));
        }

        if (SavedBanner.IsMatch(text) && AllowEvent("save", timestampUtc, 6))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            _assists++;
            events.Add(BuildEvent(TimelineEventType.Assist, "拯救隊友", timestampUtc));
        }
        else if (AssistedBanner.IsMatch(text) && AllowEvent("assist", timestampUtc, 6))
        {
            _resultBannerConsumed = false;
            started ??= EnsureMatchStarted(timestampUtc);
            _assists++;
            events.Add(BuildEvent(TimelineEventType.Assist, "助攻", timestampUtc));
        }

        return new Overwatch2ParsedFrame(started, events, ended);
    }

    internal MatchResultInfo? EndMatch(DateTimeOffset now, string? result = null, bool completed = true)
    {
        if (!_matchStartUtc.HasValue) return null;

        var meta = BuildMetadata(now);
        if (completed && !string.IsNullOrWhiteSpace(result))
        {
            meta.Result = result;
        }

        var title = meta.Result switch
        {
            "Win" => $"{Name} (勝利)",
            "Lose" => $"{Name} (敗北)",
            _ => Name
        };

        _matchStartUtc = null;
        _eliminations = 0;
        _deaths = 0;
        _assists = 0;

        return new MatchResultInfo(Id, Name, title, meta, now, meta.MatchDurationSeconds);
    }

    private MatchInfo EnsureMatchStarted(DateTimeOffset now)
    {
        if (_matchStartUtc.HasValue)
        {
            return new MatchInfo(Id, Name, Name, BuildMetadata(now), now, (now - _matchStartUtc.Value).TotalSeconds);
        }

        _matchStartUtc = now;
        return new MatchInfo(Id, Name, Name, BuildMetadata(now), now, 0);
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
        Kills = _eliminations > 0 ? _eliminations : null,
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

public sealed class Overwatch2Integration : IGameIntegration
{
    private static readonly IReadOnlyList<NormalizedRect> HudRegions =
    [
        new NormalizedRect(0.22, 0.14, 0.56, 0.32), // Center announcer (Team Kill / Multikill / Victory / Defeat / POTG)
        new NormalizedRect(0.26, 0.56, 0.48, 0.26)  // Lower-center elimination & save banners
    ];

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly RiotMonitoringTask _monitor = new();
    private readonly ScreenHudOcrScanner _ocr = new(regionCount: 2);
    private Overwatch2EventParser _parser = new();
    private bool _disposed;

    public string GameId => Overwatch2EventParser.Id;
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
            _parser = new Overwatch2EventParser();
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
        var workshopDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Overwatch", "Workshop");

        var matchEmitStart = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(workshopDir))
                {
                    var newest = FindNewestWorkshopLog(workshopDir);
                    await tail.ReadNewLinesAsync(newest, line =>
                    {
                        var frame = _parser.ParseWorkshopLogLine(line, DateTimeOffset.UtcNow);
                        EmitFrame(frame, ref matchEmitStart);
                    }, ct);
                }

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

    private void EmitFrame(Overwatch2ParsedFrame frame, ref bool matchEmitStart)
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

    private static FileInfo? FindNewestWorkshopLog(string dir)
    {
        try
        {
            return new DirectoryInfo(dir)
                .EnumerateFiles("*.txt")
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
