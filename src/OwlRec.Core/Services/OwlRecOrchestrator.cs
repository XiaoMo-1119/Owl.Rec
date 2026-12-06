using System.Globalization;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Services;

public sealed record ToastNotificationEvent(string Title, string Subtitle, string AccentKind, bool IsAutoEvent = false);

public sealed class OwlRecOrchestrator : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsStore _settingsStore;
    private readonly EditorProjectStore _editorProjectStore;
    private readonly SqliteClipRepository _clipRepo;
    private readonly StorageQuotaCleaner _quotaCleaner;
    private readonly FfmpegProvisioner _ffmpegProvisioner;
    private readonly EncoderProber _encoderProber;
    private readonly MonitorLocator _monitorLocator;
    private readonly UnifiedSegmentRecorder _recorder;
    private readonly GameDetectionManager _gameDetector;
    private readonly EventCoalescer _coalescer = new();
    private readonly Queue<CoalescedHighlightWindow> _completedHighlights = new();
    private readonly SemaphoreSlim _opGate = new(1, 1);

    private readonly LeagueOfLegendsIntegration _lolIntegration = new();
    private readonly DarktideIntegration _darktideIntegration;
    private readonly TeamfightTacticsIntegration _tftIntegration = new();
    private readonly ValorantIntegration _valorantIntegration = new();
    private IGameIntegration? _activeIntegration;

    private AppSettings _settings;
    private FfmpegLocation _ffmpegLocation = new(false, string.Empty, string.Empty);
    private List<string> _availableEncoders = [];
    private int _webhookPort;
    private bool _isManualRecording;
    private string? _lastError;
    private DateTimeOffset? _manualStartUtc;
    private ActiveGameProcess? _currentGame;
    private MatchHighlightSession? _activeHighlightSession;
    private CancellationTokenSource? _tickCts;
    private Task? _tickTask;

    private sealed class MatchHighlightSession
    {
        public string SessionId { get; init; } = Guid.NewGuid().ToString("N");
        public string? ClipId { get; set; }
        public string GameId { get; init; } = string.Empty;
        public string GameName { get; init; } = string.Empty;
        public DateTimeOffset MatchStartUtc { get; init; } = DateTimeOffset.UtcNow;
        public string PartsDir { get; init; } = string.Empty;
        public string OutputMp4Path { get; set; } = string.Empty;
        public string ThumbnailPath { get; set; } = string.Empty;
        public List<string> PartPaths { get; } = [];
        public List<HighlightChapter> Chapters { get; } = [];
        public List<TimelineEvent> AllEvents { get; } = [];
        public double TotalDurationSeconds { get; set; }
        public double LatestGameTimeSeconds { get; set; }
        public ClipMetadata? LatestMetadata { get; set; }
    }

    public AppPaths Paths => _paths;
    public AppSettings CurrentSettings => _settings;
    public EditorProjectStore EditorProjects => _editorProjectStore;
    public SqliteClipRepository Repository => _clipRepo;
    public MonitorLocator MonitorLocator => _monitorLocator;
    public DarktideIntegration Darktide => _darktideIntegration;

    public event Action<RecorderStatusSnapshot>? StatusChanged;
    public event Action<ClipRecord>? ClipCreated;
    public event Action<ClipRecord>? ClipUpdated;
    public event Action<string>? ClipDeleted;
    public event Action<ToastNotificationEvent>? ToastRequested;
    public event Action<string, string?>? GameExecutableSeen;

    public OwlRecOrchestrator(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectories();
        _settingsStore = new SettingsStore(_paths);
        _settings = _settingsStore.Load();
        _editorProjectStore = new EditorProjectStore(_paths);
        _clipRepo = new SqliteClipRepository(_paths.DatabasePath);
        _quotaCleaner = new StorageQuotaCleaner(_clipRepo);
        _ffmpegProvisioner = new FfmpegProvisioner(_paths);
        _encoderProber = new EncoderProber();
        _monitorLocator = new MonitorLocator();
        _recorder = new UnifiedSegmentRecorder(_paths, _monitorLocator);
        _darktideIntegration = new DarktideIntegration(_paths.DarktidePatternsPath);
        _gameDetector = new GameDetectionManager(_monitorLocator, () => _settings);

        _recorder.RecorderError += msg =>
        {
            _lastError = msg;
            ToastRequested?.Invoke(new ToastNotificationEvent("錄影發生錯誤", msg, "error"));
            PublishStatus();
        };

        _gameDetector.GameStarted += OnGameStarted;
        _gameDetector.GameExited += OnGameExited;

        _coalescer.WindowCompleted += _completedHighlights.Enqueue;
    }

    public void SetWebhookPort(int port) => _webhookPort = port;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var legacyProgramsVideos = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "OWLREC",
            "Videos");
        await _clipRepo.MigrateClipPathsPrefixAsync(legacyProgramsVideos, _settings.OutputDirectory, ct);

        _ffmpegLocation = _ffmpegProvisioner.Resolve(_settings.CustomFfmpegPath);
        if (_ffmpegLocation.IsReady)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }

        _gameDetector.Start();
        _tickCts = new CancellationTokenSource();
        _tickTask = Task.Run(() => BackgroundTickLoopAsync(_tickCts.Token), CancellationToken.None);
        PublishStatus();
    }

    public RecorderStatusSnapshot GetStatusSnapshot()
    {
        var state = _recorder.IsRunning
            ? (_isManualRecording || _currentGame?.Profile.RecordingMode == RecordingMode.FullMatch
                ? RecorderState.RecordingMatch
                : RecorderState.Buffering)
            : (_lastError is not null ? RecorderState.Error : RecorderState.Idle);

        var matchStart = _recorder.MatchStartUtc ?? _manualStartUtc;
        var matchElapsed = matchStart.HasValue && _recorder.IsRunning
            ? Math.Max(0, (DateTimeOffset.UtcNow - matchStart.Value).TotalSeconds)
            : 0;

        return new RecorderStatusSnapshot
        {
            State = state,
            ActiveGameId = _currentGame?.Profile.GameId ?? (_recorder.IsRunning ? "manual" : string.Empty),
            ActiveGameName = _currentGame?.Profile.DisplayName ?? (_recorder.IsRunning ? "桌面 / 手動錄影" : string.Empty),
            RecordingMode = _currentGame?.Profile.RecordingMode ?? (_isManualRecording ? RecordingMode.FullMatch : RecordingMode.ReplayBufferAndHighlights),
            ActiveEncoder = _recorder.ActiveEncoder,
            BufferDurationSeconds = _recorder.CurrentBufferedSeconds,
            MatchElapsedSeconds = matchElapsed,
            IsManualRecording = _isManualRecording,
            LastError = _lastError,
            FfmpegReady = _ffmpegLocation.IsReady,
            FfmpegPath = _ffmpegLocation.FfmpegPath,
            AvailableEncoders = _availableEncoders,
            WebhookPort = _webhookPort
        };
    }

    public async Task<FfmpegLocation> DownloadFfmpegAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
    {
        _ffmpegLocation = await _ffmpegProvisioner.DownloadAsync(progress, ct);
        if (_ffmpegLocation.IsReady)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }
        PublishStatus();
        return _ffmpegLocation;
    }

    public async Task<List<string>> ReprobeEncodersAsync(CancellationToken ct = default)
    {
        _ffmpegLocation = _ffmpegProvisioner.Resolve(_settings.CustomFfmpegPath);
        if (_ffmpegLocation.IsReady)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }
        PublishStatus();
        return _availableEncoders;
    }

    public async Task<AppSettings> SaveSettingsAsync(AppSettings updated, CancellationToken ct = default)
    {
        _settings = _settingsStore.Save(updated);
        _ffmpegLocation = _ffmpegProvisioner.Resolve(_settings.CustomFfmpegPath);
        if (_ffmpegLocation.IsReady && _availableEncoders.Count == 0)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }

        if (_settings.AutoCleanStorage)
        {
            var deleted = await _quotaCleaner.EnforceQuotaAsync(_settings.MaxStorageGb, ct);
            foreach (var id in deleted) ClipDeleted?.Invoke(id);
        }

        PublishStatus();
        return _settings;
    }

    public async Task<AppSettings> ResetSettingsToDefaultsAsync(CancellationToken ct = default)
    {
        var defaults = new AppSettings
        {
            DisclaimerAccepted = _settings.DisclaimerAccepted
        };
        defaults.Normalize();
        return await SaveSettingsAsync(defaults, ct);
    }

    public async Task StartManualBufferAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            if (!_settings.DisclaimerAccepted)
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("請先同意免責聲明", "開啟 Owl.Rec 視窗並同意條款後即可開始錄影", "error"));
                return;
            }

            if (!_ffmpegLocation.IsReady)
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("尚未安裝 FFmpeg", "請先於設定頁下載或指定 FFmpeg", "error"));
                return;
            }

            if (_recorder.IsRunning) return;

            _lastError = null;
            _isManualRecording = false;
            var gameId = _currentGame?.Profile.GameId ?? "generic";
            var gameName = _currentGame?.Profile.DisplayName ?? "桌面手動緩衝";
            var hwnd = _currentGame?.MainWindowHandle ?? IntPtr.Zero;

            await _recorder.StartAsync(
                _ffmpegLocation.FfmpegPath,
                _ffmpegLocation.FfprobePath,
                _settings,
                _availableEncoders,
                gameId,
                gameName,
                RecordingMode.ReplayBufferAndHighlights,
                hwnd,
                ct,
                _currentGame?.ProcessId);

            ToastRequested?.Invoke(new ToastNotificationEvent("重播緩衝已開啟", $"持續緩衝最近 {_settings.ReplayBufferSeconds} 秒", "info"));
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task StopRecorderAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var wasFullMatch = _isManualRecording || _currentGame?.Profile.RecordingMode == RecordingMode.FullMatch;
            var saved = await _recorder.StopAndFinalizeMatchAsync(ct: ct);
            _isManualRecording = false;
            _manualStartUtc = null;

            if (saved is not null)
            {
                await PersistAndNotifyClipAsync(saved, "已儲存完整錄影", ct, isAutoEvent: false);
            }
            else if (wasFullMatch)
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("錄影已停止", "沒有足夠分段可匯出", "info"));
            }

            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task ToggleManualRecordingAsync(CancellationToken ct = default)
    {
        if (_isManualRecording && _recorder.IsRunning)
        {
            await StopRecorderAsync(ct);
            return;
        }

        await _opGate.WaitAsync(ct);
        try
        {
            if (!_settings.DisclaimerAccepted)
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("請先同意免責聲明", "開啟 Owl.Rec 視窗並同意條款後即可開始錄影", "error"));
                return;
            }

            if (!_ffmpegLocation.IsReady)
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("尚未安裝 FFmpeg", "請先下載 FFmpeg", "error"));
                return;
            }

            if (_recorder.IsRunning)
            {
                await _recorder.StopAndFinalizeMatchAsync(ct: ct);
            }

            _lastError = null;
            _isManualRecording = true;
            _manualStartUtc = DateTimeOffset.UtcNow;

            var gameId = _currentGame?.Profile.GameId ?? "generic";
            var gameName = _currentGame?.Profile.DisplayName ?? "手動錄影";
            var hwnd = _currentGame?.MainWindowHandle ?? IntPtr.Zero;

            await _recorder.StartAsync(
                _ffmpegLocation.FfmpegPath,
                _ffmpegLocation.FfprobePath,
                _settings,
                _availableEncoders,
                gameId,
                gameName,
                RecordingMode.FullMatch,
                hwnd,
                ct,
                _currentGame?.ProcessId);

            ToastRequested?.Invoke(new ToastNotificationEvent("開始手動錄影", gameName, "record"));
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<ClipRecord?> SaveInstantReplayAsync(CancellationToken ct = default)
    {
        if (!_settings.DisclaimerAccepted)
        {
            ToastRequested?.Invoke(new ToastNotificationEvent("請先同意免責聲明", "開啟 Owl.Rec 視窗並同意條款後即可開始錄影", "error"));
            return null;
        }

        if (!_ffmpegLocation.IsReady)
        {
            ToastRequested?.Invoke(new ToastNotificationEvent("無法擷取重播", "尚未安裝 FFmpeg", "error"));
            return null;
        }

        if (!_recorder.IsRunning)
        {
            await StartManualBufferAsync(ct);
            ToastRequested?.Invoke(new ToastNotificationEvent("已啟動重播緩衝", $"緩衝累積 {_settings.ReplayBufferSeconds} 秒後即可擷取", "info"));
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var start = now.AddSeconds(-_settings.ReplayBufferSeconds);
        var gameId = _currentGame?.Profile.GameId ?? "generic";
        var gameName = _currentGame?.Profile.DisplayName ?? "即時重播";

        // When a game session is active in ReplayBufferAndHighlights mode, append into the unified match timeline.
        if (_currentGame is { Profile.RecordingMode: RecordingMode.ReplayBufferAndHighlights })
        {
            var gameStartAnchor = _activeHighlightSession?.MatchStartUtc ?? now.AddSeconds(-_settings.ReplayBufferSeconds);
            var approxGameEnd = Math.Max(_settings.ReplayBufferSeconds, (now - gameStartAnchor).TotalSeconds);
            var approxGameStart = Math.Max(0, approxGameEnd - _settings.ReplayBufferSeconds);

            var manualEvent = new TimelineEvent(
                Guid.NewGuid().ToString("N"),
                string.Empty,
                TimelineEventType.Bookmark,
                $"手動重播 ({_settings.ReplayBufferSeconds}s)",
                0,
                now,
                approxGameEnd);

            var stitched = await AppendWindowToMatchSessionAsync(
                start,
                now,
                gameId,
                gameName,
                [manualEvent],
                null,
                "手動重播",
                approxGameStart,
                approxGameEnd,
                ct,
                isAutoEvent: false);

            if (stitched is not null)
            {
                return stitched;
            }
        }

        var title = $"{gameName} 即時重播 {DateTimeOffset.Now:HH:mm:ss}";

        var clip = await _recorder.SaveRangeAsync(
            start,
            now,
            ClipType.ManualReplay,
            title,
            gameId,
            gameName,
            ct: ct);

        if (clip is not null)
        {
            await PersistAndNotifyClipAsync(clip, $"已儲存前 {_settings.ReplayBufferSeconds} 秒", ct, isAutoEvent: false);
        }
        else
        {
            ToastRequested?.Invoke(new ToastNotificationEvent("重播儲存失敗", "目前緩衝區尚未累積到完整分段", "error"));
        }

        return clip;
    }

    public void AddManualBookmark(string label = "精彩書籤")
    {
        var now = DateTimeOffset.UtcNow;
        if (!_recorder.IsRunning)
        {
            _ = SaveInstantReplayAsync();
            return;
        }

        var gameTimeSec = _activeHighlightSession is not null
            ? Math.Max(0, (now - _activeHighlightSession.MatchStartUtc).TotalSeconds)
            : (_recorder.MatchStartUtc.HasValue ? Math.Max(0, (now - _recorder.MatchStartUtc.Value).TotalSeconds) : (double?)null);

        _recorder.RecordTimelineEvent(TimelineEventType.Bookmark, label, now, gameTimeSec);

        if (_currentGame?.Profile.RecordingMode != RecordingMode.FullMatch && !_isManualRecording)
        {
            var gameId = _currentGame?.Profile.GameId ?? "generic";
            _coalescer.PreRollSeconds = _currentGame?.Profile.PreRollSeconds ?? 15;
            _coalescer.PostRollSeconds = _currentGame?.Profile.PostRollSeconds ?? 8;
            _coalescer.PushEvent(new DetectedGameEvent(gameId, TimelineEventType.Bookmark, label, now, null, gameTimeSec));
        }

        ToastRequested?.Invoke(new ToastNotificationEvent("已新增時間軸書籤", label, "bookmark"));
    }

    public void HandleExternalEvent(string gameId, TimelineEventType eventType, string label)
    {
        var now = DateTimeOffset.UtcNow;
        if (_recorder.IsRunning)
        {
            _recorder.RecordTimelineEvent(eventType, label, now);
        }

        if (_currentGame?.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
        {
            _coalescer.PushEvent(new DetectedGameEvent(gameId, eventType, label, now));
        }

        ToastRequested?.Invoke(new ToastNotificationEvent($"偵測到事件：{label}", gameId, "bookmark", IsAutoEvent: true));
    }

    public async Task<ClipRecord> TrimExistingClipAsync(
        string clipId,
        double startSeconds,
        double endSeconds,
        bool lossless,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var source = await _clipRepo.GetClipByIdAsync(clipId, ct)
            ?? throw new InvalidOperationException("找不到指定的影片。");

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var encoder = EncoderProber.ResolveEncoder(_settings.EncoderPreference, _availableEncoders);

        var outId = Guid.NewGuid().ToString("N");
        var dir = Path.GetDirectoryName(source.FilePath) ?? _settings.OutputDirectory;
        var outPath = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(source.FilePath)}_trim_{outId[..5]}.mp4");
        var thumbPath = Path.Combine(_paths.ThumbnailsDir, $"{outId}.jpg");

        await exporter.TrimClipAsync(source.FilePath, outPath, startSeconds, endSeconds, lossless, encoder, progress, ct);
        var dur = await exporter.ProbeDurationSecondsAsync(outPath, ct);
        await exporter.GenerateThumbnailAsync(outPath, thumbPath, Math.Max(0.3, dur * 0.25), ct);

        var trimmed = new ClipRecord
        {
            Id = outId,
            GameId = source.GameId,
            GameName = source.GameName,
            Title = $"{source.Title} (剪輯)",
            FilePath = outPath,
            ThumbnailPath = File.Exists(thumbPath) ? thumbPath : string.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = dur > 0 ? dur : Math.Max(0.5, endSeconds - startSeconds),
            FileSizeBytes = new FileInfo(outPath).Length,
            ClipType = ClipType.TrimmedExport,
            IsFavorite = false,
            Metadata = source.Metadata,
            Events = source.Events
                .Where(e => e.OffsetSeconds >= startSeconds && e.OffsetSeconds <= endSeconds)
                .Select(e => e with { Id = Guid.NewGuid().ToString("N"), ClipId = outId, OffsetSeconds = e.OffsetSeconds - startSeconds })
                .ToList()
        };

        await PersistAndNotifyClipAsync(trimmed, "裁切匯出完成", ct);
        return trimmed;
    }

    public async Task<ClipRecord> ExportForDiscordAsync(
        string clipId,
        double startSeconds,
        double endSeconds,
        double targetSizeMb,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var source = await _clipRepo.GetClipByIdAsync(clipId, ct)
            ?? throw new InvalidOperationException("找不到指定的影片。");

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var encoder = EncoderProber.ResolveEncoder(_settings.EncoderPreference, _availableEncoders);

        var outId = Guid.NewGuid().ToString("N");
        var dir = Path.GetDirectoryName(source.FilePath) ?? _settings.OutputDirectory;
        var outPath = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(source.FilePath)}_dc{Math.Round(targetSizeMb)}mb_{outId[..4]}.mp4");
        var thumbPath = Path.Combine(_paths.ThumbnailsDir, $"{outId}.jpg");

        await exporter.ExportForDiscordAsync(source.FilePath, outPath, startSeconds, endSeconds, targetSizeMb, encoder, progress, ct);
        var dur = await exporter.ProbeDurationSecondsAsync(outPath, ct);
        await exporter.GenerateThumbnailAsync(outPath, thumbPath, Math.Max(0.3, dur * 0.25), ct);

        var exported = new ClipRecord
        {
            Id = outId,
            GameId = source.GameId,
            GameName = source.GameName,
            Title = $"{source.Title} (Discord {Math.Round(targetSizeMb)}MB)",
            FilePath = outPath,
            ThumbnailPath = File.Exists(thumbPath) ? thumbPath : string.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = dur > 0 ? dur : Math.Max(0.5, endSeconds - startSeconds),
            FileSizeBytes = new FileInfo(outPath).Length,
            ClipType = ClipType.TrimmedExport,
            IsFavorite = false,
            Metadata = source.Metadata
        };

        await PersistAndNotifyClipAsync(exported, $"Discord {Math.Round(targetSizeMb)}MB 匯出完成", ct);
        return exported;
    }

    public async Task<ClipRecord> ExportMontageAsync(
        MontageExportRequest request,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_ffmpegLocation.IsReady)
        {
            throw new InvalidOperationException("尚未安裝 FFmpeg，無法匯出剪輯影片。");
        }

        var resolvedSegments = new List<EditorSegment>();
        var missingSegments = new List<string>();
        foreach (var seg in request.Segments ?? [])
        {
            var filePath = seg.FilePath;
            if ((string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) &&
                !string.IsNullOrWhiteSpace(seg.ClipId))
            {
                var dbClip = await _clipRepo.GetClipByIdAsync(seg.ClipId, ct);
                if (dbClip is not null) filePath = dbClip.FilePath;
            }

            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                resolvedSegments.Add(new EditorSegment
                {
                    Id = seg.Id,
                    ClipId = seg.ClipId,
                    ClipTitle = seg.ClipTitle,
                    GameId = seg.GameId,
                    GameName = seg.GameName,
                    FilePath = filePath,
                    ThumbnailPath = seg.ThumbnailPath,
                    SourceDurationSeconds = seg.SourceDurationSeconds,
                    TrimStartSeconds = seg.TrimStartSeconds,
                    TrimEndSeconds = seg.TrimEndSeconds,
                    Volume = seg.Volume
                });
            }
            else
            {
                missingSegments.Add(string.IsNullOrWhiteSpace(seg.ClipTitle) ? seg.ClipId : seg.ClipTitle);
            }
        }

        if (missingSegments.Count > 0)
        {
            throw new InvalidOperationException(
                $"時間軸中有來源影片已遺失或被刪除（{string.Join("、", missingSegments.Take(3))}），請先移除後再匯出。");
        }

        if (resolvedSegments.Count == 0)
        {
            throw new InvalidOperationException("找不到可匯出的有效來源影片檔。");
        }

        var (targetW, targetH) = request.Resolution?.Trim().ToUpperInvariant() switch
        {
            "720P" or "P720" => (1280, 720),
            "1440P" or "P1440" => (2560, 1440),
            "2160P" or "P2160" => (3840, 2160),
            _ => (1920, 1080)
        };
        var actualRes = request.Resolution ?? "1080p";
        if (request.TargetSizeMb is > 0 && targetH > 720)
        {
            var estTotalDur = resolvedSegments.Sum(s => Math.Max(0.1, s.TrimEndSeconds - s.TrimStartSeconds));
            var safeBits = Math.Max(1.0, (request.TargetSizeMb.Value <= 10.5 ? 8.8 : request.TargetSizeMb.Value - 1.5)) * 1024.0 * 1024.0 * 8.0;
            var estVideoKbps = (safeBits / Math.Max(1.0, estTotalDur) / 1000.0) - (estTotalDur > 90 ? 96 : 160);
            if (estVideoKbps < 1800)
            {
                actualRes = "720p";
            }
        }

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var encoder = EncoderProber.ResolveEncoder(_settings.EncoderPreference, _availableEncoders);

        var outId = Guid.NewGuid().ToString("N");
        var montagesDir = Path.Combine(_settings.OutputDirectory, "Montages");
        Directory.CreateDirectory(montagesDir);
        var baseName = SanitizeFileName(string.IsNullOrWhiteSpace(request.OutputTitle) ? $"Montage_{DateTimeOffset.Now:yyyyMMdd_HHmmss}" : request.OutputTitle);
        var outPath = Path.Combine(montagesDir, $"{baseName}_{outId[..5]}.mp4");
        var thumbPath = Path.Combine(_paths.ThumbnailsDir, $"{outId}.jpg");

        await exporter.ExportMontageAsync(
            resolvedSegments,
            outPath,
            targetW,
            targetH,
            request.Fps > 0 ? request.Fps : _settings.Fps,
            request.TargetSizeMb,
            encoder,
            progress,
            ct);

        var dur = await exporter.ProbeDurationSecondsAsync(outPath, ct);
        await exporter.GenerateThumbnailAsync(outPath, thumbPath, Math.Max(0.3, dur * 0.25), ct);

        var distinctGameIds = resolvedSegments.Select(s => s.GameId).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var gameId = distinctGameIds.Count == 1 ? distinctGameIds[0] : "generic";
        var gameName = distinctGameIds.Count == 1 ? resolvedSegments[0].GameName : "精華合輯";

        var montageClip = new ClipRecord
        {
            Id = outId,
            GameId = gameId,
            GameName = gameName,
            Title = string.IsNullOrWhiteSpace(request.OutputTitle) ? $"精華合輯 {DateTimeOffset.Now:MM/dd HH:mm}" : request.OutputTitle.Trim(),
            FilePath = outPath,
            ThumbnailPath = File.Exists(thumbPath) ? thumbPath : string.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = dur > 0 ? dur : resolvedSegments.Sum(s => Math.Max(0.1, s.TrimEndSeconds - s.TrimStartSeconds)),
            FileSizeBytes = new FileInfo(outPath).Length,
            ClipType = ClipType.TrimmedExport,
            IsFavorite = false,
            Metadata = new ClipMetadata
            {
                EncoderUsed = encoder,
                Resolution = actualRes,
                Fps = request.Fps > 0 ? request.Fps : _settings.Fps
            }
        };

        await PersistAndNotifyClipAsync(montageClip, "合輯匯出完成", ct);
        return montageClip;
    }

    public async Task DeleteClipAsync(string clipId, CancellationToken ct = default)
    {
        var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
        if (clip is null) return;

        try { if (File.Exists(clip.FilePath)) File.Delete(clip.FilePath); } catch { }
        try { if (File.Exists(clip.ThumbnailPath)) File.Delete(clip.ThumbnailPath); } catch { }
        await _clipRepo.DeleteClipAsync(clipId, ct);
        ClipDeleted?.Invoke(clipId);
    }

    public async Task<int> DeleteClipsBatchAsync(IReadOnlyList<string> clipIds, CancellationToken ct = default)
    {
        var deletedCount = 0;
        foreach (var clipId in clipIds)
        {
            ct.ThrowIfCancellationRequested();
            var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
            if (clip is null) continue;

            try { if (File.Exists(clip.FilePath)) File.Delete(clip.FilePath); } catch { }
            try { if (File.Exists(clip.ThumbnailPath)) File.Delete(clip.ThumbnailPath); } catch { }
            if (await _clipRepo.DeleteClipAsync(clipId, ct))
            {
                deletedCount++;
                ClipDeleted?.Invoke(clipId);
            }
        }

        PublishStatus();
        return deletedCount;
    }

    public Task<int> SetFavoriteBatchAsync(IEnumerable<string> clipIds, bool isFavorite, CancellationToken ct = default)
        => _clipRepo.SetFavoriteBatchAsync(clipIds, isFavorite, ct);

    private async void OnGameStarted(ActiveGameProcess game)
    {
        await _opGate.WaitAsync();
        try
        {
            _currentGame = game;
            _lastError = null;

            if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
            {
                var matchedProfile = _settings.GameProfiles.FirstOrDefault(g =>
                    string.Equals(g.GameId, game.Profile.GameId, StringComparison.OrdinalIgnoreCase));
                if (matchedProfile is not null && string.IsNullOrWhiteSpace(matchedProfile.ExecutablePath))
                {
                    matchedProfile.ExecutablePath = game.ExecutablePath;
                    _settings = _settingsStore.Save(_settings);
                }

                GameExecutableSeen?.Invoke(game.Profile.GameId, game.ExecutablePath);
            }

            if (_activeIntegration is not null)
            {
                DetachIntegration(_activeIntegration);
                await _activeIntegration.StopMonitoringAsync();
                _activeIntegration = null;
            }

            if (!_settings.DisclaimerAccepted || game.Profile.RecordingMode == RecordingMode.Disabled || !_ffmpegLocation.IsReady)
            {
                PublishStatus();
                return;
            }

            _coalescer.PreRollSeconds = game.Profile.PreRollSeconds;
            _coalescer.PostRollSeconds = game.Profile.PostRollSeconds;

            var gameId = game.Profile.GameId.ToLowerInvariant();
            _activeIntegration = gameId switch
            {
                "lol" => _lolIntegration,
                "darktide" => _darktideIntegration,
                "tft" => _tftIntegration,
                "riot_valorant" => _valorantIntegration,
                _ => new GenericGameIntegration(game.Profile.GameId)
            };

            AttachIntegration(_activeIntegration);
            if (_activeIntegration == _tftIntegration)
                await _tftIntegration.StartMonitoringAsync(game.ProcessId, game.ExecutablePath ?? game.Profile.ExecutablePath);
            else
                await _activeIntegration.StartMonitoringAsync(game.ProcessId);

            // TFT and VALORANT can buffer while their match telemetry is still loading.
            var launchMode = UsesRiotMatchBuffer(gameId) ? RecordingMode.ReplayBufferAndHighlights : game.Profile.RecordingMode;
            if (game.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights ||
                gameId is not ("lol" or "darktide"))
            {
                await _recorder.StartAsync(
                    _ffmpegLocation.FfmpegPath,
                    _ffmpegLocation.FfprobePath,
                    _settings,
                    _availableEncoders,
                    game.Profile.GameId,
                    game.Profile.DisplayName,
                    launchMode,
                    game.MainWindowHandle,
                    CancellationToken.None,
                    game.ProcessId);

                ToastRequested?.Invoke(new ToastNotificationEvent(
                    $"偵測到 {game.Profile.DisplayName}",
                    launchMode == RecordingMode.FullMatch ? "已開始自動錄製對局" : $"重播緩衝已啟用 ({_settings.ReplayBufferSeconds}s)",
                    "info",
                    IsAutoEvent: true));
            }

            PublishStatus();
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async void OnGameExited(ActiveGameProcess game)
    {
        await _opGate.WaitAsync();
        try
        {
            MatchResultInfo? result = null;
            if (_activeIntegration is not null)
            {
                var integration = _activeIntegration;
                DetachIntegration(integration);
                if (UsesRiotMatchBuffer(integration.GameId)) integration.MatchEnded += CaptureResult;
                try { await integration.StopMonitoringAsync(); }
                finally { integration.MatchEnded -= CaptureResult; }
                _activeIntegration = null;
            }

            if (result is not null)
            {
                await FinalizeMatchAsync(result, keepBufferRunning: false);
            }
            else
            {
                await FlushHighlightsAsync();
            }

            if (_recorder.IsRunning)
            {
                var saved = await _recorder.StopAndFinalizeMatchAsync();
                if (saved is not null)
                {
                    await PersistAndNotifyClipAsync(saved, "已儲存整場對局", CancellationToken.None, isAutoEvent: true);
                }
            }

            CleanupActiveHighlightSession();
            _currentGame = null;
            _isManualRecording = false;
            PublishStatus();

            void CaptureResult(MatchResultInfo end) => result = end;
        }
        finally
        {
            _opGate.Release();
        }
    }

    private void AttachIntegration(IGameIntegration integration)
    {
        integration.MatchStarted += OnMatchStarted;
        integration.MatchEnded += OnMatchEnded;
        integration.GameEventDetected += OnGameEventDetected;
    }

    private void DetachIntegration(IGameIntegration integration)
    {
        integration.MatchStarted -= OnMatchStarted;
        integration.MatchEnded -= OnMatchEnded;
        integration.GameEventDetected -= OnGameEventDetected;
    }

    private static bool UsesRiotMatchBuffer(string gameId) =>
        gameId.Equals("tft", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("riot_valorant", StringComparison.OrdinalIgnoreCase);

    private bool IsCurrentGame(string gameId) =>
        string.Equals(_currentGame?.Profile.GameId, gameId, StringComparison.OrdinalIgnoreCase);

    private async void OnMatchStarted(MatchInfo info)
    {
        await _opGate.WaitAsync();
        try
        {
            if (_currentGame is null || !IsCurrentGame(info.GameId) || !_ffmpegLocation.IsReady) return;
            if (_currentGame.Profile.RecordingMode == RecordingMode.Disabled) return;

            var matchStartUtc = info.TimestampUtc.AddSeconds(-(info.GameTimeSeconds ?? 0));
            if (!UsesRiotMatchBuffer(info.GameId)) CleanupActiveHighlightSession();
            if (_currentGame.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
            {
                if (_activeHighlightSession is null)
                    StartNewHighlightSession(info.GameId, info.GameName, info.Metadata, matchStartUtc);
                else if (info.Metadata is not null)
                    _activeHighlightSession.LatestMetadata = info.Metadata;
            }

            if (_currentGame.Profile.RecordingMode != RecordingMode.FullMatch || _isManualRecording) return;
            if (_recorder.IsRunning)
            {
                if (!UsesRiotMatchBuffer(info.GameId) || !await _recorder.BeginBufferedMatchAsync(info.GameId, matchStartUtc)) return;
            }
            else
            {
                await _recorder.StartAsync(
                    _ffmpegLocation.FfmpegPath,
                    _ffmpegLocation.FfprobePath,
                    _settings,
                    _availableEncoders,
                    info.GameId,
                    info.GameName,
                    RecordingMode.FullMatch,
                    _currentGame.MainWindowHandle,
                    CancellationToken.None,
                    _currentGame.ProcessId);

            }

            ToastRequested?.Invoke(new ToastNotificationEvent(
                $"{info.GameName} 對局開始",
                info.TitleHint ?? "自動錄影中",
                "record",
                IsAutoEvent: true));
            PublishStatus();
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async void OnMatchEnded(MatchResultInfo result)
    {
        await _opGate.WaitAsync();
        try
        {
            if (!IsCurrentGame(result.GameId)) return;
            await FinalizeMatchAsync(result, keepBufferRunning: UsesRiotMatchBuffer(result.GameId));
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task FinalizeMatchAsync(MatchResultInfo result, bool keepBufferRunning)
    {
        try
        {
            await FlushHighlightsAsync();
            if (_currentGame?.Profile.RecordingMode == RecordingMode.FullMatch && _recorder.IsRunning && !_isManualRecording)
            {
                if (keepBufferRunning && !_recorder.MatchStartUtc.HasValue) return;
                var endUtc = keepBufferRunning ? result.TimestampUtc : (DateTimeOffset?)null;
                var saved = await _recorder.FinalizeMatchAsync(result.TitleHint, result.Metadata, endUtc, keepBufferRunning);
                if (saved is not null)
                {
                    await PersistAndNotifyClipAsync(saved, "已儲存對局錄影", CancellationToken.None, isAutoEvent: true);
                }
                PublishStatus();
            }
            else if (_activeHighlightSession is { ClipId: not null } session)
            {
                var existing = await _clipRepo.GetClipByIdAsync(session.ClipId);
                if (existing is not null)
                {
                    var mergedMeta = result.Metadata ?? new ClipMetadata();
                    mergedMeta.GameMode ??= existing.Metadata?.GameMode;
                    mergedMeta.MissionName ??= existing.Metadata?.MissionName;
                    mergedMeta.SessionId = session.SessionId;
                    mergedMeta.Chapters = session.Chapters.ToList();
                    mergedMeta.AudioTrackCount = existing.Metadata?.AudioTrackCount ?? 1;
                    mergedMeta.EncoderUsed = existing.Metadata?.EncoderUsed;
                    mergedMeta.Resolution = existing.Metadata?.Resolution;
                    mergedMeta.Fps = existing.Metadata?.Fps ?? _settings.Fps;
                    mergedMeta.MatchDurationSeconds = Math.Max(
                        mergedMeta.MatchDurationSeconds ?? 0,
                        Math.Max(result.GameTimeSeconds ?? 0,
                            Math.Max(session.LatestGameTimeSeconds, session.Chapters.LastOrDefault()?.GameEndSeconds ?? 0)));

                    var finalTitle = !string.IsNullOrWhiteSpace(result.TitleHint)
                        ? $"{result.TitleHint} · {session.Chapters.Count} 個精華"
                        : existing.Title;

                    await _clipRepo.UpdateClipTitleAndMetadataAsync(session.ClipId, finalTitle, mergedMeta);
                    var updated = await _clipRepo.GetClipByIdAsync(session.ClipId);
                    if (updated is not null)
                    {
                        ClipUpdated?.Invoke(updated);
                    }
                }
            }

        }
        finally
        {
            CleanupActiveHighlightSession();
        }
    }

    private async void OnGameEventDetected(DetectedGameEvent ev)
    {
        await _opGate.WaitAsync();
        try
        {
            var profile = _currentGame?.Profile;
            if (profile is null || !IsCurrentGame(ev.GameId) || profile.RecordingMode == RecordingMode.Disabled ||
                !profile.EventFilter.IsEnabled(ev.EventType))
            {
                return;
            }

            var start = _activeHighlightSession?.MatchStartUtc ?? _recorder.MatchStartUtc;
            var effectiveGameTime = ev.GameTimeSeconds ?? (start.HasValue
                ? Math.Max(0, (ev.TimestampUtc - start.Value).TotalSeconds)
                : (double?)null);

            if (_activeHighlightSession is not null && effectiveGameTime.HasValue)
            {
                _activeHighlightSession.LatestGameTimeSeconds = Math.Max(
                    _activeHighlightSession.LatestGameTimeSeconds,
                    effectiveGameTime.Value);
            }

            if (!_recorder.IsRunning) return;

            _recorder.RecordTimelineEvent(ev.EventType, ev.Label, ev.TimestampUtc, effectiveGameTime);
            if (profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
            {
                _coalescer.PushEvent(ev with { GameTimeSeconds = effectiveGameTime });
                await DrainCompletedHighlightsAsync();
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task FlushHighlightsAsync()
    {
        await DrainCompletedHighlightsAsync();
        if (_coalescer.FlushNow() is { } pending) await HandleCoalescedHighlightAsync(pending);
    }

    private async Task DrainCompletedHighlightsAsync()
    {
        while (_completedHighlights.TryDequeue(out var window)) await HandleCoalescedHighlightAsync(window);
    }

    private async Task HandleCoalescedHighlightAsync(CoalescedHighlightWindow window)
    {
        if (!_recorder.IsRunning) return;

        var gameName = _currentGame?.Profile.DisplayName ?? window.GameId;
        var summary = string.Join(" · ", window.Events.Select(e => e.Label).Distinct().Take(3));
        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = "精彩時刻";
        }

        var isManualBookmarkOnly = window.Events.Count > 0 &&
                                   window.Events.All(e => e.EventType == TimelineEventType.Bookmark);

        await AppendWindowToMatchSessionAsync(
            window.StartUtc,
            window.EndUtc,
            window.GameId,
            gameName,
            window.Events,
            window.LatestMetadata,
            summary,
            window.GameStartSeconds,
            window.GameEndSeconds,
            CancellationToken.None,
            isAutoEvent: !isManualBookmarkOnly);
    }

    private void StartNewHighlightSession(string gameId, string gameName, ClipMetadata? initialMeta, DateTimeOffset? matchStartUtc = null)
    {
        var sessionId = Guid.NewGuid().ToString("N");
        var partsDir = Path.Combine(_paths.BufferRootDir, $"session_{sessionId[..12]}");
        Directory.CreateDirectory(partsDir);

        _activeHighlightSession = new MatchHighlightSession
        {
            SessionId = sessionId,
            GameId = gameId,
            GameName = gameName,
            MatchStartUtc = matchStartUtc ?? DateTimeOffset.UtcNow,
            PartsDir = partsDir,
            LatestMetadata = initialMeta
        };
    }

    private void CleanupActiveHighlightSession()
    {
        if (_activeHighlightSession is null) return;
        var dir = _activeHighlightSession.PartsDir;
        _activeHighlightSession = null;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private async Task<ClipRecord?> AppendWindowToMatchSessionAsync(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        string gameId,
        string gameName,
        IReadOnlyList<TimelineEvent> windowEvents,
        ClipMetadata? metadataSnapshot,
        string summaryLabel,
        double? gameStartSeconds,
        double? gameEndSeconds,
        CancellationToken ct,
        bool isAutoEvent = true)
    {
        if (_activeHighlightSession is null ||
            !string.Equals(_activeHighlightSession.GameId, gameId, StringComparison.OrdinalIgnoreCase))
        {
            StartNewHighlightSession(gameId, gameName, metadataSnapshot);
        }

        var session = _activeHighlightSession!;
        Directory.CreateDirectory(session.PartsDir);

        var partIndex = session.PartPaths.Count + 1;
        var partPath = Path.Combine(session.PartsDir, $"part_{partIndex:D3}.mp4");

        var partResult = await _recorder.ExportRangePartAsync(startUtc, endUtc, partPath, windowEvents, ct);
        if (partResult is null)
        {
            return null;
        }

        var (_, partDuration, localEvents) = partResult.Value;
        var offsetBase = session.TotalDurationSeconds;

        var resolvedGameStart = gameStartSeconds ?? Math.Max(0, (startUtc - session.MatchStartUtc).TotalSeconds);
        var resolvedGameEnd = gameEndSeconds ?? (resolvedGameStart + partDuration);
        if (resolvedGameEnd < resolvedGameStart + 0.5)
        {
            resolvedGameEnd = resolvedGameStart + partDuration;
        }

        session.LatestGameTimeSeconds = Math.Max(session.LatestGameTimeSeconds, resolvedGameEnd);

        session.PartPaths.Add(partPath);
        session.TotalDurationSeconds += partDuration;
        session.Chapters.Add(new HighlightChapter(
            Guid.NewGuid().ToString("N"),
            summaryLabel,
            offsetBase,
            offsetBase + partDuration,
            resolvedGameStart,
            resolvedGameEnd));

        if (metadataSnapshot is not null)
        {
            session.LatestMetadata = metadataSnapshot;
        }

        var gameSubDir = Path.Combine(_settings.OutputDirectory, SanitizeFileName(gameName));
        Directory.CreateDirectory(gameSubDir);

        if (string.IsNullOrEmpty(session.OutputMp4Path))
        {
            var stamp = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            session.OutputMp4Path = Path.Combine(gameSubDir, $"{SanitizeFileName(gameId)}_{stamp}_{session.SessionId[..6]}_match.mp4");
        }

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var stagingMp4 = session.OutputMp4Path + ".staging.mp4";
        await exporter.AppendHighlightToSessionMp4Async(session.PartPaths, stagingMp4, ct);

        var finalMp4 = session.OutputMp4Path;
        try
        {
            File.Move(stagingMp4, finalMp4, overwrite: true);
        }
        catch
        {
            // If existing match file is open in a player, write to a sibling versioned path cleanly.
            finalMp4 = Path.Combine(
                gameSubDir,
                $"{SanitizeFileName(gameId)}_{session.SessionId[..6]}_v{partIndex}.mp4");
            File.Move(stagingMp4, finalMp4, overwrite: true);
            session.OutputMp4Path = finalMp4;
        }

        var totalProbedDuration = await exporter.ProbeDurationSecondsAsync(finalMp4, ct);
        if (totalProbedDuration > 0)
        {
            session.TotalDurationSeconds = totalProbedDuration;
        }

        var clipId = session.ClipId ?? Guid.NewGuid().ToString("N");
        session.ClipId = clipId;

        foreach (var ev in localEvents)
        {
            var gTime = ev.GameTimeSeconds ?? (resolvedGameStart + ev.OffsetSeconds);
            session.AllEvents.Add(ev with
            {
                ClipId = clipId,
                OffsetSeconds = offsetBase + ev.OffsetSeconds,
                GameTimeSeconds = gTime
            });
        }

        if (string.IsNullOrEmpty(session.ThumbnailPath))
        {
            session.ThumbnailPath = Path.Combine(_paths.ThumbnailsDir, $"{clipId}.jpg");
            var thumbSeek = session.AllEvents.Count > 0 ? Math.Max(0.5, session.AllEvents[0].OffsetSeconds) : 1.0;
            await exporter.GenerateThumbnailAsync(finalMp4, session.ThumbnailPath, thumbSeek, ct);
        }

        var meta = session.LatestMetadata ?? new ClipMetadata();
        meta.SessionId = session.SessionId;
        meta.Chapters = session.Chapters.ToList();
        meta.MatchDurationSeconds = Math.Max(
            meta.MatchDurationSeconds ?? 0,
            Math.Max(session.LatestGameTimeSeconds, resolvedGameEnd));
        meta.EncoderUsed = _recorder.ActiveEncoder;
        meta.Resolution = _settings.Resolution.ToString();
        meta.Fps = _settings.Fps;
        meta.AudioTrackCount = _settings.Audio.CaptureSystemAudio && _settings.Audio.CaptureMicrophone &&
                               _settings.Audio.TrackMode == AudioTrackMode.DualTrack
            ? 2
            : (_settings.Audio.CaptureSystemAudio || _settings.Audio.CaptureMicrophone ? 1 : 0);

        var champTag = !string.IsNullOrWhiteSpace(meta.ChampionName) ? $" · {meta.ChampionName}" : string.Empty;
        var title = $"{gameName}{champTag} 對局精華 ({session.Chapters.Count} 個片段)";
        var fileSize = new FileInfo(finalMp4).Length;

        if (partIndex == 1)
        {
            var clip = new ClipRecord
            {
                Id = clipId,
                GameId = gameId,
                GameName = gameName,
                Title = title,
                FilePath = finalMp4,
                ThumbnailPath = File.Exists(session.ThumbnailPath) ? session.ThumbnailPath : string.Empty,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                DurationSeconds = session.TotalDurationSeconds,
                FileSizeBytes = fileSize,
                ClipType = ClipType.AutoHighlight,
                IsFavorite = false,
                Metadata = meta,
                Events = session.AllEvents.ToList()
            };

            await PersistAndNotifyClipAsync(clip, $"已新增對局精華：{summaryLabel}", ct, isAutoEvent: isAutoEvent);
            return clip;
        }
        else
        {
            await _clipRepo.UpdateClipAfterSessionAppendAsync(
                clipId,
                title,
                finalMp4,
                File.Exists(session.ThumbnailPath) ? session.ThumbnailPath : string.Empty,
                session.TotalDurationSeconds,
                fileSize,
                meta,
                session.AllEvents,
                ct);

            var updated = await _clipRepo.GetClipByIdAsync(clipId, ct);
            if (updated is not null)
            {
                ClipUpdated?.Invoke(updated);
                ToastRequested?.Invoke(new ToastNotificationEvent(
                    $"已合併至同場時間軸 ({session.Chapters.Count})",
                    summaryLabel,
                    "success",
                    IsAutoEvent: isAutoEvent));
                PublishStatus();
            }
            return updated;
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Clip" : cleaned;
    }

    private async Task PersistAndNotifyClipAsync(ClipRecord clip, string toastTitle, CancellationToken ct, bool isAutoEvent = false)
    {
        await _clipRepo.InsertClipAsync(clip, ct);

        if (_settings.AutoCleanStorage)
        {
            var deletedIds = await _quotaCleaner.EnforceQuotaAsync(_settings.MaxStorageGb, ct);
            foreach (var id in deletedIds)
            {
                ClipDeleted?.Invoke(id);
            }
        }

        ClipCreated?.Invoke(clip);
        ToastRequested?.Invoke(new ToastNotificationEvent(toastTitle, clip.Title, "success", IsAutoEvent: isAutoEvent));
        PublishStatus();
    }

    private async Task BackgroundTickLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _opGate.WaitAsync(ct);
                try
                {
                    _coalescer.Tick(DateTimeOffset.UtcNow);
                    await DrainCompletedHighlightsAsync();
                }
                finally
                {
                    _opGate.Release();
                }
                PublishStatus();
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    private void PublishStatus() => StatusChanged?.Invoke(GetStatusSnapshot());

    public async ValueTask DisposeAsync()
    {
        if (_tickCts is not null)
        {
            _tickCts.Cancel();
            if (_tickTask is not null)
            {
                try { await _tickTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _tickCts.Dispose();
        }

        _gameDetector.GameStarted -= OnGameStarted;
        _gameDetector.GameExited -= OnGameExited;
        await _gameDetector.DisposeAsync();
        if (_activeIntegration is not null) DetachIntegration(_activeIntegration);
        await _lolIntegration.DisposeAsync();
        await _darktideIntegration.DisposeAsync();
        await _tftIntegration.DisposeAsync();
        await _valorantIntegration.DisposeAsync();
        await _recorder.DisposeAsync();
        _opGate.Dispose();
    }
}
