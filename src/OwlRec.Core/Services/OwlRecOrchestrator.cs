using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Services;

public enum ToastCategory
{
    Manual,
    Detection,
    AutoEvent
}

public sealed record ToastNotificationEvent(
    string Title,
    string Subtitle,
    string AccentKind,
    bool IsAutoEvent = false,
    ToastCategory Category = ToastCategory.Manual);

public sealed partial class OwlRecOrchestrator : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsStore _settingsStore;
    private readonly EditorProjectStore _editorProjectStore;
    private readonly SqliteClipRepository _clipRepo;
    private readonly TftAugmentCatalog _tftAugmentCatalog;
    private readonly TftReviewToolUpdater _tftReviewToolUpdater;
    private readonly Func<ActiveGameProcess?, TftStandaloneLobbyEvidence.RefreshObservation> _observeTftRefreshPhase;
    private TftStandaloneLobbyEvidence.ClientInstance? _pendingTftClientRestart;
    private volatile bool _tftRestartReserved;
    private const string TftClientRestartRequired = "restartTftRequired";
    private TftReviewToolUpdater.TrustedModule? _startupReviewToolModule;
    private Task? _tftUpdateCheckTask;
    private DateTimeOffset _nextTftReviewToolCheckUtc;
    private readonly TftAugmentPluginLoader _tftPluginLoader = new();
    private readonly SemaphoreSlim _tftPackageGate = new(1, 1);
    private TftPluginLifetime? _tftPluginLifetime;
    private readonly StorageQuotaCleaner _quotaCleaner;
    private readonly FfmpegProvisioner _ffmpegProvisioner;
    private readonly EncoderProber _encoderProber;
    private readonly MonitorLocator _monitorLocator;
    private readonly UnifiedSegmentRecorder _recorder;
    private readonly GameDetectionManager _gameDetector;
    private readonly EventCoalescer _coalescer;
    private readonly ConcurrentQueue<CoalescedHighlightWindow> _completedHighlights = new();
    private readonly SemaphoreSlim _opGate = new(1, 1);

    private readonly LeagueOfLegendsIntegration _lolIntegration = new();
    private readonly DarktideIntegration _darktideIntegration;
    private ITftLiveGameIntegration? _tftIntegration;
    private readonly ValorantIntegration _valorantIntegration = new();
    private readonly LegendsOfRuneterraIntegration _lorIntegration = new();
    private readonly ApexLegendsIntegration _apexIntegration = new();
    private readonly Overwatch2Integration _ow2Integration = new();
    private readonly Cs2Integration _cs2Integration = new();
    private readonly PubgIntegration _pubgIntegration = new();
    private readonly RainbowSixSiegeIntegration _r6Integration = new();
    private IGameIntegration? _activeIntegration;

    private AppSettings _settings;
    private FfmpegLocation _ffmpegLocation = new(false, string.Empty, string.Empty);
    private List<string> _availableEncoders = [];
    private int _webhookPort;
    private bool _isManualRecording;
    private int _replayOrBookmarkPending;
    private bool _isStandbyMode;
    private string? _lastError;
    private DateTimeOffset? _manualStartUtc;
    private RecordingMode? _manualReturnMode;
    private ActiveGameProcess? _currentGame;
    private (string Id, DateTimeOffset StartedAtUtc)? _gameSession;
    private ActiveGameProcess? _pendingModePromptGame;
    private MatchHighlightSession? _activeHighlightSession;
    private readonly TftLocalMatchCapture _tftLocalMatchCapture = new();
    private readonly List<string> _clipsWaitingForMatchDuration = [];
    private readonly Dictionary<string, (double Duration, ClipMetadata? LeagueStats)> _pendingMatchUpdates = [];
    private CancellationTokenSource? _tickCts;
    private Task? _tickTask;
    private Task? _tftReviewTask;
    private CancellationTokenSource? _tftReviewCts;
    private DateTimeOffset _nextTftReviewCheckUtc;
    private readonly object _tftPluginRefreshSync = new();
    private Task<TftReviewToolUpdateStatus>? _tftPluginRefreshTask;
    private DateTimeOffset _nextTftPluginRefreshUtc;
    private static readonly TimeSpan TftPluginRefreshRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TftPluginIdleRecheck = TimeSpan.FromSeconds(3);
    private DateTimeOffset _lastTrashPurgeUtc = DateTimeOffset.MinValue;
    private readonly ConcurrentDictionary<string, TftAugmentReviewProgress> _tftReviewProgress = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _tftBoardPreviewPending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string? Selection, DateTimeOffset Checked, TftAugmentReview? Review)> _tftBoardPreviews = new(StringComparer.Ordinal);
    private Task? _tftBoardPreviewTask;
    private string? _tftBoardPreviewActiveId;
    private readonly ConcurrentDictionary<string, TftAugmentReview> _inProgressTftReviews = new(StringComparer.Ordinal);
    private Dictionary<string, TftAugmentCatalog.Card>? _tftCatalogLookupCache;
    private Dictionary<string, string>? _tftChampionImageLookupCache;

    private sealed class TftPluginLifetime
    {
        private readonly object _workGate = new();
        private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _workCount;
        private bool _closing;
        public CancellationTokenSource Cancellation { get; } = new();
        public CancellationToken Token { get; }
        public volatile bool SupportsLive;
        public volatile ITftPluginCompAnalysis? Composition;

        public TftPluginLifetime(ITftAugmentAnalyzer analyzer)
        {
            Token = Cancellation.Token;
            SupportsLive = TftAugmentPluginLoader.SupportsLiveIntegration(analyzer);
            Composition = TftAugmentPluginLoader.TryCreateCompAnalysis(analyzer);
        }

        public IDisposable? TryAcquire()
        {
            lock (_workGate)
            {
                if (_closing) return null;
                _workCount++;
                return new WorkLease(this);
            }
        }

        public Task Close()
        {
            lock (_workGate)
            {
                _closing = true;
                if (_workCount == 0) _idle.TrySetResult();
            }
            Cancellation.Cancel();
            return _idle.Task;
        }

        private sealed class WorkLease(TftPluginLifetime owner) : IDisposable
        {
            public void Dispose()
            {
                lock (owner._workGate)
                {
                    owner._workCount--;
                    if (owner._closing && owner._workCount == 0) owner._idle.TrySetResult();
                }
            }
        }
    }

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
        public List<TftAugmentClickHint> TftClickHints { get; } = [];
        public List<TftShopActionHint> TftShopActionHints { get; } = [];
        public double TotalDurationSeconds { get; set; }
        public double LatestGameTimeSeconds { get; set; }
        public int? AudioTrackCount { get; set; }
        public ClipMetadata? LatestMetadata { get; set; }
    }

    public AppPaths Paths => _paths;

    public Task ExtractMicrophonePreviewAsync(ClipRecord clip, string outputPath, CancellationToken ct) =>
        new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath)
            .ExtractMicrophonePreviewAsync(clip.FilePath, outputPath, ct);
    public AppSettings CurrentSettings => _settings;
    public EditorProjectStore EditorProjects => _editorProjectStore;
    public SqliteClipRepository Repository => _clipRepo;
    public MonitorLocator MonitorLocator => _monitorLocator;
    public DarktideIntegration Darktide => _darktideIntegration;

    public event Action<RecorderStatusSnapshot>? StatusChanged;
    public event Action<ClipRecord>? ClipCreated;
    public event Action<ClipRecord>? ClipUpdated;
    public event Action<string>? TftAugmentReviewUpdated;
    public event Action<string>? TftItemArtUpdated;
    public event Action<string[]>? TftChampionArtUpdated;
    public event Action<TftAugmentReviewProgress>? TftAugmentReviewProgressChanged;
    public event Action<TftPluginInstallProgress>? TftPluginInstallProgressChanged;
    public event Action<bool>? TftPluginAvailabilityChanged;
    public event Action<TftReviewToolUpdateStatus>? TftReviewToolUpdateStatusChanged;
    public event Action<string>? ClipDeleted;
    public event Action<ToastNotificationEvent>? ToastRequested;
    public event Action<string, string?>? GameExecutableSeen;
    public event Action<AppSettings>? SettingsUpdated;
    public event Action<GameModePromptEvent>? ModePromptRequested;
    public event Action? ModePromptDismissed;

    public OwlRecOrchestrator(AppPaths paths) : this(paths, null) { }

    internal OwlRecOrchestrator(AppPaths paths, TftAugmentCatalog? tftAugmentCatalog,
        TftReviewToolUpdater? reviewToolUpdater = null, Func<ActiveGameProcess?, bool>? tftHostRefreshProcessIdle = null,
        Func<ActiveGameProcess?, TftStandaloneLobbyEvidence.RefreshObservation>? observeTftRefreshPhase = null,
        HttpClient? referenceFeed = null, byte[]? referenceTestPublicKey = null)
    {
        _paths = paths;
        _paths.EnsureDirectories();
        _settingsStore = new SettingsStore(_paths);
        _settings = _settingsStore.Load();
        _lastSavedMiniDashboardMonitorIndex = _settings.MiniDashboardMonitorIndex;
        _editorProjectStore = new EditorProjectStore(_paths);
        _clipRepo = new SqliteClipRepository(_paths.DatabasePath);
        _tftAugmentCatalog = tftAugmentCatalog ??
            new TftAugmentCatalog(_paths.TftAugmentCatalogPath, _paths.LegacyTftAugmentCatalogPath, _paths.TftCacheDir);
        _tftReviewToolUpdater = reviewToolUpdater ?? new TftReviewToolUpdater(_tftAugmentCatalog, AppContext.BaseDirectory);
        _tftReferences = new TftReferenceStore(Path.Combine(paths.TftCacheDir, "references-v1"),
            () => _tftAugmentCatalog.HostRefreshMayUseUserCache && TftAugmentCatalogInstalled && TftPluginFeaturesAvailable,
            referenceFeed, referenceTestPublicKey);
        _tftReferences.Changed += pack => TftReferenceChanged?.Invoke(pack.SetNumber, pack.GamePatch, pack.Revision);
        _observeTftRefreshPhase = observeTftRefreshPhase ?? (tftHostRefreshProcessIdle is null
            ? TftStandaloneLobbyEvidence.ObserveRefreshPhase
            : game => tftHostRefreshProcessIdle(game) ? new(TftStandaloneLobbyEvidence.RefreshPhase.Lobby) : default);
        _pendingTftClientRestart = _tftAugmentCatalog.ReadClientRestartDeferral();
        _tftReviewToolUpdater.Changed += status => TftReviewToolUpdateStatusChanged?.Invoke(VisibleTftUpdateStatus(status));
        _quotaCleaner = new StorageQuotaCleaner(_clipRepo);
        _ffmpegProvisioner = new FfmpegProvisioner(_paths);
        _encoderProber = new EncoderProber();
        _monitorLocator = new MonitorLocator();
        _recorder = new UnifiedSegmentRecorder(_paths, _monitorLocator);
        _coalescer = new EventCoalescer(_recorder.PinBufferFrom);
        _darktideIntegration = new DarktideIntegration(_paths.DarktidePatternsPath);
        _gameDetector = new GameDetectionManager(_monitorLocator, () => _settings);

        _recorder.AudioIsolationUnavailable += () =>
        {
            var (title, detail) = _settings.Language switch
            {
                "en" => ("Some audio sources are unavailable", "Recording continues while Owl.Rec retries the selected apps."),
                "zh-CN" => ("部分音频来源无法使用", "录制会继续，Owl.Rec 会重试捕获所选应用程序的音频。"),
                _ => ("部分音訊來源無法使用", "錄影會繼續，Owl.Rec 會重試擷取所選程式的音訊。"),
            };
            ToastRequested?.Invoke(new ToastNotificationEvent(title, detail, "info"));
        };
        _recorder.RecorderError += msg =>
        {
            _lastError = msg;
            ToastRequested?.Invoke(new ToastNotificationEvent("錄影發生錯誤", msg, "error"));
            PublishStatus();
        };
        _recorder.MicrophoneUnavailable += () =>
        {
            var title = _settings.Language switch
            {
                "en" => "Microphone unavailable",
                "zh-CN" => "无法使用麦克风",
                _ => "無法使用麥克風",
            };
            ToastRequested?.Invoke(new ToastNotificationEvent(title, string.Empty, "info"));
        };

        _gameDetector.GameStarted += OnGameStarted;
        _gameDetector.GameExited += OnGameExited;
        _lolIntegration.TftModeDetected += OnTftModeDetected;

        _coalescer.WindowCompleted += _completedHighlights.Enqueue;
    }

    public void SetWebhookPort(int port) => _webhookPort = port;

    private static string? ConfiguredCs2Executable(AppSettings settings)
    {
        if (!settings.DisclaimerAccepted) return null;
        var profile = settings.GameProfiles.Find(profile =>
            string.Equals(profile.GameId, "cs2", StringComparison.OrdinalIgnoreCase) &&
            profile.RecordingMode != RecordingMode.Disabled);
        var path = profile?.ExecutablePath;
        return string.Equals(Path.GetFileName(path), "cs2.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(path) ? path : null;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _startupReviewToolModule = _tftReviewToolUpdater.SelectStartupModule(() => GetSignedTftUpdateBlocker() is null);

        ActivateInstalledTftPlugin(allowPendingHostRefresh: false);
        var localPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs");
        await _clipRepo.MigrateClipPathsPrefixAsync(Path.Combine(localPrograms, "OWLREC", "Videos"), _settings.OutputDirectory, ct);
        await _clipRepo.MigrateClipPathsPrefixAsync(Path.Combine(localPrograms, "Owl.Rec", "Videos"), _settings.OutputDirectory, ct);
        await PurgeExpiredTrashedClipsAsync(ct);

        _ffmpegLocation = _ffmpegProvisioner.Resolve(_settings.CustomFfmpegPath);
        if (_ffmpegLocation.IsReady)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }

        Cs2Integration.TryEnsureGsiConfigFile(ConfiguredCs2Executable(_settings));
        _gameDetector.Start();
        _tickCts = new CancellationTokenSource();
        _tickTask = Task.Run(() => BackgroundTickLoopAsync(_tickCts.Token), CancellationToken.None);
        PublishStatus();
    }

    public IntPtr ActiveGameWindowHandle => _currentGame?.MainWindowHandle ?? IntPtr.Zero;

    public RecorderStatusSnapshot GetStatusSnapshot()
    {
        var state = _recorder.IsRunning
            ? (!_isStandbyMode && (_isManualRecording || _recorder.CurrentMode is RecordingMode.FullMatch or RecordingMode.FullGame)
                ? RecorderState.RecordingMatch
                : RecorderState.Buffering)
            : (_lastError is not null ? RecorderState.Error : RecorderState.Idle);

        var matchStart = _recorder.MatchStartUtc ?? _manualStartUtc;
        var matchElapsed = matchStart.HasValue && _recorder.IsRunning
            ? Math.Max(0, (DateTimeOffset.UtcNow - matchStart.Value).TotalSeconds)
            : 0;
        var elapsedStart = matchStart ?? _recorder.SessionStartUtc;
        var recordingElapsed = elapsedStart.HasValue && _recorder.IsRunning
            ? Math.Max(0, (DateTimeOffset.UtcNow - elapsedStart.Value).TotalSeconds)
            : 0;

        var configuredEncoder = ResolveConfiguredEncoder();
        var activeEncoder = _recorder.IsRunning && !string.IsNullOrWhiteSpace(_recorder.ActiveEncoder)
            ? _recorder.ActiveEncoder
            : configuredEncoder;

        var mode = _isStandbyMode
            ? RecordingMode.ManualOnly
            : (_currentGame?.Profile.RecordingMode ??
               (_isManualRecording ? RecordingMode.FullMatch : RecordingMode.ReplayBufferAndHighlights));

        return new RecorderStatusSnapshot
        {
            State = state,
            ActiveGameId = _currentGame?.Profile.GameId ?? (_recorder.IsRunning ? "manual" : string.Empty),
            ActiveGameName = _currentGame?.Profile.DisplayName ?? (_isStandbyMode ? "待機錄影" : _recorder.IsRunning ? "螢幕錄影" : string.Empty),
            RecordingMode = mode,
            ActiveEncoder = activeEncoder,
            PendingEncoder = activeEncoder == configuredEncoder ? null : configuredEncoder,
            BufferDurationSeconds = _recorder.CurrentBufferedSeconds,
            MatchElapsedSeconds = matchElapsed,
            RecordingElapsedSeconds = recordingElapsed,
            IsManualRecording = _isManualRecording,
            IsSavingReplay = Volatile.Read(ref _replayOrBookmarkPending) != 0,
            LastError = _lastError,
            FfmpegReady = _ffmpegLocation.IsReady,
            FfmpegPath = _ffmpegLocation.FfmpegPath,
            AvailableEncoders = _availableEncoders,
            WebhookPort = _webhookPort
        };
    }

    public async Task<FfmpegCheckResult> CheckFfmpegAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
    {
        var checkedPath = _settings.CustomFfmpegPath;
        var result = await _ffmpegProvisioner.CheckAsync(checkedPath, progress, ct);
        if (result.Outcome == "probeUnverified") return result;
        // Settings may change while a download is in progress. Do not promote a stale result.
        if (!string.Equals(checkedPath, _settings.CustomFfmpegPath, StringComparison.OrdinalIgnoreCase)) return result;
        var needsEncoderProbe = result.Location != _ffmpegLocation || _availableEncoders.Count == 0;
        _ffmpegLocation = result.Location;
        if (_ffmpegLocation.IsReady && needsEncoderProbe)
        {
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);
        }
        PublishStatus();
        return result;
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
        await _opGate.WaitAsync(ct);
        try
        {
            return await SaveSettingsInternalAsync(updated, ct: ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private readonly object _windowBoundsGate = new();
    private int _lastSavedMiniDashboardMonitorIndex = -1;

    private async Task<AppSettings> SaveSettingsInternalAsync(
        AppSettings updated,
        bool runStorageMaintenance = true,
        CancellationToken ct = default,
        bool preserveWindowBounds = true)
    {
        if (preserveWindowBounds)
        {
            lock (_windowBoundsGate)
            {
                updated.WindowWidth = _settings.WindowWidth;
                updated.WindowHeight = _settings.WindowHeight;
                updated.WindowMaximized = _settings.WindowMaximized;
                if (updated.MiniDashboardMonitorIndex != _lastSavedMiniDashboardMonitorIndex)
                {
                    updated.MiniDashboardLeft = null;
                    updated.MiniDashboardTop = null;
                }
                else
                {
                    updated.MiniDashboardLeft = _settings.MiniDashboardLeft;
                    updated.MiniDashboardTop = _settings.MiniDashboardTop;
                }
            }
        }
        foreach (var profile in updated.GameProfiles)
        {
            var currentProfile = _settings.GameProfiles.Find(current =>
                string.Equals(current.GameId, profile.GameId, StringComparison.OrdinalIgnoreCase));
            if (currentProfile is not null) profile.LastOpenedUtc = currentProfile.LastOpenedUtc;
            if (profile.RecordingMode == RecordingMode.FullGame && !GameProfile.SupportsFullGameRecording(profile.GameId))
            {
                profile.RecordingMode = GameProfile.ResolveSupportedRecordingMode(profile.GameId, profile.RecordingMode, currentProfile?.RecordingMode);
                profile.ModeConfirmed = currentProfile?.ModeConfirmed ?? false;
            }
        }
        var encoderChanged = _settings.EncoderPreference != updated.EncoderPreference ||
            _settings.VideoCodec != updated.VideoCodec;
        var previousCs2Path = ConfiguredCs2Executable(_settings);
        _settings = _settingsStore.Save(updated);
        lock (_windowBoundsGate)
        {
            _lastSavedMiniDashboardMonitorIndex = _settings.MiniDashboardMonitorIndex;
        }
        var cs2Path = ConfiguredCs2Executable(_settings);
        if (!string.Equals(previousCs2Path, cs2Path, StringComparison.OrdinalIgnoreCase))
            Cs2Integration.TryEnsureGsiConfigFile(cs2Path);
        if (!_settings.TftAugmentReviewEnabled)
        {
            _tftReviewCts?.Cancel();
            await StopTftLiveIntegrationAsync(keepBasicCapture: true);
        }
        _ffmpegLocation = _ffmpegProvisioner.Resolve(_settings.CustomFfmpegPath);
        if (_ffmpegLocation.IsReady && _availableEncoders.Count == 0)
            _availableEncoders = await _encoderProber.ProbeAvailableEncodersAsync(_ffmpegLocation.FfmpegPath, ct);

        var activeGame = _currentGame;
        var refreshedProfile = activeGame is null ? null : _settings.GameProfiles.Find(profile =>
            string.Equals(profile.GameId, activeGame.Profile.GameId, StringComparison.OrdinalIgnoreCase));
        // A legacy complete-game capture is allowed to finish; new settings do not restart it mid-game.
        var finishLegacyTftCapture = activeGame is not null && IsTftGame(activeGame.Profile.GameId) &&
            _recorder.IsRunning && _recorder.CurrentMode == RecordingMode.FullGame;
        var confirmedPendingGame = activeGame is not null &&
            _pendingModePromptGame?.ProcessId == activeGame.ProcessId && refreshedProfile is { ModeConfirmed: true };
        if (!finishLegacyTftCapture && activeGame is not null && refreshedProfile is { ModeConfirmed: true } &&
            (activeGame.Profile.RecordingMode != refreshedProfile.RecordingMode || confirmedPendingGame))
        {
            if (confirmedPendingGame)
            {
                _pendingModePromptGame = null;
                ModePromptDismissed?.Invoke();
            }
            await RestartForRecordingModeAsync(activeGame with { Profile = refreshedProfile }, ct);
        }
        else if (!finishLegacyTftCapture && _settings.CaptureSource == CaptureSourceMode.GameWindowWgc && _recorder.IsRunning && !_recorder.IsWindowCapture)
        {
            // A running FFmpeg process keeps its original input, even after settings change.
            var mode = _recorder.CurrentMode;
            var saved = await _recorder.StopAndFinalizeMatchAsync();
            _coalescer.FlushNow()?.BufferPin?.Dispose();
            while (_completedHighlights.TryDequeue(out var discarded)) discarded.BufferPin?.Dispose();
            CleanupActiveHighlightSession();
            if (saved is not null)
                await PersistAndNotifyClipAsync(saved, "已儲存先前的錄影", ct, emitToast: false);
            try
            {
                var game = _currentGame ?? throw new InvalidOperationException(UnifiedSegmentRecorder.WindowUnavailable);
                await _recorder.StartAsync(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath, _settings,
                    _availableEncoders, game.Profile.GameId, game.Profile.DisplayName, mode, game.MainWindowHandle, ct, game.ProcessId,
                    isManualCapture: _isManualRecording);
                if (_isManualRecording) _manualStartUtc = _recorder.MatchStartUtc;
                _lastError = null;
            }
            catch (InvalidOperationException ex) when (IsWindowError(ex.Message))
            {
                ReportWindowError(ex.Message);
            }
        }
        else if (_settings.CaptureSource != CaptureSourceMode.GameWindowWgc && IsWindowError(_lastError))
        {
            _lastError = null;
        }
        _recorder.UpdateLiveSettings(_settings);
        if (!finishLegacyTftCapture && activeGame is not null && refreshedProfile is not null)
        {
            _currentGame = activeGame with { Profile = refreshedProfile };
            _coalescer.PreRollSeconds = refreshedProfile.PreRollSeconds;
            _coalescer.PostRollSeconds = refreshedProfile.PostRollSeconds;
        }
        if (encoderChanged) await ApplyConfiguredEncoderToBufferAsync(ct);

        if (runStorageMaintenance)
        {
            if (_settings.AutoCleanStorage)
            {
                var deleted = await _quotaCleaner.EnforceQuotaAsync(_settings.MaxStorageGb, ct);
                foreach (var id in deleted) ClipDeleted?.Invoke(id);
            }

            await PurgeExpiredTrashedClipsInternalAsync(ct);
        }

        SettingsUpdated?.Invoke(_settings);
        PublishStatus();
        return _settings;
    }

    private string ResolveConfiguredEncoder() =>
        EncoderProber.ResolveEncoder(_settings.EncoderPreference, _settings.VideoCodec, _availableEncoders);

    private async Task ApplyConfiguredEncoderToBufferAsync(CancellationToken ct)
    {
        if (!_ffmpegLocation.IsReady || !_recorder.IsRunning || _recorder.ActiveEncoder == ResolveConfiguredEncoder() ||
            _isManualRecording || _recorder.CurrentMode is not (RecordingMode.ReplayBufferAndHighlights or RecordingMode.ManualOnly) ||
            _recorder.GameMatchClock is { DurationSeconds: null } || _activeHighlightSession is not null)
        {
            return;
        }

        try
        {
            await FlushHighlightsAsync();
            CleanupActiveHighlightSession();
            if (_isStandbyMode)
                await StartStandbyCaptureAsync(ct);
            else if (_currentGame is { } game)
                await StartGameCaptureAsync(game, _recorder.CurrentMode, ct);
            else
                return;

            _lastError = null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The preference is already saved. Report a launch failure through the recorder status.
            ReportRecordingError(ex);
        }
    }

    private async Task RestartForRecordingModeAsync(ActiveGameProcess game, CancellationToken ct)
    {
        if (_activeIntegration is { } integration)
        {
            DetachIntegration(integration);
            await integration.StopMonitoringAsync();
            _activeIntegration = null;
        }

        try
        {
            await FlushHighlightsAsync();
            if (_recorder.IsRunning)
                await StopRecorderCoreAsync(ct);
            CleanupActiveHighlightSession();
            if (!game.Profile.GameId.Equals("lol", StringComparison.OrdinalIgnoreCase))
            {
                _recorder.GameMatchClock = null;
                _clipsWaitingForMatchDuration.Clear();
            }
            _currentGame = game;
            _lastError = null;
            if (_settings.DisclaimerAccepted && _ffmpegLocation.IsReady)
                await StartGameRecordingInternalAsync(game, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ReportRecordingError(ex);
        }
    }

    public Task<AppSettings> ResetSettingsToDefaultsAsync(CancellationToken ct = default) =>
        ResetSettingsSectionAsync("system", ct);

    public async Task<AppSettings> ResetSettingsSectionAsync(string section, CancellationToken ct = default)
    {
        var key = section?.Trim().ToLowerInvariant() ?? string.Empty;
        await _opGate.WaitAsync(ct);
        try
        {
            var defaults = new AppSettings
            {
                DisclaimerAccepted = _settings.DisclaimerAccepted
            };
            defaults.Normalize();

            if (key is "system" or "all")
            {
                return await SaveSettingsInternalAsync(defaults, runStorageMaintenance: false, ct, preserveWindowBounds: false);
            }

            var current = _settingsStore.Load();
            switch (key)
            {
                case "general":
                    current.Language = defaults.Language;
                    current.UiZoomPercent = defaults.UiZoomPercent;
                    current.NotificationScalePercent = defaults.NotificationScalePercent;
                    current.CloseBehavior = defaults.CloseBehavior;
                    current.StartWithWindows = defaults.StartWithWindows;
                    current.StartMinimizedToTray = defaults.StartMinimizedToTray;
                    current.ReleaseWebViewOnTray = defaults.ReleaseWebViewOnTray;
                    current.AutoHideToTrayOnRecording = defaults.AutoHideToTrayOnRecording;
                    current.AutoRestoreMainOnGameEnd = defaults.AutoRestoreMainOnGameEnd;
                    current.EnableMiniDashboard = defaults.EnableMiniDashboard;
                    current.MiniDashboardMonitorIndex = defaults.MiniDashboardMonitorIndex;
                    current.MiniDashboardLeft = null;
                    current.MiniDashboardTop = null;
                    current.EnableSoundFeedback = defaults.EnableSoundFeedback;
                    current.SoundFeedbackVolume = defaults.SoundFeedbackVolume;
                    current.EnableManualToastOverlay = defaults.EnableManualToastOverlay;
                    current.EnableDetectionToast = defaults.EnableDetectionToast;
                    current.EnableAutoEventToast = defaults.EnableAutoEventToast;
                    current.EnableAutoToastOverlay = defaults.EnableAutoToastOverlay;
                    current.EnableToastOverlay = defaults.EnableToastOverlay;
                    break;

                case "recording":
                    current.CaptureSource = defaults.CaptureSource;
                    current.MonitorIndex = defaults.MonitorIndex;
                    current.Resolution = defaults.Resolution;
                    current.Fps = defaults.Fps;
                    current.VideoBitrateKbps = defaults.VideoBitrateKbps;
                    current.ReplayBufferSeconds = defaults.ReplayBufferSeconds;
                    current.ReplayPostSeconds = defaults.ReplayPostSeconds;
                    current.VideoCodec = defaults.VideoCodec;
                    current.EncoderPreference = defaults.EncoderPreference;
                    current.Audio = new AudioSettings();
                    current.Hotkeys = new HotkeySettings();
                    break;

                case "storage":
                    current.OutputDirectoryIsCustom = false;
                    current.OutputDirectory = defaults.OutputDirectory;
                    current.MaxStorageGb = defaults.MaxStorageGb;
                    current.TrashRetentionDays = defaults.TrashRetentionDays;
                    current.AutoCleanStorage = defaults.AutoCleanStorage;
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(section), section, "未知的設定分頁");
            }

            return await SaveSettingsInternalAsync(current, runStorageMaintenance: false, ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<AppSettings> MergeAutoScannedProfilesAsync(
        string scannedVersion,
        IReadOnlyList<GameProfile> discoveredProfiles,
        CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var next = _settingsStore.Load();
            next.LastAutoScannedVersion = scannedVersion;
            var comparer = StringComparer.OrdinalIgnoreCase;

            foreach (var candidate in discoveredProfiles)
            {
                var exists = next.GameProfiles.Any(g =>
                    comparer.Equals(g.GameId, candidate.GameId) ||
                    (!string.IsNullOrWhiteSpace(candidate.ExecutablePath) &&
                     !string.IsNullOrWhiteSpace(g.ExecutablePath) &&
                     comparer.Equals(g.ExecutablePath, candidate.ExecutablePath)) ||
                    candidate.ProcessNames.Any(pn => g.ProcessNames.Any(ep =>
                        comparer.Equals(Path.GetFileNameWithoutExtension(ep), Path.GetFileNameWithoutExtension(pn)))));
                if (!exists)
                {
                    next.GameProfiles.Add(candidate);
                }
            }

            return await SaveSettingsInternalAsync(next, ct: ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private static readonly HashSet<string> MigratedMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".ts", ".flv",
        ".jpg", ".jpeg", ".png", ".webp"
    };

    internal static bool IsProtectedDirectory(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        string norm;
        try
        {
            norm = Path.GetFullPath(fullPath).TrimEnd('\\', '/');
        }
        catch
        {
            return true;
        }

        if (string.IsNullOrEmpty(norm)) return true;
        var root = Path.GetPathRoot(norm)?.TrimEnd('\\', '/');
        if (string.Equals(norm, root, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(norm) is null)
        {
            return true;
        }

        if (InstallationLayout.IsProtectedProgramDirectory(norm, AppContext.BaseDirectory))
        {
            return true;
        }

        var protectedSpecialFolders = new[]
        {
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData
        };

        foreach (var sf in protectedSpecialFolders)
        {
            var sfPath = Environment.GetFolderPath(sf);
            if (!string.IsNullOrWhiteSpace(sfPath) &&
                string.Equals(norm, Path.GetFullPath(sfPath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var downloads = Path.Combine(userProfile, "Downloads").TrimEnd('\\', '/');
            if (string.Equals(norm, Path.GetFullPath(downloads).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<StorageMigrationResult> MigrateOutputDirectoryAsync(
        string targetDirectory,
        bool deleteOldFolder,
        IProgress<StorageMigrationProgress>? progress = null,
        CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var currentOld = _settings.OutputDirectory ?? string.Empty;
            if (_recorder.IsRunning || _isManualRecording)
            {
                return new StorageMigrationResult(
                    false, "RecordingActive", currentOld, targetDirectory ?? string.Empty,
                    0, 0, 0, 0, 0, false, null);
            }

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                return new StorageMigrationResult(
                    false, "InvalidTarget", currentOld, string.Empty,
                    0, 0, 0, 0, 0, false, null);
            }

            string oldDir;
            string newDir;
            try
            {
                oldDir = Path.GetFullPath(currentOld).TrimEnd('\\', '/');
                newDir = Path.GetFullPath(targetDirectory.Trim()).TrimEnd('\\', '/');
            }
            catch
            {
                return new StorageMigrationResult(
                    false, "InvalidTarget", currentOld, targetDirectory,
                    0, 0, 0, 0, 0, false, null);
            }

            if (string.Equals(oldDir, newDir, StringComparison.OrdinalIgnoreCase))
            {
                return new StorageMigrationResult(
                    false, "SameDirectory", oldDir, newDir,
                    0, 0, 0, 0, 0, false, null);
            }

            var oldPrefix = oldDir + Path.DirectorySeparatorChar;
            if (newDir.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return new StorageMigrationResult(
                    false, "TargetInsideSource", oldDir, newDir,
                    0, 0, 0, 0, 0, false, null);
            }

            if ((Directory.Exists(oldDir) && File.GetAttributes(oldDir).HasFlag(FileAttributes.ReparsePoint)) ||
                (Directory.Exists(newDir) && File.GetAttributes(newDir).HasFlag(FileAttributes.ReparsePoint)))
            {
                return new StorageMigrationResult(
                    false, "ReparsePointNotSupported", oldDir, newDir,
                    0, 0, 0, 0, 0, false, null);
            }

            try
            {
                Directory.CreateDirectory(newDir);
                var probe = Path.Combine(newDir, $".owlrec-write-test.{Guid.NewGuid():N}.tmp");
                await File.WriteAllTextAsync(probe, "ok", ct);
                File.Delete(probe);
            }
            catch
            {
                return new StorageMigrationResult(
                    false, "TargetNotWritable", oldDir, newDir,
                    0, 0, 0, 0, 0, false, null);
            }

            progress?.Report(new StorageMigrationProgress("Scanning", 2, 0, 0, 0, 0));

            var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeClips = await _clipRepo.GetClipsAsync(new ClipQueryFilter { TrashOnly = false }, ct);
            var trashedClips = await _clipRepo.GetClipsAsync(new ClipQueryFilter { TrashOnly = true }, ct);
            foreach (var clip in activeClips.Concat(trashedClips))
            {
                if (!string.IsNullOrWhiteSpace(clip.FilePath))
                {
                    knownPaths.Add(Path.GetFullPath(clip.FilePath));
                }
            }
            foreach (var proj in _editorProjectStore.LoadAll())
            {
                foreach (var seg in proj.Segments)
                {
                    if (!string.IsNullOrWhiteSpace(seg.FilePath))
                    {
                        knownPaths.Add(Path.GetFullPath(seg.FilePath));
                    }
                }
            }

            var isOldProtected = IsProtectedDirectory(oldDir);
            var filesToMove = new List<(string FullPath, long Length)>();
            long totalBytes = 0;

            if (Directory.Exists(oldDir))
            {
                var montagesPrefix = Path.Combine(oldDir, "Montages") + Path.DirectorySeparatorChar;
                foreach (var file in EnumerateFilesSafe(oldDir))
                {
                    ct.ThrowIfCancellationRequested();
                    string fullFile;
                    try { fullFile = Path.GetFullPath(file); } catch { continue; }

                    var isKnown = knownPaths.Contains(fullFile);
                    var inMontages = fullFile.StartsWith(montagesPrefix, StringComparison.OrdinalIgnoreCase);
                    var ext = Path.GetExtension(fullFile);
                    var isMedia = MigratedMediaExtensions.Contains(ext);

                    if (isOldProtected)
                    {
                        if (!isKnown && !(inMontages && isMedia)) continue;
                    }
                    else
                    {
                        if (!isKnown && !isMedia) continue;
                    }

                    try
                    {
                        var len = new FileInfo(fullFile).Length;
                        filesToMove.Add((fullFile, len));
                        totalBytes += len;
                    }
                    catch { }
                }
            }

            var exactPathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var movedCount = 0;
            var skippedCount = 0;
            var failedCount = 0;
            long copiedBytes = 0;
            var totalFiles = filesToMove.Count;
            var sameVolume = string.Equals(
                Path.GetPathRoot(oldDir),
                Path.GetPathRoot(newDir),
                StringComparison.OrdinalIgnoreCase);

            progress?.Report(new StorageMigrationProgress("Moving", 5, 0, totalFiles, 0, totalBytes));

            for (var i = 0; i < totalFiles; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (srcPath, fileLen) = filesToMove[i];
                var fileName = Path.GetFileName(srcPath);
                if (!File.Exists(srcPath))
                {
                    skippedCount++;
                    continue;
                }

                var rel = Path.GetRelativePath(oldDir, srcPath);
                var dstPath = Path.Combine(newDir, rel);
                var dstParent = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrEmpty(dstParent))
                {
                    Directory.CreateDirectory(dstParent);
                }

                dstPath = ResolveUniqueDestinationPath(dstPath);

                try
                {
                    if (sameVolume)
                    {
                        File.Move(srcPath, dstPath);
                        copiedBytes += fileLen;
                    }
                    else
                    {
                        var baseBytes = copiedBytes;
                        await MoveCrossVolumeAsync(srcPath, dstPath, fileLen, bytesThisFile =>
                        {
                            var currentTotal = baseBytes + bytesThisFile;
                            var pct = totalBytes > 0
                                ? 5 + (int)Math.Round(85.0 * Math.Clamp((double)currentTotal / totalBytes, 0, 1))
                                : 5 + (int)Math.Round(85.0 * (i + 1) / Math.Max(1, totalFiles));
                            progress?.Report(new StorageMigrationProgress(
                                "Moving", Math.Clamp(pct, 5, 90), i, totalFiles, currentTotal, totalBytes, fileName));
                        }, ct);
                        copiedBytes = baseBytes + fileLen;
                    }

                    exactPathMap[srcPath] = dstPath;
                    movedCount++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    failedCount++;
                }

                var donePct = totalBytes > 0
                    ? 5 + (int)Math.Round(85.0 * Math.Clamp((double)copiedBytes / totalBytes, 0, 1))
                    : 5 + (int)Math.Round(85.0 * (i + 1) / Math.Max(1, totalFiles));
                progress?.Report(new StorageMigrationProgress(
                    "Moving", Math.Clamp(donePct, 5, 90), i + 1, totalFiles, copiedBytes, totalBytes, fileName));
            }

            progress?.Report(new StorageMigrationProgress("UpdatingDatabase", 92, totalFiles, totalFiles, copiedBytes, totalBytes));
            var updatedClips = await _clipRepo.RewriteClipPathsAsync(exactPathMap, oldDir, newDir, ct);
            var updatedSegments = _editorProjectStore.MigrateSegmentPaths(exactPathMap, oldDir, newDir);

            var nextSettings = _settingsStore.Load();
            nextSettings.OutputDirectory = newDir;
            nextSettings.OutputDirectoryIsCustom = true;
            await SaveSettingsInternalAsync(nextSettings, runStorageMaintenance: false, ct: ct);

            var oldFolderDeleted = false;
            string? preservedReason = null;

            if (deleteOldFolder && Directory.Exists(oldDir))
            {
                progress?.Report(new StorageMigrationProgress("CleaningOldFolder", 96, totalFiles, totalFiles, copiedBytes, totalBytes));
                if (isOldProtected)
                {
                    preservedReason = "ProtectedFolder";
                }
                else if (failedCount > 0)
                {
                    preservedReason = "SomeFilesFailed";
                }
                else
                {
                    DeleteEmptySubdirectories(oldDir);
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(oldDir).Any())
                        {
                            Directory.Delete(oldDir, recursive: false);
                            oldFolderDeleted = true;
                        }
                        else
                        {
                            preservedReason = "NotEmpty";
                        }
                    }
                    catch
                    {
                        preservedReason = "DeleteFailed";
                    }
                }
            }

            progress?.Report(new StorageMigrationProgress("Done", 100, totalFiles, totalFiles, copiedBytes, totalBytes));
            return new StorageMigrationResult(
                true, null, oldDir, newDir,
                movedCount, skippedCount, failedCount,
                updatedClips, updatedSegments,
                oldFolderDeleted, preservedReason);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private static IEnumerable<string> EnumerateFilesSafe(string rootDir)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { continue; }
            foreach (var f in files) yield return f;

            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var sub in subDirs)
            {
                try
                {
                    if (!File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                    {
                        stack.Push(sub);
                    }
                }
                catch { }
            }
        }
    }

    private static string ResolveUniqueDestinationPath(string candidatePath)
    {
        if (!File.Exists(candidatePath)) return candidatePath;
        var dir = Path.GetDirectoryName(candidatePath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(candidatePath);
        var ext = Path.GetExtension(candidatePath);
        for (var idx = 2; idx < 10_000; idx++)
        {
            var next = Path.Combine(dir, $"{stem} ({idx}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static async Task MoveCrossVolumeAsync(
        string sourcePath,
        string destinationPath,
        long expectedLength,
        Action<long> onProgress,
        CancellationToken ct)
    {
        var tempPath = destinationPath + $".{Guid.NewGuid():N}.owlrec-moving.tmp";
        try
        {
            const int bufferSize = 1024 * 1024;
            await using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true))
            await using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, useAsync: true))
            {
                var buffer = new byte[bufferSize];
                long written = 0;
                long lastReport = 0;
                while (true)
                {
                    var read = await src.ReadAsync(buffer, ct);
                    if (read <= 0) break;
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    written += read;
                    if (written - lastReport >= 4 * 1024 * 1024 || written == expectedLength)
                    {
                        lastReport = written;
                        onProgress(written);
                    }
                }
                await dst.FlushAsync(ct);
            }

            var verifiedLen = new FileInfo(tempPath).Length;
            if (verifiedLen != expectedLength)
            {
                throw new IOException($"Copy verification failed for {sourcePath}: expected {expectedLength} bytes, got {verifiedLen}.");
            }

            File.Move(tempPath, destinationPath, overwrite: false);
            File.Delete(sourcePath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private static void DeleteEmptySubdirectories(string rootDir)
    {
        string[] subDirs;
        try { subDirs = Directory.GetDirectories(rootDir); } catch { return; }

        foreach (var sub in subDirs)
        {
            try
            {
                if (File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint)) continue;
                DeleteEmptySubdirectories(sub);
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                {
                    Directory.Delete(sub, recursive: false);
                }
            }
            catch { }
        }
    }

    private static bool IsWindowError(string? message) =>
        message is UnifiedSegmentRecorder.WindowUnavailable or UnifiedSegmentRecorder.WindowCaptureFailed
            or UnifiedSegmentRecorder.WindowBorderlessUnavailable;

    private void ReportWindowError(string message)
    {
        _isStandbyMode = false;
        _isManualRecording = false;
        _manualStartUtc = null;
        _manualReturnMode = null;
        _lastError = message;
        PublishStatus();
    }

    private void ReportRecordingError(Exception exception)
    {
        if (IsWindowError(exception.Message))
            ReportWindowError(exception.Message);
        else
        {
            _lastError = exception.Message;
            if (!_recorder.IsRunning)
            {
                _isStandbyMode = false;
                _isManualRecording = false;
                _manualStartUtc = null;
                _manualReturnMode = null;
            }
            PublishStatus();
        }

        var (title, detail) = (_settings.Language, exception.Message) switch
        {
            ("en", UnifiedSegmentRecorder.WindowBorderlessUnavailable)
                => ("Recording did not start", "Allow borderless capture in Windows, or select DXGI to record the entire display."),
            ("zh-CN", UnifiedSegmentRecorder.WindowBorderlessUnavailable)
                => ("未开始录制", "请在 Windows 允许无边框捕获，或选择 DXGI 录制整个屏幕。"),
            (_, UnifiedSegmentRecorder.WindowBorderlessUnavailable)
                => ("未開始錄影", "請在 Windows 允許無框擷取，或選擇 DXGI 錄製整個螢幕。"),
            ("en", UnifiedSegmentRecorder.WindowUnavailable or UnifiedSegmentRecorder.WindowCaptureFailed)
                => ("Recording unavailable", "Make sure the game window is visible and try again."),
            ("zh-CN", UnifiedSegmentRecorder.WindowUnavailable or UnifiedSegmentRecorder.WindowCaptureFailed)
                => ("无法录制", "请确认游戏窗口可见后重试。"),
            (_, UnifiedSegmentRecorder.WindowUnavailable or UnifiedSegmentRecorder.WindowCaptureFailed)
                => ("無法錄影", "請確認遊戲視窗可見後重試。"),
            ("en", _) => ("Recording error", exception.Message),
            ("zh-CN", _) => ("录制错误", exception.Message),
            _ => ("錄影錯誤", exception.Message)
        };
        ToastRequested?.Invoke(new ToastNotificationEvent(title, detail, "error"));
    }

    public async Task StartManualBufferAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            if (_tftRestartReserved) return;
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
            _isStandbyMode = true;
            await StartStandbyCaptureAsync(ct);

            ToastRequested?.Invoke(new ToastNotificationEvent(
                "已啟動待機錄影",
                $"{_settings.Hotkeys.SaveReplay} 存重播 · 前 {_settings.ReplayBufferSeconds}s / 後 {_settings.ReplayPostSeconds}s",
                "info"));
            PublishStatus();
        }
        catch (InvalidOperationException ex) when (IsWindowError(ex.Message))
        {
            ReportWindowError(ex.Message);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private Task StartStandbyCaptureAsync(CancellationToken ct) =>
        _recorder.StartAsync(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath, _settings, _availableEncoders,
            _currentGame?.Profile.GameId ?? "generic", _currentGame?.Profile.DisplayName ?? "待機錄影",
            RecordingMode.ManualOnly, _currentGame?.MainWindowHandle ?? IntPtr.Zero, ct, _currentGame?.ProcessId);

    public async Task StopRecorderAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            await StopRecorderCoreAsync(ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task StopRecorderCoreAsync(CancellationToken ct)
    {
        var wasFullMatch = _isManualRecording ||
            _recorder.CurrentMode is RecordingMode.FullMatch or RecordingMode.FullGame;
        var saved = await _recorder.StopAndFinalizeMatchAsync(ct: ct);
        _isManualRecording = false;
        _isStandbyMode = false;
        _manualStartUtc = null;
        _manualReturnMode = null;

        if (saved is not null)
        {
            await PersistAndNotifyClipAsync(saved, "已儲存完整錄影", ct, isAutoEvent: false);
        }
        else if (wasFullMatch)
        {
            ToastRequested?.Invoke(new ToastNotificationEvent(
                "錄影已停止",
                "未產出可匯出的錄影檔案（未進入對局或分段尚不足）",
                "info"));
        }

        PublishStatus();
    }

    public async Task ToggleManualRecordingAsync(CancellationToken ct = default)
    {
        try
        {
            await ToggleManualRecordingCoreAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ReportRecordingError(ex);
        }
    }

    private async Task ToggleManualRecordingCoreAsync(CancellationToken ct)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            if (_tftRestartReserved) return;
            if (_isManualRecording && _recorder.IsRunning)
            {
                var returnMode = _manualReturnMode;
                var canKeepBuffer = returnMode.HasValue &&
                    (_isStandbyMode || _currentGame is { Profile.RecordingMode: not RecordingMode.Disabled });

                if (canKeepBuffer && returnMode is { } targetBufferMode)
                {
                    var activeGameName = _currentGame?.Profile.DisplayName ?? "手動錄影";
                    var savedBuffered = await _recorder.FinalizeMatchAsync(
                        overrideTitle: $"{activeGameName} 手動錄影 {DateTimeOffset.Now:MM/dd HH:mm}",
                        matchMetadata: null,
                        matchEndUtc: DateTimeOffset.UtcNow,
                        keepBufferRunning: true,
                        ct: ct,
                        restoreMode: targetBufferMode);

                    _isManualRecording = false;
                    _manualStartUtc = null;
                    _manualReturnMode = null;
                    ResumeTftReviewWhenIdle();

                    if (savedBuffered is not null)
                    {
                        var notifyText = _currentGame?.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights
                            ? "已儲存手動錄影（精華模式持續待機中）"
                            : "已儲存手動錄影";
                        await PersistAndNotifyClipAsync(savedBuffered, notifyText, ct, isAutoEvent: false);
                    }
                    else
                    {
                        ToastRequested?.Invoke(new ToastNotificationEvent(
                            "手動錄影已停止",
                            "未產出可匯出的錄影檔案（錄影時間或分段尚不足）",
                            "info"));
                    }

                    await ApplyConfiguredEncoderToBufferAsync(ct);
                    PublishStatus();
                    return;
                }

                var savedStandalone = await _recorder.StopAndFinalizeMatchAsync(ct: ct);
                _isManualRecording = false;
                _isStandbyMode = false;
                _manualStartUtc = null;
                _manualReturnMode = null;
                ResumeTftReviewWhenIdle();

                if (savedStandalone is not null)
                {
                    await PersistAndNotifyClipAsync(savedStandalone, "已儲存手動錄影", ct, isAutoEvent: false);
                }
                else
                {
                    ToastRequested?.Invoke(new ToastNotificationEvent(
                        "錄影已停止",
                        "未產出可匯出的錄影檔案（錄影時間或分段尚不足）",
                        "info"));
                }

                if (_currentGame is { Profile.RecordingMode: RecordingMode.ReplayBufferAndHighlights } activeGame)
                {
                    await StartGameRecordingInternalAsync(activeGame, ct);
                }

                PublishStatus();
                return;
            }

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

            if (_recorder.IsRunning &&
                _recorder.CurrentMode is RecordingMode.ReplayBufferAndHighlights or RecordingMode.ManualOnly)
            {
                var previousBufferMode = _recorder.CurrentMode;
                var manualStart = DateTimeOffset.UtcNow;
                if (await _recorder.BeginBufferedManualRecordingAsync(manualStart))
                {
                    _manualReturnMode = previousBufferMode;
                    _lastError = null;
                    _isManualRecording = true;
                    _manualStartUtc = manualStart;
                    PauseTftReviewForActiveMatch();

                    var activeProfile = _currentGame?.Profile;
                    ToastRequested?.Invoke(new ToastNotificationEvent(
                        "開始手動錄影",
                        $"{_settings.Hotkeys.SaveReplay} 書籤 · {_settings.Hotkeys.ToggleRecording} 停止並儲存",
                        "record"));
                    PublishStatus();
                    return;
                }
            }

            if (_recorder.IsRunning)
            {
                await StopRecorderCoreAsync(ct);
                return;
            }

            _lastError = null;
            _isStandbyMode = false;
            _isManualRecording = true;
            _manualStartUtc = DateTimeOffset.UtcNow;
            _manualReturnMode = null;
            PauseTftReviewForActiveMatch();

            var gameId = _currentGame?.Profile.GameId ?? "generic";
            var gameName = _currentGame?.Profile.DisplayName ?? "螢幕錄影";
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
                _currentGame?.ProcessId,
                isManualCapture: true);

            ToastRequested?.Invoke(new ToastNotificationEvent(
                "開始螢幕錄影",
                $"{_settings.Hotkeys.SaveReplay} 書籤 · {_settings.Hotkeys.ToggleRecording} 停止並儲存",
                "record"));
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public Task<ClipRecord?> SaveInstantReplayAsync(CancellationToken ct = default) =>
        TriggerReplayOrBookmarkAsync(ct);

    public async Task<ClipRecord?> TriggerReplayOrBookmarkAsync(CancellationToken ct = default)
    {
        var acceptedReplay = false;
        try
        {
            if (_tftRestartReserved) return null;
            if (_recorder.IsRunning && (_isManualRecording ||
                _recorder.CurrentMode is RecordingMode.FullMatch or RecordingMode.FullGame))
            {
                AddManualBookmark();
                return null;
            }
            if (Interlocked.CompareExchange(ref _replayOrBookmarkPending, 1, 0) != 0) return null;
            acceptedReplay = true;
            if (_tftRestartReserved) return null;
            PublishStatus();
            return await TriggerReplayOrBookmarkCoreAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ReportRecordingError(ex);
            return null;
        }
        finally
        {
            if (acceptedReplay)
            {
                Interlocked.Exchange(ref _replayOrBookmarkPending, 0);
                PublishStatus();
            }
        }
    }

    private async Task<ClipRecord?> TriggerReplayOrBookmarkCoreAsync(CancellationToken ct)
    {
        if (!_settings.DisclaimerAccepted || !_ffmpegLocation.IsReady)
        {
            var (title, hint) = (_settings.Language, _settings.DisclaimerAccepted) switch
            {
                ("en", true) => ("FFmpeg unavailable", "Install FFmpeg in Owl.Rec settings."),
                ("zh-CN", true) => ("找不到 FFmpeg", "请在 Owl.Rec 设置中安装 FFmpeg。"),
                (_, true) => ("找不到 FFmpeg", "請在 Owl.Rec 設定中安裝 FFmpeg。"),
                ("en", false) => ("Recording is unavailable", "Open Owl.Rec and accept the recording terms."),
                ("zh-CN", false) => ("无法录制", "请开启 Owl.Rec 并同意录制条款。"),
                _ => ("無法錄影", "請開啟 Owl.Rec 並同意錄影條款。")
            };
            ToastRequested?.Invoke(new ToastNotificationEvent(title, hint, "error"));
            return null;
        }

        if (!_recorder.IsRunning)
            await RetryGameCaptureAsync(ct);

        // Replays need footage and bookmarks need an active recording.
        if (!_recorder.IsRunning)
        {
            var (title, hint) = _settings.Language switch
            {
                "en" => ("No recording in progress", "Start standby recording or enter a game before saving a replay."),
                "zh-CN" => ("当前没有录制", "启动待机录制或进入游戏后即可保存回放。"),
                _ => ("目前沒有錄影", "啟動待機錄影或進入遊戲後即可儲存重播。")
            };
            ToastRequested?.Invoke(new ToastNotificationEvent(title, hint, "info"));
            return null;
        }

        // Dispatch based on the active recorder pipeline state/mode so Standby mode saves a replay even when a FullMatch game sits idle in menu.
        if (_isManualRecording || _recorder.CurrentMode is RecordingMode.FullMatch or RecordingMode.FullGame)
        {
            AddManualBookmark();
            return null;
        }

        var triggerUtc = DateTimeOffset.UtcNow;
        var triggerSessionId = _recorder.CurrentSessionId;
        var preSec = _settings.ReplayBufferSeconds;
        var postSec = _settings.ReplayPostSeconds;
        var start = triggerUtc.AddSeconds(-preSec);
        var gameId = _currentGame?.Profile.GameId ?? "generic";
        var gameName = _currentGame?.Profile.DisplayName ?? (_isStandbyMode ? "待機錄影" : "即時重播");

        var acceptedTitle = _settings.Language switch
        {
            "en" => "Replay marked",
            "zh-CN" => "已标记即时回放",
            _ => "已標記即時重播"
        };
        ToastRequested?.Invoke(new ToastNotificationEvent(acceptedTitle, string.Empty, "bookmark"));

        if (postSec > 0) await Task.Delay(TimeSpan.FromSeconds(postSec), ct);

        var end = triggerUtc.AddSeconds(postSec);
        var replayTitle = $"{gameName} 精彩重播 {triggerUtc.ToLocalTime():HH:mm:ss}";

        await _opGate.WaitAsync(ct);
        try
        {
            if (!_recorder.IsRunning || !string.Equals(_recorder.CurrentSessionId, triggerSessionId, StringComparison.Ordinal))
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("重播已取消", "錄影工作階段在重播結束前已切換或停止", "info"));
                return null;
            }

            var clip = await _recorder.SaveRangeAsync(
                start,
                end,
                ClipType.ManualReplay,
                replayTitle,
                gameId,
                gameName,
                ct: ct);

            if (clip is not null)
            {
                await PersistAndNotifyClipAsync(clip, string.Empty, ct, emitToast: false);
            }
            else
            {
                ToastRequested?.Invoke(new ToastNotificationEvent("重播儲存失敗", "目前重播分片尚不足以匯出", "error"));
            }

            return clip;
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task RetryGameCaptureAsync(CancellationToken ct)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            if (_recorder.IsRunning || _lastError is null ||
                _currentGame is not { Profile.RecordingMode: not RecordingMode.Disabled } game)
                return;

            var mode = GameLaunchMode(game.Profile);
            await StartGameCaptureAsync(game, mode, ct);
            if (game.Profile.RecordingMode == RecordingMode.FullMatch && mode != RecordingMode.FullMatch &&
                _recorder.GameMatchClock is { DurationSeconds: null } clock && IsCurrentGame(clock.GameId))
                await _recorder.BeginBufferedMatchAsync(game.Profile.GameId, clock.StartUtc);

            _lastError = null;
            PublishStatus();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public void AddManualBookmark(string label = "精彩書籤")
    {
        if (!_recorder.IsRunning)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var clock = _recorder.GameMatchClock;
        var start = clock?.StartUtc ?? _activeHighlightSession?.MatchStartUtc ?? _recorder.MatchStartUtc;
        var gameTimeSec = (now - start)?.TotalSeconds;
        if (gameTimeSec < 0 || (clock?.DurationSeconds is double matchEnd && gameTimeSec > matchEnd))
            gameTimeSec = null;

        _recorder.RecordTimelineEvent(TimelineEventType.Bookmark, label, now, gameTimeSec);

        if (_currentGame?.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights && !_isManualRecording)
        {
            var gameId = _currentGame.Profile.GameId;
            _coalescer.PreRollSeconds = _currentGame.Profile.PreRollSeconds;
            _coalescer.PostRollSeconds = _currentGame.Profile.PostRollSeconds;
            _coalescer.PushEvent(new DetectedGameEvent(gameId, TimelineEventType.Bookmark, label, now, null, gameTimeSec));
        }

        string bookmarkHint;
        if (gameTimeSec.HasValue)
        {
            var ts = TimeSpan.FromSeconds(gameTimeSec.Value);
            var formatted = ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
            bookmarkHint = $"已於 {formatted} 標記「{label}」";
        }
        else
        {
            bookmarkHint = $"已於目前錄影時間軸標記「{label}」";
        }
        ToastRequested?.Invoke(new ToastNotificationEvent("已新增時間軸書籤", bookmarkHint, "bookmark"));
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

        var eventHint = _recorder.IsRunning
            ? $"已標記於時間軸 · 來源：{gameId}"
            : $"目前未在錄影中，未寫入時間軸 · 來源：{gameId}";
        ToastRequested?.Invoke(new ToastNotificationEvent(
            $"偵測到事件：{label}",
            eventHint,
            "bookmark",
            IsAutoEvent: true,
            Category: ToastCategory.AutoEvent));
    }

    public async Task<ClipRecord> ExportSelectionAsync(string clipId, IReadOnlyList<VideoRange> ranges,
        double? targetSizeMb, bool clipboardOnly, SelectionNames? names, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ClipSelection.Validate(ranges);
        if (targetSizeMb is not (null or 10 or 25)) throw new ArgumentOutOfRangeException(nameof(targetSizeMb));
        var source = await _clipRepo.GetClipByIdAsync(clipId, ct)
            ?? throw new InvalidOperationException("找不到指定的影片。");
        if (!File.Exists(source.FilePath)) throw new FileNotFoundException("找不到影片檔案。");
        var sessionSelection = ranges.Any(range => range.SourceClipId is not null);
        List<ClipRecord> sessionClips = [];
        List<(ClipRecord Clip, VideoRange Range)> parts = [];
        if (sessionSelection)
        {
            var sessionId = source.Metadata?.GameSessionId;
            if (string.IsNullOrEmpty(sessionId) || source.ClipType == ClipType.TrimmedExport || source.DeletedAtUtc.HasValue)
                throw new InvalidOperationException("找不到這次遊戲的錄影。");
            sessionClips = (await _clipRepo.GetClipsAsync(new ClipQueryFilter { GameId = source.GameId, Search = sessionId }, ct))
                .Where(clip => clip.GameId == source.GameId && clip.ClipType != ClipType.TrimmedExport &&
                               clip.Metadata?.GameSessionId == sessionId)
                .ToList();
            var byId = sessionClips.ToDictionary(clip => clip.Id, StringComparer.Ordinal);
            foreach (var range in ranges)
            {
                if (range.SourceClipId is null || !byId.TryGetValue(range.SourceClipId, out var member) ||
                    !File.Exists(member.FilePath) || range.EndSeconds > member.DurationSeconds + 0.001)
                    throw new InvalidOperationException("有片段已移除或超出錄影範圍，請重新選取。");
                parts.Add((member, range));
            }
        }

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var codec = targetSizeMb.HasValue || clipboardOnly ? VideoCodec.H264 : _settings.VideoCodec;
        var encoder = targetSizeMb.HasValue ? DiscordExport.Encoder : EncoderProber.ResolveEncoder(_settings.EncoderPreference, codec, _availableEncoders);
        var id = Guid.NewGuid().ToString("N");
        var dir = Path.GetDirectoryName(source.FilePath) ?? _settings.OutputDirectory;
        var output = new ClipRecord
        {
            Id = id, GameId = source.GameId, GameName = source.GameName, ClipType = ClipType.TrimmedExport
        };
        string name;
        if (clipboardOnly)
        {
            dir = Path.Combine(_paths.DataRoot, "Clipboard");
            Directory.CreateDirectory(dir);
            // The clipboard holds a file reference. Keep it available for later paste.
            foreach (var old in new DirectoryInfo(dir).EnumerateFiles("Owl.Rec-*.mp4"))
            {
                try { if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) old.Delete(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            name = $"Owl.Rec-{id}.mp4";
        }
        else
        {
            if (sessionSelection)
                ClipSelection.RebaseSession(source, output, parts, sessionClips, names);
            else
                ClipSelection.Rebase(source, output, ranges, names);
            var stem = SanitizeFileName(output.Title);
            if (stem.Length > 100) stem = stem[..(char.IsHighSurrogate(stem[99]) ? 99 : 100)];
            name = targetSizeMb.HasValue
                ? $"{stem}_{id[..8]}({(int)targetSizeMb.Value}mb).mp4"
                : $"{stem}_trim_{id[..8]}.mp4";
        }
        var path = Path.Combine(dir, name);
        var thumb = Path.Combine(_paths.ThumbnailsDir, $"{id}.jpg");
        output.FilePath = path;
        try
        {
            if (sessionSelection && parts.Any(part => part.Clip.Id != parts[0].Clip.Id))
            {
                var dimensions = _settings.Resolution switch
                {
                    VideoResolutionPreset.P720 => (Width: 1280, Height: 720),
                    VideoResolutionPreset.P1440 => (Width: 2560, Height: 1440),
                    VideoResolutionPreset.P2160 => (Width: 3840, Height: 2160),
                    _ => (Width: 1920, Height: 1080)
                };
                var segments = parts.Select(part => new EditorSegment
                {
                    FilePath = part.Clip.FilePath,
                    TrimStartSeconds = part.Range.StartSeconds,
                    TrimEndSeconds = part.Range.EndSeconds
                }).ToList();
                var tracks = 0;
                foreach (var file in segments.Select(seg => seg.FilePath).Distinct(StringComparer.OrdinalIgnoreCase))
                    tracks = Math.Max(tracks, await exporter.CountAudioStreamsAsync(file, ct));
                tracks = Math.Min(tracks, targetSizeMb.HasValue ? 1 : 2);
                await exporter.ExportMontageAsync(segments, path, dimensions.Width, dimensions.Height,
                    _settings.Fps, targetSizeMb, encoder, progress, ct, sessionAudioTracks: tracks);
            }
            else
            {
                var input = sessionSelection ? parts[0].Clip.FilePath : source.FilePath;
                await exporter.ExportSelectionAsync(input, path, ranges, targetSizeMb, encoder, progress, ct);
            }
            var exportedMedia = clipboardOnly
                ? (DurationSeconds: await exporter.ProbeDurationSecondsAsync(path, ct), AudioTracks: 0)
                : await exporter.ProbeExportMediaAsync(path, ct);
            output.DurationSeconds = exportedMedia.DurationSeconds;
            if (output.DurationSeconds <= 0) throw new InvalidOperationException("片段沒有可播放的畫面。");
            output.FileSizeBytes = new FileInfo(path).Length;
            if (clipboardOnly) return output;

            await exporter.GenerateThumbnailAsync(path, thumb, output.DurationSeconds * 0.25, ct);
            output.ThumbnailPath = File.Exists(thumb) ? thumb : string.Empty;
            output.Metadata ??= new ClipMetadata();
            output.Metadata.EncoderUsed = encoder;
            output.Metadata.ShareTargetMb = targetSizeMb;
            output.Metadata.AudioTrackCount = exportedMedia.AudioTracks;
        }
        catch
        {
            try { File.Delete(path); File.Delete(thumb); } catch { }
            throw;
        }
        await PersistAndNotifyClipAsync(output, targetSizeMb.HasValue ? $"Discord {targetSizeMb}MB 匯出完成" : "裁切匯出完成", ct);
        return output;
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
        var actualFps = request.Fps > 0 ? request.Fps : _settings.Fps;

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var targetCodec = request.TargetSizeMb is > 0 ? VideoCodec.H264 : _settings.VideoCodec;
        var encoder = request.TargetSizeMb is > 0 ? DiscordExport.Encoder : EncoderProber.ResolveEncoder(_settings.EncoderPreference, targetCodec, _availableEncoders);

        var outId = Guid.NewGuid().ToString("N");
        var montagesDir = Path.Combine(_settings.OutputDirectory, "Montages");
        Directory.CreateDirectory(montagesDir);
        var baseName = SanitizeFileName(string.IsNullOrWhiteSpace(request.OutputTitle) ? $"Montage_{DateTimeOffset.Now:yyyyMMdd_HHmmss}" : request.OutputTitle);
        var outPath = Path.Combine(montagesDir, $"{baseName}_{outId[..5]}.mp4");
        var thumbPath = Path.Combine(_paths.ThumbnailsDir, $"{outId}.jpg");

        await exporter.ExportMontageWithFormatAsync(
            resolvedSegments,
            outPath,
            targetW,
            targetH,
            request.Fps > 0 ? request.Fps : _settings.Fps,
            request.TargetSizeMb,
            encoder,
            progress,
            ct,
            sessionAudioTracks: null,
            renderedFormat: (height, rate) => { actualRes = $"{height}p"; actualFps = rate; });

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
                Fps = actualFps
            }
        };

        await PersistAndNotifyClipAsync(montageClip, "合輯匯出完成", ct);
        return montageClip;
    }

    public async Task DeleteClipAsync(string clipId, CancellationToken ct = default)
    {
        var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
        if (clip is null) return;

        if (_settings.TrashRetentionDays <= 0)
        {
            await PermanentDeleteClipAsync(clipId, ct);
            return;
        }

        if (await _clipRepo.SoftDeleteClipAsync(clipId, DateTimeOffset.UtcNow, ct))
        {
            ClipDeleted?.Invoke(clipId);
            PublishStatus();
        }
    }

    public async Task<int> DeleteClipsBatchAsync(IReadOnlyList<string> clipIds, CancellationToken ct = default)
    {
        if (_settings.TrashRetentionDays <= 0)
        {
            return await PermanentDeleteClipsBatchAsync(clipIds, ct);
        }

        var moved = await _clipRepo.SoftDeleteClipsBatchAsync(clipIds, DateTimeOffset.UtcNow, ct);
        if (moved > 0)
        {
            foreach (var clipId in clipIds.Distinct())
            {
                ClipDeleted?.Invoke(clipId);
            }
            PublishStatus();
        }
        return moved;
    }

    public async Task<bool> RestoreClipAsync(string clipId, CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var restored = await _clipRepo.RestoreClipAsync(clipId, ct);
            if (restored)
            {
                var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
                if (clip is not null)
                {
                    ClipCreated?.Invoke(clip);
                }
                PublishStatus();
            }
            return restored;
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<int> RestoreClipsBatchAsync(IReadOnlyList<string> clipIds, CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var restored = await _clipRepo.RestoreClipsBatchAsync(clipIds, ct);
            if (restored > 0)
            {
                foreach (var id in clipIds.Distinct())
                {
                    var clip = await _clipRepo.GetClipByIdAsync(id, ct);
                    if (clip is not null)
                    {
                        ClipCreated?.Invoke(clip);
                    }
                }
                PublishStatus();
            }
            return restored;
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<bool> PermanentDeleteClipAsync(string clipId, CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
            if (clip is null) return false;

            var deleted = await _clipRepo.DeleteClipAsync(clipId, ct);
            if (deleted)
            {
                try { if (File.Exists(clip.FilePath)) File.Delete(clip.FilePath); } catch { }
                try { if (File.Exists(clip.ThumbnailPath)) File.Delete(clip.ThumbnailPath); } catch { }
                ClipDeleted?.Invoke(clipId);
                PublishStatus();
            }
            return deleted;
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<int> PermanentDeleteClipsBatchAsync(IReadOnlyList<string> clipIds, CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            return await PermanentDeleteClipsBatchInternalAsync(clipIds, onlyIfTrashed: false, ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<int> EmptyTrashAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var trashed = await _clipRepo.GetAllTrashedClipsAsync(ct);
            if (trashed.Count == 0) return 0;
            return await PermanentDeleteClipsBatchInternalAsync(trashed.Select(c => c.Id).ToList(), onlyIfTrashed: true, ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task<int> PurgeExpiredTrashedClipsAsync(CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            return await PurgeExpiredTrashedClipsInternalAsync(ct);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task<int> PurgeExpiredTrashedClipsInternalAsync(CancellationToken ct)
    {
        _lastTrashPurgeUtc = DateTimeOffset.UtcNow;
        var days = Math.Clamp(_settings.TrashRetentionDays, 0, 30);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var expired = await _clipRepo.GetExpiredTrashedClipsAsync(cutoff, ct);
        if (expired.Count == 0) return 0;
        return await PermanentDeleteClipsBatchInternalAsync(expired.Select(c => c.Id).ToList(), onlyIfTrashed: true, ct);
    }

    private async Task<int> PermanentDeleteClipsBatchInternalAsync(IReadOnlyList<string> clipIds, bool onlyIfTrashed, CancellationToken ct)
    {
        var deletedCount = 0;
        foreach (var clipId in clipIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var clip = await _clipRepo.GetClipByIdAsync(clipId, ct);
            if (clip is null) continue;

            var deleted = onlyIfTrashed
                ? await _clipRepo.DeleteTrashedClipIfStillTrashedAsync(clipId, ct)
                : await _clipRepo.DeleteClipAsync(clipId, ct);
            if (deleted)
            {
                try { if (File.Exists(clip.FilePath)) File.Delete(clip.FilePath); } catch { }
                try { if (File.Exists(clip.ThumbnailPath)) File.Delete(clip.ThumbnailPath); } catch { }
                deletedCount++;
                ClipDeleted?.Invoke(clipId);
            }
        }

        if (deletedCount > 0) PublishStatus();
        return deletedCount;
    }

    public Task<int> SetFavoriteBatchAsync(IEnumerable<string> clipIds, bool isFavorite, CancellationToken ct = default)
        => _clipRepo.SetFavoriteBatchAsync(clipIds, isFavorite, ct);

    internal GameProfile ResolveOrRegisterProfile(ActiveGameProcess game, out bool addedNewProfile)
    {
        addedNewProfile = false;
        var incoming = game.Profile;
        var comparer = StringComparer.OrdinalIgnoreCase;

        var canonicalGame = GameProfile.TryResolveCanonicalGame(game.ProcessName, game.ExecutablePath)
            ?? incoming.ProcessNames.Select(pn => GameProfile.TryResolveCanonicalGame(pn, null)).FirstOrDefault(r => r is not null);
        if (canonicalGame is { } canon)
        {
            var existingCanon = _settings.GameProfiles.FirstOrDefault(p => comparer.Equals(p.GameId, canon.GameId))
                ?? _settings.GameProfiles.FirstOrDefault(p =>
                    !comparer.Equals(p.GameId, "generic") &&
                    (p.ProcessNames.Any(pn => canon.CanonicalProcesses.Contains(Path.GetFileNameWithoutExtension(pn), comparer)) ||
                     (!string.IsNullOrWhiteSpace(game.ExecutablePath) &&
                      !string.IsNullOrWhiteSpace(p.ExecutablePath) &&
                      comparer.Equals(p.ExecutablePath, game.ExecutablePath))));
            if (existingCanon is not null)
            {
                var mergedProcs = existingCanon.ProcessNames
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(pn => !string.IsNullOrWhiteSpace(pn))
                    .Select(pn => pn!)
                    .Concat(canon.CanonicalProcesses)
                    .Distinct(comparer)
                    .ToList();
                if (!comparer.Equals(existingCanon.GameId, canon.GameId) ||
                    mergedProcs.Count != existingCanon.ProcessNames.Count)
                {
                    existingCanon.GameId = canon.GameId;
                    existingCanon.ProcessNames = mergedProcs;
                    addedNewProfile = true;
                }
                return existingCanon;
            }

            var createdCanon = new GameProfile
            {
                GameId = canon.GameId,
                DisplayName = canon.DisplayName,
                ProcessNames = [.. canon.CanonicalProcesses],
                RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                IsBuiltIn = false,
                ModeConfirmed = false,
                EventFilter = new GameEventFilter(),
                PreRollSeconds = 30,
                PostRollSeconds = 8,
                ExecutablePath = game.ExecutablePath
            };
            _settings.GameProfiles.Add(createdCanon);
            addedNewProfile = true;
            return createdCanon;
        }

        if (!comparer.Equals(incoming.GameId, "generic"))
        {
            var existing = _settings.GameProfiles.FirstOrDefault(p => comparer.Equals(p.GameId, incoming.GameId));
            if (existing is not null)
            {
                return existing;
            }
        }

        var procClean = Path.GetFileNameWithoutExtension(game.ProcessName ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(procClean))
        {
            var byProc = _settings.GameProfiles.FirstOrDefault(p =>
                !comparer.Equals(p.GameId, "generic") &&
                (p.ProcessNames.Any(pn => comparer.Equals(Path.GetFileNameWithoutExtension(pn), procClean)) ||
                 (!string.IsNullOrWhiteSpace(game.ExecutablePath) &&
                  !string.IsNullOrWhiteSpace(p.ExecutablePath) &&
                  comparer.Equals(p.ExecutablePath, game.ExecutablePath))));
            if (byProc is not null)
            {
                return byProc;
            }

            // First time encountering this fullscreen game: register a dedicated GameProfile with ModeConfirmed = false.
            var slug = new string(procClean.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
            if (string.IsNullOrWhiteSpace(slug)) slug = "game";
            var candidateId = $"auto_{slug}";
            if (_settings.GameProfiles.Any(p => comparer.Equals(p.GameId, candidateId)))
            {
                candidateId = $"auto_{slug}_{Guid.NewGuid().ToString("N")[..4]}";
            }

            var created = new GameProfile
            {
                GameId = candidateId,
                DisplayName = procClean,
                ProcessNames = [procClean],
                RecordingMode = RecordingMode.FullGame,
                IsBuiltIn = false,
                ModeConfirmed = false,
                EventFilter = new GameEventFilter(),
                PreRollSeconds = 30,
                PostRollSeconds = 5,
                ExecutablePath = game.ExecutablePath
            };
            _settings.GameProfiles.Add(created);
            addedNewProfile = true;
            return created;
        }

        return incoming;
    }

    private async void OnGameStarted(ActiveGameProcess game)
    {
        await _opGate.WaitAsync();
        try
        {
            if (_tftRestartReserved) return;
            _lastError = null;
            _isStandbyMode = false;

            var profile = ResolveOrRegisterProfile(game, out _);
            if (!string.IsNullOrWhiteSpace(game.ExecutablePath) && string.IsNullOrWhiteSpace(profile.ExecutablePath))
            {
                profile.ExecutablePath = game.ExecutablePath;
            }

            profile.LastOpenedUtc = DateTimeOffset.UtcNow;
            _settings = _settingsStore.Save(_settings);
            SettingsUpdated?.Invoke(_settings);

            if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
            {
                GameExecutableSeen?.Invoke(profile.GameId, game.ExecutablePath);
            }

            var resolvedGame = game with { Profile = profile };
            _currentGame = resolvedGame;
            _gameSession = GetGameSession(game.ProcessId);

            if (_activeIntegration is not null)
            {
                DetachIntegration(_activeIntegration);
                await _activeIntegration.StopMonitoringAsync();
                _activeIntegration = null;
            }

            if (!_settings.DisclaimerAccepted || !_ffmpegLocation.IsReady)
            {
                PublishStatus();
                return;
            }

            if (!profile.ModeConfirmed && !string.Equals(profile.GameId, "generic", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(profile.GameId, "lol", StringComparison.OrdinalIgnoreCase))
                {
                    _activeIntegration = _lolIntegration;
                    await _lolIntegration.StartMonitoringAsync(
                        resolvedGame.ProcessId,
                        resolvedGame.ExecutablePath ?? profile.ExecutablePath,
                        probeTftOnly: true);
                }

                _pendingModePromptGame = resolvedGame;
                ModePromptRequested?.Invoke(new GameModePromptEvent(
                    profile.GameId,
                    profile.DisplayName,
                    SupportsRuntimeAutoEvents(profile),
                    SupportsRuntimeMatchBoundaries(profile)));
                PublishStatus();
                return;
            }

            await StartGameRecordingInternalAsync(resolvedGame, CancellationToken.None);
            PublishStatus();
        }
        catch (Exception ex)
        {
            ReportRecordingError(ex);
        }
        finally
        {
            _opGate.Release();
        }
    }

    public async Task ApplyPendingGameModeChoiceAsync(int choiceIndex, CancellationToken ct = default)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            var pending = _pendingModePromptGame;
            if (pending is null) return;

            var supportsEvents = SupportsRuntimeAutoEvents(pending.Profile);
            var supportsMatch = SupportsRuntimeMatchBoundaries(pending.Profile);
            if (choiceIndex == 1 && (!GameProfile.SupportsHighlightsRecording(pending.Profile.GameId) || (!supportsEvents && !IsTftGame(pending.Profile.GameId))))
            {
                return;
            }
            if (choiceIndex == 2 && !supportsMatch)
            {
                return;
            }
            if (choiceIndex == 3 && !GameProfile.SupportsFullGameRecording(pending.Profile.GameId)) return;

            var chosenMode = choiceIndex switch
            {
                1 => RecordingMode.ReplayBufferAndHighlights,
                2 => RecordingMode.FullMatch,
                3 => RecordingMode.FullGame,
                4 => RecordingMode.ManualOnly,
                5 => RecordingMode.Disabled,
                _ => (RecordingMode?)null
            };
            if (chosenMode is null) return;

            var savedProfile = _settings.GameProfiles.FirstOrDefault(p =>
                string.Equals(p.GameId, pending.Profile.GameId, StringComparison.OrdinalIgnoreCase));
            if (savedProfile is null)
            {
                savedProfile = pending.Profile;
                _settings.GameProfiles.Add(savedProfile);
            }

            savedProfile.RecordingMode = chosenMode.Value;
            savedProfile.ModeConfirmed = true;
            _settings = _settingsStore.Save(_settings);
            SettingsUpdated?.Invoke(_settings);

            _pendingModePromptGame = null;
            ModePromptDismissed?.Invoke();

            var updatedGame = pending with { Profile = savedProfile };
            if (_currentGame is not null && _currentGame.ProcessId == pending.ProcessId)
            {
                _currentGame = updatedGame;
            }

            var isDeferredFullMatch = chosenMode.Value == RecordingMode.FullMatch &&
                UsesBufferedFullMatch(savedProfile.GameId);
            var modeLabel = chosenMode.Value switch
            {
                RecordingMode.ReplayBufferAndHighlights when IsTftGame(savedProfile.GameId) && !supportsEvents =>
                    $"戰棋手動重播待機 · 按 {_settings.Hotkeys.SaveReplay} 存重播",
                RecordingMode.ReplayBufferAndHighlights => $"精華模式 · {_settings.Hotkeys.SaveReplay} 重播 / {_settings.Hotkeys.ToggleRecording} 錄影",
                RecordingMode.FullMatch => isDeferredFullMatch
                    ? $"僅限對局待機 · 按 {_settings.Hotkeys.SaveReplay} 存重播"
                    : $"僅限對局 · 開錄後按 {_settings.Hotkeys.SaveReplay} 加書籤",
                RecordingMode.FullGame => $"完整遊戲 · 啟動即錄影，按 {_settings.Hotkeys.SaveReplay} 標記書籤",
                RecordingMode.ManualOnly => $"僅手動錄影 · 按 {_settings.Hotkeys.SaveReplay} 存重播",
                _ => "已停用自動錄影，可隨時於「遊戲錄製規則」變更"
            };

            ToastRequested?.Invoke(new ToastNotificationEvent(
                $"{savedProfile.DisplayName} 錄影模式已設定",
                modeLabel,
                chosenMode.Value == RecordingMode.Disabled ? "info" : "success",
                IsAutoEvent: false));

            if (chosenMode.Value != RecordingMode.Disabled && _settings.DisclaimerAccepted && _ffmpegLocation.IsReady)
            {
                // Preserve an active Screen Recording instead of silently discarding it when switching to the chosen game mode.
                if (_isManualRecording && _recorder.IsRunning)
                {
                    var savedManual = await _recorder.StopAndFinalizeMatchAsync(ct: ct);
                    _isManualRecording = false;
                    _manualStartUtc = null;
                    if (savedManual is not null)
                    {
                        await PersistAndNotifyClipAsync(savedManual, "已儲存先前的螢幕錄影", ct, isAutoEvent: false);
                    }
                }
                await StartGameRecordingInternalAsync(updatedGame, ct);
            }

            PublishStatus();
        }
        catch (InvalidOperationException ex) when (IsWindowError(ex.Message))
        {
            ReportWindowError(ex.Message);
        }
        finally
        {
            _opGate.Release();
        }
    }

    private async Task StartGameRecordingInternalAsync(ActiveGameProcess game, CancellationToken ct)
    {
        var gameId = game.Profile.GameId.ToLowerInvariant();
        if (!_ffmpegLocation.IsReady)
        {
            return;
        }

        if (game.Profile.RecordingMode == RecordingMode.Disabled)
        {
            // Keep lightweight TFT-mode detection alive on League of Legends.exe so entering
            // Teamfight Tactics still activates TFT's own profile when LoL recording is disabled.
            if (gameId == "lol")
            {
                _activeIntegration = _lolIntegration;
                await _lolIntegration.StartMonitoringAsync(game.ProcessId, game.ExecutablePath ?? game.Profile.ExecutablePath, probeTftOnly: true, ct);
            }
            return;
        }

        _isStandbyMode = false;
        _coalescer.PreRollSeconds = game.Profile.PreRollSeconds;
        _coalescer.PostRollSeconds = game.Profile.PostRollSeconds;
        await StartGameIntegrationAsync(game, gameId, ct);

        var launchMode = GameLaunchMode(game.Profile);
        await StartGameCaptureAsync(game, launchMode, ct);
        if (launchMode is RecordingMode.FullGame or RecordingMode.FullMatch)
        {
            PauseTftReviewForActiveMatch();
        }
        var message = game.Profile.RecordingMode switch
        {
            RecordingMode.ManualOnly => $"僅手動 · {_settings.Hotkeys.SaveReplay} 重播 / {_settings.Hotkeys.ToggleRecording} 錄影",
            RecordingMode.FullGame => $"遊戲錄影中 · {_settings.Hotkeys.SaveReplay} 書籤",
            RecordingMode.FullMatch when launchMode == RecordingMode.FullMatch
                => $"對局錄影中 · {_settings.Hotkeys.SaveReplay} 書籤",
            RecordingMode.FullMatch => $"開局自動錄影 · {_settings.Hotkeys.SaveReplay} 存重播",
            _ => $"精華模式 · {_settings.Hotkeys.SaveReplay} 重播 / {_settings.Hotkeys.ToggleRecording} 錄影"
        };
        ToastRequested?.Invoke(new ToastNotificationEvent(
            $"偵測到 {game.Profile.DisplayName}", message,
            launchMode is RecordingMode.FullGame or RecordingMode.FullMatch ? "record" : "info",
            IsAutoEvent: true, Category: ToastCategory.Detection));
    }

    private RecordingMode GameLaunchMode(GameProfile profile) => ResolveGameLaunchMode(profile);

    internal static RecordingMode ResolveGameLaunchMode(GameProfile profile)
    {
        if (profile.RecordingMode == RecordingMode.FullMatch && GameProfile.HasUnverifiedFullMatchBoundaries(profile))
            return RecordingMode.ManualOnly;

        var mode = GameProfile.ResolveSupportedRecordingMode(profile.GameId, profile.RecordingMode);
        return mode == RecordingMode.FullMatch &&
            (UsesBufferedFullMatch(profile.GameId) || !GameProfile.SupportsFullGameRecording(profile.GameId))
            ? RecordingMode.ReplayBufferAndHighlights // Keep the pre-match replay buffer until the automatic start signal.
            : mode;
    }

    private static bool IsTftGame(string gameId) => string.Equals(gameId, "tft", StringComparison.OrdinalIgnoreCase);

    private bool NeedsInstalledTftCaptureExtras() => _activeIntegration is TeamfightTacticsIntegration { HasCaptureExtras: false } &&
        _settings.TftAugmentReviewEnabled && TftAugmentCatalogInstalled;
    private static bool SupportsRuntimeAutoEvents(GameProfile profile) => GameProfile.SupportsAutoEvents(profile);
    private static bool SupportsRuntimeMatchBoundaries(GameProfile profile) => GameProfile.SupportsMatchBoundaries(profile);

    private Task StartGameCaptureAsync(ActiveGameProcess game, RecordingMode mode, CancellationToken ct) =>
        _recorder.StartAsync(
            _ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath, _settings, _availableEncoders,
            game.Profile.GameId, game.Profile.DisplayName, mode, game.MainWindowHandle, ct, game.ProcessId);

    internal IGameIntegration CreateTftRecordingIntegration(RecordingMode mode)
    {
        if (mode == RecordingMode.Disabled) return new GenericGameIntegration("tft");
        var extras = CreateTftCaptureExtras();
        if (mode == RecordingMode.ManualOnly && extras is null) return new GenericGameIntegration("tft");
        return new TeamfightTacticsIntegration(extras, automaticHighlights: mode != RecordingMode.ManualOnly);
    }

    private async Task StartGameIntegrationAsync(ActiveGameProcess game, string gameId, CancellationToken ct)
    {
        IGameIntegration? tftRecording = null;
        if (IsTftGame(gameId))
        {
            await StopTftLiveIntegrationAsync();
            tftRecording = CreateTftRecordingIntegration(game.Profile.RecordingMode);
            _tftIntegration = tftRecording as ITftLiveGameIntegration;
        }
        _activeIntegration = gameId switch
        {
            "lol" => _lolIntegration,
            "darktide" => _darktideIntegration,
            "tft" => tftRecording!,
            "riot_valorant" => _valorantIntegration,
            "riot_lor" => _lorIntegration,
            "apex_legends" => _apexIntegration,
            "overwatch2" => _ow2Integration,
            "cs2" => _cs2Integration,
            "pubg" => _pubgIntegration,
            "r6_siege" => _r6Integration,
            _ => new GenericGameIntegration(game.Profile.GameId)
        };

        AttachIntegration(_activeIntegration);
        if (_activeIntegration == _lolIntegration)
            await _lolIntegration.StartMonitoringAsync(game.ProcessId, game.ExecutablePath ?? game.Profile.ExecutablePath, probeTftOnly: false, ct);
        else if (_activeIntegration is ITftLiveGameIntegration tft)
            await tft.StartMonitoringAsync(game.ProcessId, game.ExecutablePath ?? game.Profile.ExecutablePath,
                standaloneClient: game.ProcessName.Equals("TFTClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase),
                () => (_settings.TftRerollHotkey, _settings.TftBuyXpHotkey), ct);
        else if (_activeIntegration == _cs2Integration)
            await _cs2Integration.StartMonitoringAsync(game.ProcessId, game.ExecutablePath ?? game.Profile.ExecutablePath, ct);
        else
            await _activeIntegration.StartMonitoringAsync(game.ProcessId, ct);
    }

    private async void OnGameExited(ActiveGameProcess game)
    {
        await _opGate.WaitAsync();
        try
        {
            if (_currentGame?.ProcessId != game.ProcessId) return;
            if (_pendingModePromptGame is not null)
            {
                _pendingModePromptGame = null;
                ModePromptDismissed?.Invoke();
            }

            MatchResultInfo? result = null;
            if (_activeIntegration is not null)
            {
                var integration = _activeIntegration;
                _activeIntegration = null;
                DetachIntegration(integration);
                if (UsesBufferedFullMatch(integration.GameId))
                    integration.MatchEnded += CaptureResult;
                try { await integration.StopMonitoringAsync(); }
                catch (Exception ex) { ReportRecordingError(ex); }
                finally { integration.MatchEnded -= CaptureResult; }
                if (integration is ITftLiveGameIntegration tft) result ??= tft.LastMatchResult;
            }

            if (result is { IsAbandonedBoundary: true } abandoned &&
                _currentGame?.Profile.RecordingMode == RecordingMode.FullMatch && !_isManualRecording)
            {
                await _recorder.AbandonBufferedAutomaticMatchAsync(abandoned.GameId);
                result = null;
            }

            CompleteGameMatchClock(result, result?.TimestampUtc ?? DateTimeOffset.UtcNow);
            await UpdatePendingMatchClipsAsync(CancellationToken.None);

            if (result is not null && _currentGame?.Profile.RecordingMode != RecordingMode.ManualOnly)
            {
                await FinalizeMatchAsync(result, keepBufferRunning: false);
            }
            else
            {
                await FlushHighlightsAsync();
            }

            if (_recorder.IsRunning || _recorder.MatchStartUtc.HasValue)
            {
                var saved = await _recorder.StopAndFinalizeMatchAsync();
                if (saved is not null)
                {
                    await PersistAndNotifyClipAsync(
                        saved,
                        _isManualRecording ? "已儲存手動錄影" : "已儲存整場對局",
                        CancellationToken.None,
                        isAutoEvent: !_isManualRecording);
                    await QueueTftAugmentReviewAsync(saved);
                }
            }

            if (result is not null) await SaveCompletedTftMatchEvidenceAsync(result);

            void CaptureResult(MatchResultInfo end)
            {
                if (end.IsAbandonedBoundary || CanApplyMatchBoundary(_currentGame?.Profile.RecordingMode, end.IsEstimatedBoundary))
                    result = end;
            }
        }
        catch (Exception ex)
        {
            ReportRecordingError(ex);
        }
        finally
        {
            try
            {
                if (_currentGame?.ProcessId == game.ProcessId)
                {
                    CleanupActiveHighlightSession();
                    _recorder.GameMatchClock = null;
                    _tftLocalMatchCapture.Clear();
                    _clipsWaitingForMatchDuration.Clear();
                    _currentGame = null;
                    _gameSession = null;
                    _isManualRecording = false;
                    _isStandbyMode = false;
                    _manualStartUtc = null;
                    _manualReturnMode = null;
                    ResumeTftReviewWhenIdle();
                    PublishStatus();
                }
            }
            finally
            {
                _opGate.Release();
            }
        }
    }

    private void AttachIntegration(IGameIntegration integration)
    {
        integration.MatchStarted += OnMatchStarted;
        integration.MatchEnded += OnMatchEnded;
        integration.GameEventDetected += OnGameEventDetected;
        if (integration is TeamfightTacticsIntegration tft)
            tft.StandaloneFinalBoardAvailable += OnTftStandaloneFinalBoardAvailable;
    }

    private void DetachIntegration(IGameIntegration integration)
    {
        integration.MatchStarted -= OnMatchStarted;
        integration.MatchEnded -= OnMatchEnded;
        integration.GameEventDetected -= OnGameEventDetected;
        if (integration is TeamfightTacticsIntegration tft)
            tft.StandaloneFinalBoardAvailable -= OnTftStandaloneFinalBoardAvailable;
    }

    private static bool UsesRiotMatchBuffer(string gameId) =>
        gameId.Equals("tft", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("riot_valorant", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("riot_lor", StringComparison.OrdinalIgnoreCase);

    private static bool IsContinuousOcrSessionGame(string gameId) =>
        gameId.Equals("apex_legends", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("overwatch2", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("cs2", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("pubg", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("r6_siege", StringComparison.OrdinalIgnoreCase);

    private static bool UsesBufferedFullMatch(string gameId) =>
        UsesRiotMatchBuffer(gameId) || IsContinuousOcrSessionGame(gameId) ||
        gameId.Equals("lol", StringComparison.OrdinalIgnoreCase) ||
        gameId.Equals("darktide", StringComparison.OrdinalIgnoreCase);

    // Match-only recording must not use lobby or partial-game hints that are useful for highlights.
    internal static bool CanApplyMatchBoundary(RecordingMode? mode, bool isEstimatedBoundary) =>
        mode != RecordingMode.FullMatch || !isEstimatedBoundary;

    private bool IsCurrentGame(string gameId) =>
        string.Equals(_currentGame?.Profile.GameId, gameId, StringComparison.OrdinalIgnoreCase);

    private async void OnTftModeDetected(string? gameMode)
    {
        await _opGate.WaitAsync();
        try
        {
            if (_currentGame is null || !IsCurrentGame("lol")) return;

            var tftProfile = _settings.GameProfiles.FirstOrDefault(p =>
                string.Equals(p.GameId, "tft", StringComparison.OrdinalIgnoreCase));
            if (tftProfile is null)
            {
                tftProfile = new GameProfile
                {
                    GameId = "tft",
                    DisplayName = "聯盟戰棋",
                    ProcessNames = ["TFTClient-Win64-Shipping"],
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    IsBuiltIn = true,
                    ModeConfirmed = false,
                    EventFilter = new GameEventFilter(),
                    PreRollSeconds = 30,
                    PostRollSeconds = 8,
                    ExecutablePath = _currentGame.ExecutablePath
                };
                _settings.GameProfiles.Add(tftProfile);
            }
            else if (string.IsNullOrWhiteSpace(tftProfile.ExecutablePath) && !string.IsNullOrWhiteSpace(_currentGame.ExecutablePath))
            {
                tftProfile.ExecutablePath = _currentGame.ExecutablePath;
            }

            tftProfile.LastOpenedUtc = DateTimeOffset.UtcNow;
            _settings = _settingsStore.Save(_settings);
            SettingsUpdated?.Invoke(_settings);

            if (_pendingModePromptGame is not null &&
                string.Equals(_pendingModePromptGame.Profile.GameId, "lol", StringComparison.OrdinalIgnoreCase))
            {
                _pendingModePromptGame = null;
                ModePromptDismissed?.Invoke();
            }

            if (_activeIntegration is not null)
            {
                DetachIntegration(_activeIntegration);
                await _activeIntegration.StopMonitoringAsync();
                _activeIntegration = null;
            }

            if (_recorder.IsRunning && !_isManualRecording)
            {
                await _recorder.StopAndDiscardAsync();
            }

            CleanupActiveHighlightSession();
            _recorder.GameMatchClock = null;
            _clipsWaitingForMatchDuration.Clear();

            var switched = _currentGame with { Profile = tftProfile };
            _currentGame = switched;

            if (!tftProfile.ModeConfirmed)
            {
                _pendingModePromptGame = switched;
                ModePromptRequested?.Invoke(new GameModePromptEvent(
                    tftProfile.GameId,
                    tftProfile.DisplayName,
                    SupportsRuntimeAutoEvents(tftProfile),
                    SupportsRuntimeMatchBoundaries(tftProfile)));
                PublishStatus();
                return;
            }

            await StartGameRecordingInternalAsync(switched, CancellationToken.None);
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

    private async void OnMatchStarted(MatchInfo info)
    {
        await _opGate.WaitAsync();
        try
        {
            if (_currentGame is null || !IsCurrentGame(info.GameId) || !_ffmpegLocation.IsReady) return;
            if (_currentGame.Profile.RecordingMode == RecordingMode.Disabled) return;

            if (!CanApplyMatchBoundary(_currentGame.Profile.RecordingMode, info.IsEstimatedBoundary)) return;

            var matchStartUtc = info.TimestampUtc.AddSeconds(-(info.GameTimeSeconds ?? 0));
            if (info.GameId == "lol" && _recorder.GameMatchClock is { GameId: "lol", DurationSeconds: null } currentClock &&
                Math.Abs((matchStartUtc - currentClock.StartUtc).TotalSeconds) <= 2)
            {
                matchStartUtc = currentClock.StartUtc;
            }
            else
            {
                _recorder.GameMatchClock = new(info.GameId, matchStartUtc);
                _clipsWaitingForMatchDuration.Clear();
                if (info.GameId == "tft") _tftLocalMatchCapture.Begin(matchStartUtc);
            }
            PauseTftReviewForActiveMatch();
            var startLabel = GetMatchStartLabel(info);
            if (_currentGame.Profile.RecordingMode == RecordingMode.FullGame)
            {
                if (_recorder.IsRunning)
                {
                    _recorder.RecordTimelineEvent(
                        TimelineEventType.MissionStart,
                        startLabel,
                        info.TimestampUtc,
                        info.GameTimeSeconds);
                }
                return;
            }

            if (!UsesBufferedFullMatch(info.GameId)) CleanupActiveHighlightSession();
            if (_currentGame.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
            {
                if (info.GameId == "tft" && !_recorder.IsRunning && !_isManualRecording)
                    await StartGameCaptureAsync(_currentGame, RecordingMode.ReplayBufferAndHighlights, CancellationToken.None);

                if (_activeHighlightSession is null)
                    StartNewHighlightSession(info.GameId, info.GameName, info.Metadata, matchStartUtc);
                else if (info.Metadata is not null)
                    _activeHighlightSession.LatestMetadata = info.Metadata;
            }

            if (_currentGame.Profile.RecordingMode != RecordingMode.FullMatch || _isManualRecording) return;
            if (_recorder.IsRunning)
            {
                if (!UsesBufferedFullMatch(info.GameId) || !await _recorder.BeginBufferedMatchAsync(info.GameId, matchStartUtc)) return;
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

            if (info.GameId == "darktide")
                _recorder.RecordTimelineEvent(TimelineEventType.MissionStart, startLabel, matchStartUtc, 0);

            var matchHint = string.IsNullOrWhiteSpace(info.TitleHint)
                ? $"錄影中 · {_settings.Hotkeys.SaveReplay} 書籤"
                : $"{info.TitleHint} · {_settings.Hotkeys.SaveReplay} 書籤";
            ToastRequested?.Invoke(new ToastNotificationEvent(
                $"{info.GameName} 對局開始",
                matchHint,
                "record",
                IsAutoEvent: true,
                Category: ToastCategory.AutoEvent));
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

    private static string GetMatchStartLabel(MatchInfo info)
    {
        if (info.GameId == "darktide")
            return info.Metadata?.MissionName is { Length: > 0 } name ? $"對局開始：{name}" : "對局開始";
        return string.IsNullOrWhiteSpace(info.TitleHint) ? "對局開始" : info.TitleHint;
    }

    private async void OnMatchEnded(MatchResultInfo result)
    {
        await _opGate.WaitAsync();
        try
        {
            if (!IsCurrentGame(result.GameId)) return;
            if (result.IsAbandonedBoundary && _currentGame?.Profile.RecordingMode == RecordingMode.FullMatch)
            {
                if (!_isManualRecording)
                {
                    await _recorder.AbandonBufferedAutomaticMatchAsync(result.GameId);
                    _recorder.GameMatchClock = null;
                    _clipsWaitingForMatchDuration.Clear();
                    await ApplyConfiguredEncoderToBufferAsync(CancellationToken.None);
                    PublishStatus();
                }
                return;
            }
            if (!CanApplyMatchBoundary(_currentGame?.Profile.RecordingMode, result.IsEstimatedBoundary)) return;
            CompleteGameMatchClock(result, result.TimestampUtc);
            if (result.GameId == "lol") await UpdatePendingMatchClipsAsync(CancellationToken.None);
            if (_currentGame?.Profile.RecordingMode == RecordingMode.ManualOnly)
            {
                await ApplyConfiguredEncoderToBufferAsync(CancellationToken.None);
                PublishStatus();
                return;
            }
            if (_currentGame?.Profile.RecordingMode == RecordingMode.FullGame)
            {
                if (_recorder.IsRunning)
                {
                    _recorder.RecordTimelineEvent(
                        TimelineEventType.MissionEnd,
                        result.TitleHint ?? "對局結束",
                        result.TimestampUtc,
                        result.GameTimeSeconds);
                }
                return;
            }

            if (IsContinuousOcrSessionGame(result.GameId))
            {
                if (_recorder.IsRunning)
                {
                    _recorder.RecordTimelineEvent(
                        TimelineEventType.MissionEnd,
                        result.TitleHint ?? "對局結束",
                        result.TimestampUtc,
                        result.GameTimeSeconds);

                    if (result.GameId != "overwatch2" &&
                        _currentGame?.Profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
                    {
                        return;
                    }
                }

                await FinalizeMatchAsync(result, keepBufferRunning: true);
                PublishStatus();
                return;
            }

            await FinalizeMatchAsync(result, keepBufferRunning: UsesBufferedFullMatch(result.GameId));
            await ApplyConfiguredEncoderToBufferAsync(CancellationToken.None);
            PublishStatus();
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            PublishStatus();
        }
        finally
        {
            try
            {
                if (!IsTftReviewPausedByActiveMatch) ResumeTftReviewWhenIdle();
                await SaveCompletedTftMatchEvidenceAsync(result);
            }
            finally { _opGate.Release(); }
        }
    }

    private async Task SaveCompletedTftMatchEvidenceAsync(MatchResultInfo result)
    {
        if (result.GameId != "tft" || !IsCurrentGame("tft")) return;
        var completed = _tftLocalMatchCapture.TakeCompleted(result, out var queueMode);

        if (completed is { } links)
        {
            try { await _clipRepo.SaveTftLocalMatchLinksAsync(links.ClipIds, links.Link); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine("Private TFT match link could not be saved; media recording was kept.");
            }
        }
        if (queueMode is { } queue)
        {
            try
            {
                foreach (var id in await _clipRepo.SaveTftQueueModeAsync(queue.ClipIds, queue.Start, queue.Mode))
                    if (await _clipRepo.GetClipByIdAsync(id) is { } clip) ClipUpdated?.Invoke(clip);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine("TFT queue category could not be saved; media recording was kept.");
            }
        }
    }

    private async void OnTftStandaloneFinalBoardAvailable(TeamfightTacticsIntegration source, TftLateFinalBoard evidence)
    {
        var lateBoardClips = new List<string>();
        await _opGate.WaitAsync();
        try
        {
            if (!ReferenceEquals(_activeIntegration, source) || !IsCurrentGame("tft") ||
                !TftLiveFeaturesEnabled || !source.HasCaptureExtras) return;
            var candidates = _tftLocalMatchCapture.TakeLateBoard(evidence);
            foreach (var id in await _clipRepo.SaveLateTftFinalBoardAsync(candidates, evidence))
            {
                if (await _clipRepo.GetClipByIdAsync(id) is not { } clip) continue;
                ClipUpdated?.Invoke(clip);
                // INSERT OR IGNORE preserves an analysis that already has OCR evidence.
                // Existing reviews can now re-match from this board without scanning the video.
                await QueueTftAugmentReviewAsync(clip);
                lateBoardClips.Add(id);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Late TFT final board could not be saved: {ex.GetType().Name}");
        }
        finally { _opGate.Release(); }
        foreach (var id in lateBoardClips)
        {
            try { await RefreshTftCompsAsync(id, forceRefresh: false); }
            catch (Exception ex) { Debug.WriteLine($"Late TFT board title was skipped: {ex.GetType().Name}"); }
        }
    }

    private async Task FinalizeMatchAsync(MatchResultInfo result, bool keepBufferRunning)
    {
        try
        {
            await FlushHighlightsAsync(result.GameId is "tft" or "overwatch2" ? result.TimestampUtc : null);
            if (_currentGame?.Profile.RecordingMode == RecordingMode.FullMatch && _recorder.MatchStartUtc.HasValue && !_isManualRecording)
            {
                var endUtc = keepBufferRunning || result.GameId is "tft" or "riot_lor" ? result.TimestampUtc : (DateTimeOffset?)null;
                var saved = await _recorder.FinalizeMatchAsync(result.TitleHint, result.Metadata, endUtc, keepBufferRunning);
                if (saved is not null)
                {
                    if (IsTftGame(result.GameId) && TftLiveFeaturesEnabled && _tftIntegration is { } live &&
                        saved.Metadata?.RecordedAtUtc is { } recStart)
                    {
                        var mapped = live.GetClickHints(recStart, saved.DurationSeconds, null, saved.Events);
                        if (mapped.Count > 0)
                        {
                            saved.Metadata.TftClickHints = mapped.ToList();
                        }
                        var mappedShopActions = live.GetShopActions(recStart, saved.DurationSeconds, null);
                        if (mappedShopActions.Count > 0)
                        {
                            saved.Metadata.TftShopActionHints = mappedShopActions.ToList();
                        }
                    }
                    await PersistAndNotifyClipAsync(saved, "已儲存對局錄影", CancellationToken.None, isAutoEvent: true);
                    await QueueTftAugmentReviewAsync(saved);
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
                    mergedMeta.CharacterName ??= existing.Metadata?.CharacterName;
                    mergedMeta.SessionId = session.SessionId;
                    mergedMeta.GameSessionId = existing.Metadata?.GameSessionId;
                    mergedMeta.GameSessionRecordingMode = existing.Metadata?.GameSessionRecordingMode;
                    mergedMeta.GameSessionStartedAtUtc = existing.Metadata?.GameSessionStartedAtUtc;
                    mergedMeta.MatchStartedAtUtc = existing.Metadata?.MatchStartedAtUtc;
                    mergedMeta.Chapters = session.Chapters.ToList();
                    mergedMeta.TftClickHints = session.TftClickHints.Count > 0
                        ? session.TftClickHints.ToList()
                        : existing.Metadata?.TftClickHints;
                    mergedMeta.TftShopActionHints = session.TftShopActionHints.Count > 0
                        ? session.TftShopActionHints.ToList()
                        : existing.Metadata?.TftShopActionHints;
                    mergedMeta.AudioTrackCount = existing.Metadata?.AudioTrackCount ?? 1;
                    mergedMeta.EncoderUsed = existing.Metadata?.EncoderUsed;
                    mergedMeta.Resolution = existing.Metadata?.Resolution;
                    mergedMeta.Fps = existing.Metadata?.Fps ?? _settings.Fps;
                    var finalGameTime = result.GameTimeSeconds ?? mergedMeta.MatchDurationSeconds ??
                        session.LatestGameTimeSeconds;
                    // League can report a reset clock on GameEnd. Recorded chapter
                    // timestamps are a lower bound, not the stitched MP4 duration.
                    mergedMeta.MatchDurationSeconds = string.Equals(result.GameId, "lol", StringComparison.OrdinalIgnoreCase)
                        ? Math.Max(double.IsFinite(finalGameTime) ? finalGameTime : 0,
                            Math.Max(existing.Metadata?.MatchDurationSeconds ?? 0, session.LatestGameTimeSeconds))
                        : finalGameTime;

                    var finalTitle = !string.IsNullOrWhiteSpace(result.TitleHint)
                        ? result.TitleHint
                        : existing.Title;

                    await _clipRepo.UpdateClipTitleAndMetadataAsync(session.ClipId, finalTitle, mergedMeta);
                    var updated = await _clipRepo.GetClipByIdAsync(session.ClipId);
                    if (updated is not null)
                    {
                        ClipUpdated?.Invoke(updated);
                        await QueueTftAugmentReviewAsync(updated);
                    }
                }
            }

        }
        finally
        {
            CleanupActiveHighlightSession();
        }
    }

    private void CompleteGameMatchClock(MatchResultInfo? result, DateTimeOffset endedAt)
    {
        if (_recorder.GameMatchClock is not { DurationSeconds: null } clock ||
            !IsCurrentGame(clock.GameId)) return;

        var duration = result?.GameTimeSeconds ?? result?.Metadata?.MatchDurationSeconds ?? (endedAt - clock.StartUtc).TotalSeconds;
        if (!double.IsFinite(duration) || duration <= 0) return;
        _recorder.GameMatchClock = clock with { DurationSeconds = duration };

        var leagueStats = clock.GameId == "lol" ? (result?.Metadata ?? _lolIntegration.LatestMetadata)?.Copy() : null;
        foreach (var id in _clipsWaitingForMatchDuration)
            _pendingMatchUpdates[id] = (duration, leagueStats);
        _clipsWaitingForMatchDuration.Clear();
    }

    private async Task UpdatePendingMatchClipsAsync(CancellationToken ct)
    {
        foreach (var (id, update) in _pendingMatchUpdates.ToArray())
        {
            try
            {
                var clip = await _clipRepo.GetClipByIdAsync(id, ct);
                if (clip?.Metadata is { } metadata)
                {
                    metadata.MatchDurationSeconds = update.Duration;
                    metadata.ApplyLeagueMatchStats(update.LeagueStats);
                    await _clipRepo.UpdateClipMetadataAsync(id, metadata, ct);
                }
                _pendingMatchUpdates.Remove(id);
                if (clip is not null) ClipUpdated?.Invoke(clip);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _lastError = ex.Message;
            }
        }
    }

    private async void OnGameEventDetected(DetectedGameEvent ev)
    {
        await _opGate.WaitAsync();
        try
        {
            var profile = _currentGame?.Profile;
            var passiveTftAnnotation = ev.GameId == "tft" && TftReplayAnnotations.IsPassive(ev.EventType);
            if (profile is null || !IsCurrentGame(ev.GameId) ||
                profile.RecordingMode == RecordingMode.Disabled ||
                (!passiveTftAnnotation && profile.RecordingMode == RecordingMode.ManualOnly && ev.GameId is not ("lol" or "overwatch2")) ||
                (!passiveTftAnnotation && !profile.IsEventEnabled(ev.EventType)))
            {
                return;
            }

            var start = _activeHighlightSession?.MatchStartUtc ?? _recorder.MatchStartUtc;
            var effectiveGameTime = ev.GameTimeSeconds ?? (start.HasValue
                ? Math.Max(0, (ev.TimestampUtc - start.Value).TotalSeconds)
                : (double?)null);

            if (!passiveTftAnnotation && _activeHighlightSession is not null && effectiveGameTime.HasValue)
            {
                _activeHighlightSession.LatestGameTimeSeconds = Math.Max(
                    _activeHighlightSession.LatestGameTimeSeconds,
                    effectiveGameTime.Value);
            }

            if (!_recorder.IsRunning) return;

            _recorder.RecordTimelineEvent(ev.EventType, ev.Label, ev.TimestampUtc, effectiveGameTime, ev.TftOwnedUpgrade);
            if (passiveTftAnnotation) return; // Annotate footage, never create a highlight or toast.
            if (profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights)
            {
                var reviewAugment = ev.GameId == "tft" && ev.EventType == TimelineEventType.Objective &&
                    TftAugmentReviewActive && TftAugmentEvents.IsAugmentEvent(ev.Label);
                if (reviewAugment)
                    _recorder.MinimumHighlightRoll = (TftAugmentEvents.PreRollSeconds, TftAugmentEvents.PostRollSeconds);
                _coalescer.PushEvent(ev with { GameTimeSeconds = effectiveGameTime },
                    reviewAugment ? TftAugmentEvents.PostRollSeconds : 0,
                    reviewAugment ? TftAugmentEvents.PreRollSeconds : 0);
                await DrainCompletedHighlightsAsync();
            }

            if (profile.RecordingMode != RecordingMode.ManualOnly && !ev.SuppressNotification &&
                (ev.GameId != "overwatch2" || profile.RecordingMode != RecordingMode.ReplayBufferAndHighlights) &&
                (ev.GameId != "lol" || DateTimeOffset.UtcNow - ev.TimestampUtc <= TimeSpan.FromSeconds(3)))
            {
                try
                {
                    ToastRequested?.Invoke(BuildImmediateEventToast(ev, profile));
                }
                catch
                {
                    // Isolate notification UI failures so auto-highlight capture is never disrupted.
                }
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

    private async Task FlushHighlightsAsync(DateTimeOffset? matchEnd = null)
    {
        await DrainCompletedHighlightsAsync();
        if (_coalescer.FlushNow() is not { } pending) return;
        if (matchEnd is { } end && pending.EndUtc > end) pending.EndUtc = end;
        await HandleCoalescedHighlightAsync(pending);
    }

    private async Task DrainCompletedHighlightsAsync()
    {
        while (_completedHighlights.TryDequeue(out var window)) await HandleCoalescedHighlightAsync(window);
    }

    private async Task HandleCoalescedHighlightAsync(CoalescedHighlightWindow window)
    {
        using var pin = window.BufferPin;
        if (!IsCurrentGame(window.GameId) || !_recorder.HasGameBuffer(window.GameId) ||
            window.EndUtc <= window.StartUtc) return;

        var gameName = _currentGame?.Profile.DisplayName ?? window.GameId;
        var summary = string.Join(" · ", window.Events.Select(e => e.Label).Distinct().Take(3));
        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = "精彩時刻";
        }

        var isManualBookmarkOnly = window.Events.Count > 0 &&
                                   window.Events.All(e => e.EventType == TimelineEventType.Bookmark);

        try
        {
            var clip = await AppendWindowToMatchSessionAsync(
                window.StartUtc,
                window.EndUtc,
                window.GameId,
                gameName,
                window.Events,
                window.LatestMetadata,
                summary,
                CancellationToken.None,
                isAutoEvent: !isManualBookmarkOnly);

            if (clip is null && window.GameId == "overwatch2")
            {
                var detail = _settings.Language switch
                {
                    "en" => "There was no video in the recording buffer for this highlight.",
                    "zh-CN" => "录制缓冲区中没有这段精彩时刻的画面。",
                    _ => "錄影緩衝區中沒有這段精華的畫面。",
                };
                ReportRecordingError(new InvalidOperationException(detail));
            }
        }
        catch (Exception ex)
        {
            ReportRecordingError(ex);
        }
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

        var (actualStart, partDuration, localEvents) = partResult.Value;
        var offsetBase = session.TotalDurationSeconds;

        var clockEvent = windowEvents.FirstOrDefault(ev => ev.GameTimeSeconds.HasValue);
        var resolvedGameStart = Math.Max(0, clockEvent?.GameTimeSeconds is double eventGameTime
            ? eventGameTime + (actualStart - clockEvent.TimestampUtc).TotalSeconds
            : (actualStart - session.MatchStartUtc).TotalSeconds);
        var resolvedGameEnd = resolvedGameStart + partDuration;

        var gameSubDir = Path.Combine(_settings.OutputDirectory, SanitizeFileName(gameName));
        Directory.CreateDirectory(gameSubDir);

        if (string.IsNullOrEmpty(session.OutputMp4Path))
        {
            var stamp = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            session.OutputMp4Path = Path.Combine(gameSubDir, $"{SanitizeFileName(gameId)}_{stamp}_{session.SessionId[..6]}_match.mp4");
        }

        var exporter = new ClipExporter(_ffmpegLocation.FfmpegPath, _ffmpegLocation.FfprobePath);
        var stagingMp4 = session.OutputMp4Path + ".staging.mp4";
        var finalMp4 = session.OutputMp4Path;
        try
        {
            await exporter.AppendHighlightToSessionMp4Async([.. session.PartPaths, partPath], stagingMp4, ct,
                EncoderProber.IsHevcEncoder(_recorder.ActiveEncoder));
            try
            {
                File.Move(stagingMp4, finalMp4, overwrite: true);
            }
            catch (IOException) when (File.Exists(finalMp4))
            {
                // A player may still have the current output open.
                finalMp4 = Path.Combine(gameSubDir, $"{SanitizeFileName(gameId)}_{session.SessionId[..6]}_v{partIndex}.mp4");
                File.Move(stagingMp4, finalMp4, overwrite: true);
                session.OutputMp4Path = finalMp4;
            }
        }
        finally
        {
            try { File.Delete(stagingMp4); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        session.PartPaths.Add(partPath);
        session.LatestGameTimeSeconds = Math.Max(session.LatestGameTimeSeconds, resolvedGameEnd);
        session.LatestMetadata = metadataSnapshot ?? session.LatestMetadata;
        session.TotalDurationSeconds += partDuration;
        session.Chapters.Add(new HighlightChapter(
            Guid.NewGuid().ToString("N"), summaryLabel, offsetBase, offsetBase + partDuration,
            resolvedGameStart, resolvedGameEnd, actualStart));

        var totalProbedDuration = await exporter.ProbeDurationSecondsAsync(finalMp4, ct);
        if (totalProbedDuration > 0)
        {
            session.TotalDurationSeconds = totalProbedDuration;
        }

        var clipId = session.ClipId ?? session.SessionId;

        foreach (var ev in localEvents)
        {
            if (TftReplayAnnotations.IsPassive(ev.EventType) && session.AllEvents.Any(existing => existing.Id == ev.Id)) continue;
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
            var thumbnailAnchor = session.AllEvents.FirstOrDefault(e => !TftReplayAnnotations.IsPassive(e.EventType));
            var thumbSeek = thumbnailAnchor is not null ? Math.Max(0.5, thumbnailAnchor.OffsetSeconds) : 1.0;
            try { await exporter.GenerateThumbnailAsync(finalMp4, session.ThumbnailPath, thumbSeek, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                session.ThumbnailPath = string.Empty;
            }
        }

        var meta = session.LatestMetadata ?? new ClipMetadata();
        meta.SessionId = session.SessionId;
        meta.GameSessionRecordingMode = RecordingMode.ReplayBufferAndHighlights;
        if (_recorder.GameMatchClock is { } clock && string.Equals(clock.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            meta.MatchStartedAtUtc = clock.StartUtc;
        ApplyGameSessionMetadata(meta, gameId);
        meta.Chapters = session.Chapters.ToList();
        if (IsTftGame(gameId) && TftLiveFeaturesEnabled && _tftIntegration is { } live)
        {
            var chapterHints = live.GetClickHints(actualStart, partDuration, offsetBase, null);
            foreach (var hint in chapterHints)
            {
                if (!session.TftClickHints.Any(existing =>
                        existing.Slot == hint.Slot && existing.TimestampUtc == hint.TimestampUtc))
                {
                    session.TftClickHints.Add(hint);
                }
            }
            meta.TftClickHints = session.TftClickHints.Count > 0 ? session.TftClickHints.ToList() : null;
            var chapterShopActions = live.GetShopActions(actualStart, partDuration, offsetBase);
            foreach (var action in chapterShopActions)
            {
                if (!session.TftShopActionHints.Any(existing =>
                        existing.Action == action.Action && existing.Source == action.Source &&
                        existing.TimestampUtc == action.TimestampUtc))
                {
                    session.TftShopActionHints.Add(action);
                }
            }
            meta.TftShopActionHints = session.TftShopActionHints.Count > 0 ? session.TftShopActionHints.ToList() : null;
        }
        meta.MatchDurationSeconds = Math.Max(
            meta.MatchDurationSeconds ?? 0,
            Math.Max(session.LatestGameTimeSeconds, resolvedGameEnd));
        meta.EncoderUsed = _recorder.ActiveEncoder;
        meta.Resolution = _settings.Resolution.ToString();
        meta.Fps = _settings.Fps;
        session.AudioTrackCount ??= await exporter.CountAudioStreamsAsync(finalMp4, ct);
        meta.AudioTrackCount = session.AudioTrackCount.Value;

        var champTag = !string.IsNullOrWhiteSpace(meta.ChampionName) ? $" · {meta.ChampionName}" : string.Empty;
        var title = $"{gameName}{champTag} 對局精華";
        var fileSize = new FileInfo(finalMp4).Length;

        if (session.ClipId is null && await _clipRepo.GetClipByIdAsync(clipId, ct) is null)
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

            var savedToast = _settings.Language switch
            {
                "en" => "Highlight saved",
                "zh-CN" => "已保存对局精彩时刻",
                _ => "已儲存對局精華",
            };
            await PersistAndNotifyClipAsync(clip, savedToast, ct, isAutoEvent: isAutoEvent,
                emitToast: !isAutoEvent || gameId == "overwatch2");
            session.ClipId = clipId;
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
                session.ClipId = clipId;
                _tftLocalMatchCapture.Track(updated, session.MatchStartUtc);
                ClipUpdated?.Invoke(updated);
                if (!isAutoEvent)
                {
                    ToastRequested?.Invoke(new ToastNotificationEvent(
                        $"已合併至同場時間軸 ({session.Chapters.Count})",
                        summaryLabel,
                        "success",
                        IsAutoEvent: false,
                        Category: ToastCategory.Manual));
                }
                PublishStatus();
            }
            return updated;
        }
    }

    private static ToastNotificationEvent BuildImmediateEventToast(DetectedGameEvent ev, GameProfile profile)
    {
        var accent = ev.EventType switch
        {
            TimelineEventType.Kill or TimelineEventType.Multikill or TimelineEventType.Victory => "success",
            TimelineEventType.Death => "error",
            TimelineEventType.Objective or TimelineEventType.Bookmark => "bookmark",
            _ => "info"
        };
        var subtitle = profile.RecordingMode == RecordingMode.ReplayBufferAndHighlights
            ? $"精華已標記 · 前 {profile.PreRollSeconds}s / 後 {profile.PostRollSeconds}s"
            : "已標記於時間軸";
        return new ToastNotificationEvent(
            ev.Label,
            subtitle,
            accent,
            IsAutoEvent: true,
            Category: ToastCategory.AutoEvent);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Clip" : cleaned;
    }

    private async Task PersistAndNotifyClipAsync(ClipRecord clip, string toastTitle, CancellationToken ct, bool isAutoEvent = false, bool emitToast = true)
    {
        if (clip.ClipType != ClipType.TrimmedExport && clip.Metadata is { } metadata)
        {
            ApplyGameSessionMetadata(metadata, clip.GameId);
            if (IsCurrentGame(clip.GameId))
            {
                metadata.CharacterName ??= clip.GameId switch
                {
                    "riot_valorant" => _valorantIntegration.CharacterName,
                    "apex_legends" => _apexIntegration.CharacterName,
                    "riot_lor" when clip.ClipType == ClipType.ManualReplay && metadata.RecordedAtUtc is { } recordedAtUtc
                        => _lorIntegration.GetCharacterNameForRecording(recordedAtUtc),
                    "darktide" when clip.ClipType == ClipType.ManualReplay || metadata.RecordingMode == RecordingMode.ManualOnly
                        => _darktideIntegration.CurrentArchetype,
                    _ => null,
                };
            }
            if (clip.ClipType is ClipType.ManualReplay or ClipType.FullMatch &&
                clip.GameId == "lol" && IsCurrentGame("lol") && metadata.MatchStartedAtUtc.HasValue)
                metadata.ApplyLeagueMatchStats(_lolIntegration.LatestMetadata);
        }
        await _clipRepo.InsertClipAsync(clip, ct);
        _tftLocalMatchCapture.Track(clip, _activeHighlightSession?.MatchStartUtc);
        if (clip.ClipType is ClipType.ManualReplay or ClipType.FullMatch &&
            clip.Metadata is { RecordingStartGameSeconds: not null, MatchDurationSeconds: null })
        {
            _clipsWaitingForMatchDuration.Add(clip.Id);
        }

        if (_settings.AutoCleanStorage)
        {
            var deletedIds = await _quotaCleaner.EnforceQuotaAsync(_settings.MaxStorageGb, ct);
            foreach (var id in deletedIds)
            {
                ClipDeleted?.Invoke(id);
            }
        }

        ClipCreated?.Invoke(clip);
        if (emitToast)
        {
            var category = isAutoEvent ? ToastCategory.AutoEvent : ToastCategory.Manual;
            ToastRequested?.Invoke(new ToastNotificationEvent(toastTitle, clip.Title, "success", IsAutoEvent: isAutoEvent, Category: category));
        }
        PublishStatus();
    }

    private static (string Id, DateTimeOffset StartedAtUtc) GetGameSession(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var started = new DateTimeOffset(process.StartTime.ToUniversalTime());
            return ($"{processId:x}-{started.UtcTicks:x}", started);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);
        }
    }

    private void ApplyGameSessionMetadata(ClipMetadata metadata, string gameId)
    {
        if (_gameSession is not { } session || !IsCurrentGame(gameId)) return;
        metadata.GameSessionId = session.Id;
        metadata.GameSessionRecordingMode ??= _currentGame?.Profile.RecordingMode;
        metadata.GameSessionStartedAtUtc = session.StartedAtUtc;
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
                    await UpdatePendingMatchClipsAsync(ct);
                    if (Volatile.Read(ref _tftPluginLifetime) is not null && !ObserveActiveTftPackage())
                    {
                        // Let an already-running capture finish. An unverifiable module is
                        // no longer advertised or selected for new work, but never tears down a match.
                        if (TryGetTftHostRefreshScope(out _)) await DeactivateTftPluginAsync();
                    }
                    StartInstalledTftPluginRefresh(ct);
                    StartReviewToolUpdateCheck(ct);
                    StartReferenceDiscovery(ct);
                    StartTftBoardArtBackfill();
                    StartQueuedTftBoardPreview();
                    StartQueuedTftReview(ct);
                    if (DateTimeOffset.UtcNow - _lastTrashPurgeUtc >= TimeSpan.FromMinutes(10))
                    {
                        await PurgeExpiredTrashedClipsInternalAsync(ct);
                    }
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

    public bool HasActiveTftMatch => IsCurrentGame("tft") &&
        _recorder.GameMatchClock is { GameId: "tft", DurationSeconds: null };
    public bool TftPluginFeaturesAvailable => GetTftPluginLifetime() is not null;
    public bool TftAugmentCatalogInstalled => _tftAugmentCatalog.IsExplicitlyInstalled;

    public System.Reflection.Assembly? GetInstalledTftPluginAssembly() =>
        TftPluginFeaturesAvailable ? _tftPluginLoader.GetLoadedAnalyzerAssembly() : null;

    public bool HasInstalledTftUi(string appVersion) => GetInstalledTftUi(appVersion) is not null;

    public TftOptionalUiAsset? GetInstalledTftUiAsset(string path, string appVersion) =>
        TftOptionalUiPackage.IsAssetPath(path) ? GetInstalledTftUi(appVersion)?.Find(path) : null;

    private TftOptionalUiPackage? GetInstalledTftUi(string appVersion) => GetInstalledTftUi(appVersion,
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "tft-ui-manifest.json"));

    internal TftOptionalUiPackage? GetInstalledTftUi(string appVersion, string trustedDescriptorPath)
    {
        if (GetTftPluginLifetime() is not { } plugin) return null;
        using var work = plugin.TryAcquire();
        if (work is null || plugin.Token.IsCancellationRequested) return null;
        var package = _tftPluginLoader.GetLoadedUiPackage(appVersion, trustedDescriptorPath);
        return !plugin.Token.IsCancellationRequested && ReferenceEquals(GetTftPluginLifetime(), plugin) ? package : null;
    }

    private bool HasTftReviewToolPackageFiles => _tftAugmentCatalog.HasAvailablePackageFiles ||
        (_tftAugmentCatalog.IsExplicitlyInstalled && _startupReviewToolModule is { } module &&
         File.Exists(module.DllPath) && File.Exists(module.ManifestPath));

    private TftPluginLifetime? GetTftPluginLifetime() => _tftPluginLoader.LoadedPackageUsable
        ? Volatile.Read(ref _tftPluginLifetime) : null;
    private bool TftLiveFeaturesEnabled => _settings.TftAugmentReviewEnabled && GetTftPluginLifetime()?.SupportsLive == true;
    private int _tftAvailabilityAnnounced;

    private bool ObserveActiveTftPackage(bool verifyBytes = false)
    {
        if (Volatile.Read(ref _tftPluginLifetime) is null) return false;
        if (!TftAugmentCatalogInstalled) _tftPluginLoader.InvalidateLoadedPackage();
        var valid = verifyBytes
            ? _tftPluginLoader.TryGetVerifiedLoadedAnalyzer(_tftAugmentCatalog.DistributionVersion) is not null
            : _tftPluginLoader.HasCurrentLoadedPackage();
        if (!valid) AnnounceUnverifiedTftPackage();
        return valid;
    }

    private void AnnounceUnverifiedTftPackage()
    {
        if (Interlocked.Exchange(ref _tftAvailabilityAnnounced, 0) == 0) return;
        _tftReviewToolUpdater.SetModuleUnloaded();
        TftPluginAvailabilityChanged?.Invoke(false);
        _tftReviewToolUpdater.ReportHostStatus("repairRequired");
    }

    private ITftAugmentAnalyzer? LoadVerifiedTftAnalyzer(string? requiredVersion = null, bool allowPendingHostRefresh = true)
    {
        if (Volatile.Read(ref _tftPluginLifetime) is not null)
        {
            // Never switch an assembly behind an existing lifetime. Reverify the exact
            // loaded pair, including its pinned bytes, instead of reselecting another path.
            if (!TftAugmentCatalogInstalled) _tftPluginLoader.InvalidateLoadedPackage();
            var verified = _tftPluginLoader.TryGetVerifiedLoadedAnalyzer(requiredVersion ?? _tftAugmentCatalog.DistributionVersion);
            if (verified is null && !_tftPluginLoader.LoadedPackageUsable) AnnounceUnverifiedTftPackage();
            return verified;
        }
        if (!HasTftReviewToolPackageFiles || !_tftAugmentCatalog.CanLoadDistributionModule) return null;
        if (_startupReviewToolModule is { } module)
        {
            if (_tftPluginLoader.TryLoad(module.DllPath, module.ManifestPath,
                    requiredVersion ?? _tftAugmentCatalog.DistributionVersion, module.Sha256, module.ReplacementUiManifestSha256) is { } updated)
            {
                _tftReviewToolUpdater.SetStartupModule(module);
                return updated;
            }
            // Do not switch analyzers behind a running plugin lifetime.
            if (Volatile.Read(ref _tftPluginLifetime) is not null) return null;
            _startupReviewToolModule = null;
            _tftReviewToolUpdater.SetStartupModule(null);
        }
        if (!allowPendingHostRefresh && _tftAugmentCatalog.HasPendingHostRefresh) return null;
        var (dll, manifest) = _tftAugmentCatalog.GetActivePluginPaths();
        var baseline = _tftPluginLoader.TryLoad(dll, manifest, requiredVersion ?? _tftAugmentCatalog.DistributionVersion,
            _tftAugmentCatalog.DistributionModuleSha256);
        if (baseline is not null) _tftReviewToolUpdater.SetBaseModuleLoaded();
        return baseline;
    }

    internal void ActivateInstalledTftPlugin(bool allowPendingHostRefresh = true)
    {
        if (Volatile.Read(ref _tftPluginLifetime) is not null) return;
        if (LoadVerifiedTftAnalyzer(allowPendingHostRefresh: allowPendingHostRefresh) is not { } analyzer) return;
        Volatile.Write(ref _tftPluginLifetime, new TftPluginLifetime(analyzer));
        if (Interlocked.Exchange(ref _tftAvailabilityAnnounced, 1) == 0) TftPluginAvailabilityChanged?.Invoke(true);
    }

    private ITftCaptureExtras? CreateTftCaptureExtras() =>
        TftLiveFeaturesEnabled && LoadVerifiedTftAnalyzer() is { } analyzer
            ? TftAugmentPluginLoader.TryCreateCaptureExtras(analyzer) : null;

    // Changing the optional Helper never interrupts basic capture or its match clock.
    private async Task StopTftLiveIntegrationAsync(bool keepBasicCapture = false)
    {
        if (_tftIntegration is not { } live) return;
        if (keepBasicCapture && live is TeamfightTacticsIntegration basic)
        {
            await basic.RemoveCaptureExtrasAsync();
            return;
        }
        _tftIntegration = null;
        if (ReferenceEquals(_activeIntegration, live))
        {
            DetachIntegration(live);
            _activeIntegration = keepBasicCapture && IsCurrentGame("tft") ? new GenericGameIntegration("tft") : null;
            if (_activeIntegration is { } generic) AttachIntegration(generic);
        }
        try { await live.DisposeAsync(); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private async Task DeactivateTftPluginAsync()
    {
        var previous = Interlocked.Exchange(ref _tftPluginLifetime, null);
        var drain = previous?.Close();
        _tftReviewToolUpdater.SetModuleUnloaded();
        if (Interlocked.Exchange(ref _tftAvailabilityAnnounced, 0) != 0) TftPluginAvailabilityChanged?.Invoke(false);
        _tftReviewCts?.Cancel();
        await StopTftLiveIntegrationAsync(keepBasicCapture: true);
        if (_tftReviewTask is { } reviewTask)
        {
            try { await reviewTask; }
            catch (OperationCanceledException) { }
        }
        if (drain is not null) await drain;
        _tftReferences.ClearMemory();
        ResetReferencePhase();
        _tftReviewProgress.Clear();
        _inProgressTftReviews.Clear();
        _tftBoardPreviewPending.Clear();
        _tftBoardPreviews.Clear();
        _tftCatalogLookupCache = null;
        _tftChampionImageLookupCache = null;
        _tftPluginLoader.Unload();
        previous?.Cancellation.Dispose();
    }

    public async Task InstallTftAugmentCatalogAsync()
    {
        await _tftPackageGate.WaitAsync();
        var progress = new Progress<TftPluginInstallProgress>(p => TftPluginInstallProgressChanged?.Invoke(p));
        try
        {
            try { await _tftAugmentCatalog.InstallAsync(progress, writeProgressFile: false); }
            catch (UnauthorizedAccessException)
            {
                await RunElevatedTftPluginOperationAsync(install: true, progress, _paths.TftAugmentInstallProgressPath);
            }
            _tftAugmentCatalog.RemoveLegacyFiles();
            _tftCatalogLookupCache = null;
            ActivateInstalledTftPlugin();
            _nextTftReviewToolCheckUtc = DateTimeOffset.MinValue;
            if (!TftPluginFeaturesAvailable)
                throw new InvalidDataException("The separately installed TFT plugin could not be verified or loaded.");
        }
        finally { _tftPackageGate.Release(); }
    }

    public async Task RemoveTftAugmentCatalogAsync()
    {
        await _tftPackageGate.WaitAsync();
        try
        {
            await _opGate.WaitAsync();
            try { await DeactivateTftPluginAsync(); }
            finally { _opGate.Release(); }
            try { await _tftAugmentCatalog.RemoveAsync(); }
            catch (UnauthorizedAccessException)
            {
                await RunElevatedTftPluginOperationAsync(install: false);
                _tftAugmentCatalog.RemoveCachedPluginModules();
            }
            _startupReviewToolModule = null;
            Volatile.Write(ref _pendingTftClientRestart, null);
            _tftReviewToolUpdater.ClearAfterRemoval();
            _tftAugmentCatalog.RemoveLegacyFiles();
        }
        finally { _tftPackageGate.Release(); }
    }

    private static async Task RunElevatedTftPluginOperationAsync(
        bool install,
        IProgress<TftPluginInstallProgress>? progress = null,
        string? progressFilePath = null)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "OwlRec.exe");
        if (!string.Equals(Environment.ProcessPath, executable, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Owl.Rec could not open the plugin directory.");

        using var process = Process.Start(new ProcessStartInfo(executable,
            install ? "--install-tft-plugin" : "--remove-tft-plugin")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        }) ?? throw new InvalidOperationException("Could not start the TFT plugin installer.");

        if (install && progress is not null && !string.IsNullOrWhiteSpace(progressFilePath))
        {
            TftPluginInstallProgress? last = null;
            var waitTask = process.WaitForExitAsync();
            while (!waitTask.IsCompleted)
            {
                try
                {
                    if (File.Exists(progressFilePath))
                    {
                        var snap = JsonSerializer.Deserialize<TftPluginInstallProgress>(
                            File.ReadAllText(progressFilePath),
                            OwlJsonOptions.Default);
                        if (snap is not null && snap != last)
                        {
                            last = snap;
                            progress.Report(snap);
                        }
                    }
                }
                catch { }

                await Task.WhenAny(waitTask, Task.Delay(200));
            }
            await waitTask;
            progress.Report(new("Done", 100, last?.TotalItems ?? 0, last?.TotalItems ?? 0));
        }
        else
        {
            await process.WaitForExitAsync();
        }

        if (process.ExitCode != 0) throw new IOException("Could not change the TFT plugin files.");
    }

    public static Task ManageInstalledTftPluginAsync(bool install)
    {
        // This process uses only the fixed installation path and CDN. It never reads the
        // caller's settings, command-line paths or user-writable legacy cache while elevated.
        var catalog = new TftAugmentCatalog(new AppPaths().TftAugmentCatalogPath);
        return install ? catalog.InstallAsync(progress: null, writeProgressFile: true) : catalog.RemoveAsync();
    }

    public TftAugmentReviewProgress? GetTftAugmentReviewProgress(string clipId) =>
        TftPluginFeaturesAvailable && _tftReviewProgress.TryGetValue(clipId, out var progress) ? progress : null;

    public string? GetTftFeatureIntroJson(string appVersion)
    {
        bool CanShow() => _settings.TftAugmentReviewEnabled && _currentGame is null &&
            _pendingModePromptGame is null && !_isManualRecording && !_recorder.IsRunning &&
            Volatile.Read(ref _replayOrBookmarkPending) == 0;

        if (string.IsNullOrWhiteSpace(appVersion) || !CanShow() || GetTftPluginLifetime() is not { } plugin) return null;
        using var work = plugin.TryAcquire();
        if (work is null || plugin.Token.IsCancellationRequested) return null;
        try
        {
            var analyzer = LoadVerifiedTftAnalyzer(appVersion);
            var method = analyzer?.GetType().GetMethod("GetFeatureIntroJson", Type.EmptyTypes);
            if (method is not { IsStatic: false } || method.ReturnType != typeof(string)) return null;
            var intro = method.Invoke(analyzer, null) as string;
            return intro is { Length: > 0 and <= 16384 } && !plugin.Token.IsCancellationRequested && CanShow() ? intro : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    public Task<string?> EnsureTftAugmentIconAsync(string imageFile, CancellationToken ct = default) =>
        EnsureTftIconAsync(imageFile, _tftAugmentCatalog.EnsureIconAsync, ct);

    public Task<string?> EnsureTftChampionIconAsync(string imageFile, CancellationToken ct = default) =>
        EnsureTftIconAsync(imageFile, _tftAugmentCatalog.EnsureChampionIconAsync, ct);

    public Task<string?> EnsureTftTraitIconAsync(string imageFile, CancellationToken ct = default) =>
        EnsureTftIconAsync(imageFile, _tftAugmentCatalog.EnsureTraitIconAsync, ct);

    public Task<byte[]?> GetCachedTftBoardArtAsync(string key, bool champion, int? set, CancellationToken ct) =>
        ReadCachedTftArtAsync(token => champion ? _tftAugmentCatalog.CachedBoardPortraitAsync(key, set, token)
            : _tftAugmentCatalog.CachedBoardTraitAsync(key, token), ct);

    public Task<byte[]?> GetCachedTftBoardItemAsync(string id, int? set, CancellationToken ct) =>
        ReadCachedTftArtAsync(token => _tftAugmentCatalog.CachedBoardItemAsync(id, set, token), ct);

    private async Task<byte[]?> ReadCachedTftArtAsync(Func<CancellationToken, Task<byte[]?>> read, CancellationToken ct)
    {
        if (GetTftPluginLifetime() is not { } plugin) return null;
        using var work = plugin.TryAcquire();
        if (work is null) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, plugin.Token);
        try
        {
            var art = await read(lifetime.Token);
            return plugin.Token.IsCancellationRequested ? null : art;
        }
        catch (OperationCanceledException) when (plugin.Token.IsCancellationRequested) { return null; }
    }

    private async Task<string?> EnsureTftIconAsync(string imageFile, Func<string, CancellationToken, Task<string?>> load, CancellationToken ct)
    {
        if (GetTftPluginLifetime() is not { } plugin) return null;
        using var work = plugin.TryAcquire();
        if (work is null) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, plugin.Token);
        try { return await load(imageFile, lifetime.Token); }
        catch (OperationCanceledException) when (plugin.Token.IsCancellationRequested) { return null; }
    }

    private void PrewarmTftReview(TftAugmentReview review, TftFinalBoard? completedBoard = null)
    {
        if (GetTftPluginLifetime() is not { } plugin || plugin.TryAcquire() is not { } work) return;
        _ = Task.Run(async () =>
        {
            using (work)
            {
                try
                {
                    await _tftAugmentCatalog.PrewarmReviewIconsAsync(review, plugin.Token);
                    if (completedBoard is not null)
                    {
                        await WarmTftBoardArtAsync(TftAugmentCatalog.TrustedSet19BoardChampionIds(completedBoard),
                            TftAugmentCatalog.TrustedSet19BoardItemIds(completedBoard), requestedByReview: false, plugin.Token);
                    }
                }
                catch (OperationCanceledException) when (plugin.Token.IsCancellationRequested) { }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
        });
    }

    public async Task<IReadOnlyDictionary<string, TftFinalTrait[]>> GetTftLibraryTraitsAsync(
        IReadOnlyList<string> clipIds, CancellationToken ct = default)
    {
        var saved = await _clipRepo.GetCachedTftLibraryTraitsAsync(clipIds, ct);
        if (GetTftPluginLifetime() is not { Composition: { } composition } plugin ||
            plugin.TryAcquire() is not { } work) return saved;
        using (work)
        using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, plugin.Token))
        {
            ct = lifetime.Token;
            // Already-projected board traits came from the same persisted board;
            // only incomplete or older OCR-only rows need the local resolver.
            var missing = clipIds.Where(id => !saved.TryGetValue(id, out var cachedRows) ||
                !cachedRows.Any(HostTraitEvidence.IsBoardTrait)).ToArray();
            var boards = await _clipRepo.GetTftLibraryFinalBoardsAsync(missing, ct);
            if (boards.Count == 0) return saved;
            var (champions, traits) = await _tftAugmentCatalog.ReadLocalBoardTraitCatalogsAsync(ct);
            return ResolveEarlyTftLibraryTraits(saved, boards, composition, champions, traits);
        }
    }

    internal static IReadOnlyDictionary<string, TftFinalTrait[]> ResolveEarlyTftLibraryTraits(
        IReadOnlyDictionary<string, TftFinalTrait[]> saved,
        IReadOnlyDictionary<string, (TftFinalBoard Board, double Duration)> boards,
        ITftPluginCompAnalysis composition, TftChampionInfo[] champions, TftTraitCatalogItem[] traits)
    {
        if (boards.Count == 0 || champions.Length == 0 || traits.Length == 0) return saved;
        var merged = new Dictionary<string, TftFinalTrait[]>(saved, StringComparer.Ordinal);
        foreach (var (id, (board, duration)) in boards)
        {
            var verified = composition.ReadBoardTraits(board, champions, traits, duration);
            if (verified is null)
            {
                if (saved.TryGetValue(id, out var measured) && measured.Length > 0) continue;
                verified = (composition as ITftPluginBoardPreview)?.ReadPartialBoardTraits(board, champions, traits, duration);
                if (verified is not { Count: > 0 }) continue;
            }
            // As in analysis, a complete board supersedes the earlier sidebar;
            // unknown/special boards leave existing measured evidence untouched.
            merged[id] = verified.Where(t => t is not null && HostTraitEvidence.IsBoardTrait(t) &&
                t.ActiveStyle is >= 1 and <= 4 && t.ApiName is { Length: > 0 and <= 160 } &&
                t.Name is { Length: > 0 and <= 160 } && double.IsFinite(t.OffsetSeconds) && t.OffsetSeconds >= 0)
                .DistinctBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase).Take(32)
                .Select(t => new TftFinalTrait(t.ApiName, t.Name, t.Count, t.ActiveStyle, null, t.OffsetSeconds,
                    t.Source, TftAugmentCatalog.IsSafeArtFile(t.IconFile) ? t.IconFile : null))
                .ToArray();
        }
        return merged;
    }

    public async Task<IReadOnlyList<TftFinalTrait>> GetTftLibraryTraitDetailsAsync(string clipId, CancellationToken ct = default)
    {
        if (!_settings.TftAugmentReviewEnabled || GetTftPluginLifetime() is not { } plugin) return [];
        using var work = plugin.TryAcquire();
        if (work is null) return [];
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, plugin.Token);
        ct = lifetime.Token;
        var saved = await _clipRepo.GetCachedTftLibraryTraitDetailsAsync(clipId, ct);
        if (saved.Count == 0 ||
            await _clipRepo.GetClipByIdAsync(clipId, ct) is not { GameId: "tft", DeletedAtUtc: null }) return [];
        // Legacy bridge callers may still request stored rows, but newer tooltips use an offline reference.
        return TftTraitPresentation.WithoutSiteDescriptions(saved);
    }

    public async Task<TftAugmentReview?> GetEnrichedTftAugmentReviewAsync(string clipId, CancellationToken ct = default)
    {
        if (GetTftPluginLifetime() is not { } plugin) return null;
        using var work = plugin.TryAcquire();
        if (work is null) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, plugin.Token);
        ct = lifetime.Token;
        var review = await _clipRepo.GetTftAugmentReviewAsync(clipId);
        if (_inProgressTftReviews.TryGetValue(clipId, out var partial))
        {
            var state = IsTftReviewPausedByActiveMatch && !_tftReviewProgress.ContainsKey(clipId)
                ? "Paused"
                : "Queued";
            review = partial with { State = state };
        }
        else if (review is { State: "Queued" } && IsTftReviewPausedByActiveMatch && !_tftReviewProgress.ContainsKey(clipId))
        {
            review = review with { State = "Paused" };
        }
        if (review is not null) review = HostTraitEvidence.RemoveLegacyEstimates(review);
        if ((review?.FinalTraits is not { Count: > 0 } || review.CompProviderReviews is not { Count: > 0 }) &&
            plugin.Composition is { } composition && _settings.TftAugmentReviewEnabled)
        {
            var boards = await _clipRepo.GetTftLibraryFinalBoardsAsync([clipId], ct);
            if (boards.TryGetValue(clipId, out var stored))
            {
                var (champions, traits) = await _tftAugmentCatalog.ReadLocalBoardTraitCatalogsAsync(ct);
                if (champions.Length > 0 && traits.Length > 0)
                {
                    var full = composition.ReadBoardTraits(stored.Board, champions, traits, stored.Duration);
                    var display = full ?? (composition as ITftPluginBoardPreview)?.ReadPartialBoardTraits(
                        stored.Board, champions, traits, stored.Duration);
                    var state = IsTftReviewPausedByActiveMatch ? "Paused" : "Queued";
                    var matched = _tftBoardPreviews.TryGetValue(clipId, out var preview) &&
                        preview.Selection == _settings.TftCompSource ? preview.Review : null;
                    review = ApplyTftBoardPreview(review, display, full is not null ? matched : null, state);
                    if (full is { Count: > 0 } && review?.CompProviderReviews is not { Count: > 0 })
                        RequestTftBoardPreview(clipId);
                }
            }
        }
        if (review is null || !_tftAugmentCatalog.IsInstalled)
        {
            return review is null ? null : TftCompSources.ForDisplay(review, _settings.TftCompSource);
        }

        if (review.FinalTraits is { Count: > 0 } displayTraits)
            review = review with { FinalTraits = TftTraitPresentation.WithoutSiteDescriptions(displayTraits) };

        var enrichedRounds = review.Rounds;
        if (review.Rounds.Count > 0)
        {
            var lookup = await GetTftCatalogLookupAsync(ct);
            if (lookup.Count > 0)
            {
                TftAugmentChoice? EnrichChoice(TftAugmentChoice? choice)
                {
                    if (choice is null) return null;
                    var key = TftAugmentCatalog.Normalize(choice.Name);
                    if (key.Length == 0 || !lookup.TryGetValue(key, out var card))
                    {
                        var refreshedCat = TftAugmentCatalog.ClassifyCategory("", choice.Name, choice.Description);
                        return choice.Category == refreshedCat
                            ? choice
                            : choice with { Category = refreshedCat };
                    }
                    var cardCat = card.Category ?? TftAugmentCatalog.ClassifyCategory(card.Id, card.Name, card.Description);
                    if (!string.IsNullOrWhiteSpace(choice.ImageFile) &&
                        !string.IsNullOrWhiteSpace(choice.Description) &&
                        choice.Category == cardCat)
                    {
                        return choice;
                    }
                    return choice with
                    {
                        Description = choice.Description ?? card.Description,
                        ImageFile = choice.ImageFile ?? card.ImageFile,
                        Category = cardCat
                    };
                }

                enrichedRounds = review.Rounds
                    .Select(round => round with
                    {
                        Slots = round.Slots
                            .Select(slot => slot with
                            {
                                Initial = EnrichChoice(slot.Initial),
                                Replacements = slot.Replacements.Select(c => EnrichChoice(c)!).ToArray()
                            })
                            .ToArray(),
                        Selected = EnrichChoice(round.Selected)
                    })
                    .ToArray();
            }
        }

        var enrichedShopRounds = review.ShopRounds;
        if (review.ShopRounds is { Count: > 0 })
        {
            var champImages = await GetTftChampionImageLookupAsync(ct);
            if (champImages.Count > 0)
            {
                enrichedShopRounds = review.ShopRounds
                    .Select(round => round with
                    {
                        Snapshots = round.Snapshots
                            .Select(snap => snap with
                            {
                                Cards = snap.Cards
                                    .Select(card => string.IsNullOrWhiteSpace(card.ImageFile) &&
                                                    champImages.TryGetValue(TftAugmentCatalog.Normalize(card.Name), out var img)
                                        ? card with { ImageFile = img }
                                        : card)
                                    .ToArray()
                            })
                            .ToArray(),
                        StarHits = round.StarHits
                            .Select(hit => string.IsNullOrWhiteSpace(hit.ImageFile) &&
                                           champImages.TryGetValue(TftAugmentCatalog.Normalize(hit.UnitName), out var img)
                                ? hit with { ImageFile = img }
                                : hit)
                            .ToArray()
                    })
                    .ToArray();
            }
        }

        if (enrichedRounds.Count > 0 && (await _clipRepo.GetClipByIdAsync(clipId, ct)) is
            { GameId: "tft", DeletedAtUtc: null, Metadata.TftFinalBoard: { SetNumber: { } set, GamePatch: { } patch } } &&
            TftReferenceProtocol.IsScope(set, patch))
        {
            RememberViewedReferenceScope(set, patch);
            if (_tftReferences.Get(set, patch) is { } reference)
                enrichedRounds = ReferenceAugmentDisplay(enrichedRounds, reference, _settings.Language);
        }
        var enriched = TftCompSources.ForDisplay(review with { Rounds = enrichedRounds, ShopRounds = enrichedShopRounds }, _settings.TftCompSource);
        if (ct.IsCancellationRequested) return null;
        PrewarmTftReview(enriched);
        return enriched;
    }

    private async Task<Dictionary<string, string>> GetTftChampionImageLookupAsync(CancellationToken ct)
    {
        if (_tftChampionImageLookupCache is { Count: > 0 } cached) return cached;
        try
        {
            var champs = await _tftAugmentCatalog.LoadChampionsAsync(ct);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in champs)
            {
                if (string.IsNullOrWhiteSpace(c.ImageFile)) continue;
                var key = TftAugmentCatalog.Normalize(c.Name);
                if (key.Length > 0 && !map.ContainsKey(key))
                {
                    map[key] = c.ImageFile;
                }
            }
            _tftChampionImageLookupCache = map;
            return map;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Debug.WriteLine(ex);
            return [];
        }
    }

    private async Task<Dictionary<string, TftAugmentCatalog.Card>> GetTftCatalogLookupAsync(CancellationToken ct)
    {
        if (_tftCatalogLookupCache is { Count: > 0 } cached) return cached;
        try
        {
            var cards = await _tftAugmentCatalog.LoadAsync(ct);
            var map = new Dictionary<string, TftAugmentCatalog.Card>(StringComparer.Ordinal);
            foreach (var card in cards)
            {
                var key = TftAugmentCatalog.Normalize(card.Name);
                if (key.Length == 0) continue;
                if (!map.TryGetValue(key, out var existing) ||
                    (string.IsNullOrWhiteSpace(existing.ImageFile) && !string.IsNullOrWhiteSpace(card.ImageFile)))
                {
                    map[key] = card;
                }
            }
            _tftCatalogLookupCache = map;
            return map;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Debug.WriteLine(ex);
            return [];
        }
    }

    private bool TftAugmentReviewActive => _settings.TftAugmentReviewEnabled && TftPluginFeaturesAvailable;

    internal bool IsTftReviewPausedByActiveMatch =>
        _recorder.GameMatchClock is { DurationSeconds: null } ||
        _recorder.MatchStartUtc.HasValue ||
        _isManualRecording ||
        (_currentGame is { Profile.RecordingMode: RecordingMode.FullGame } && _recorder.IsRunning);

    private void PauseTftReviewForActiveMatch()
    {
        _tftReviewCts?.Cancel();
        _nextTftReviewCheckUtc = DateTimeOffset.UtcNow.AddSeconds(5);
        TftAugmentReviewUpdated?.Invoke("*");
    }

    private void ResumeTftReviewWhenIdle()
    {
        _nextTftReviewCheckUtc = DateTimeOffset.MinValue;
        TftAugmentReviewUpdated?.Invoke("*");
    }

    private async Task QueueTftAugmentReviewAsync(ClipRecord clip)
    {
        if (clip.GameId != "tft" || !TftAugmentReviewActive) return;
        try
        {
            await _clipRepo.QueueTftAugmentReviewAsync(clip.Id);
            if (clip.Metadata?.TftFinalBoard is not null) RequestTftBoardPreview(clip.Id);
            _nextTftReviewCheckUtc = DateTimeOffset.MinValue;
            TftAugmentReviewUpdated?.Invoke(clip.Id);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    internal static TftAugmentReview ProtectTftRescan(TftAugmentReview? previous, TftAugmentReview result, TftReviewScope scope)
    {
        if (previous is not { State: "Ready" }) return result;
        if (result.State != "Ready") return previous with { RescanFailed = true };

        // Loss confirmation is independent of augment OCR. A missing or
        // partially obscured replay must not erase earlier paired evidence.
        if ((scope.IncludeAugments || scope.IncludeShop) && previous.ReplayLosses is { Count: > 0 } priorLosses)
            result = result with
            {
                ReplayLosses = (result.ReplayLosses ?? []).Concat(priorLosses)
                    .DistinctBy(loss => loss.Stage).OrderBy(loss => loss.OffsetSeconds).ToArray()
            };

        // A missing catalog or failed decode can leave a selected pass empty even on a Ready result.
        var keepAugments = scope.IncludeAugments && result.Rounds.Count == 0 && previous.Rounds.Count > 0;
        var keepShop = scope.IncludeShop &&
            (result.ShopRounds is not { Count: > 0 } && previous.ShopRounds is { Count: > 0 } ||
             previous.ShopLuck is { SampledRerolls: > 0 } oldLuck &&
             (result.ShopLuck?.SampledRerolls ?? 0) < oldLuck.SampledRerolls ||
             previous.ShopLuck?.Draws is { Count: > 0 } priorDraws &&
             (result.ShopLuck?.Draws is not { } draws ||
                 priorDraws.Select(d => d.Input).Except(draws.Select(d => d.Input)).Any()));
        var keepTraits = scope.IncludeTraits && result.FinalTraits is not { Count: > 0 } && previous.FinalTraits is { Count: > 0 };
        if (!keepAugments && !keepShop && !keepTraits) return result;

        return MergeTftReviewWithScope(previous, result, new(!keepAugments, !keepShop, !keepTraits)) with
        {
            RescanFailed = true,
            ReplayLosses = result.ReplayLosses,
            DetectedComp = keepTraits ? previous.DetectedComp : result.DetectedComp,
            CompProviderReviews = keepTraits ? previous.CompProviderReviews : result.CompProviderReviews,
            CompCatalogProvider = keepTraits ? previous.CompCatalogProvider : result.CompCatalogProvider,
            CompCatalogStatus = keepTraits ? previous.CompCatalogStatus : result.CompCatalogStatus
        };
    }

    internal static TftAugmentReview MergeTftReviewWithScope(
        TftAugmentReview? existing,
        TftAugmentReview incoming,
        TftReviewScope scope)
    {
        if (existing is null || (scope.IncludeAugments && scope.IncludeShop && scope.IncludeTraits))
        {
            return incoming;
        }

        var rounds = scope.IncludeAugments ? incoming.Rounds : existing.Rounds;
        var shopRounds = scope.IncludeShop ? incoming.ShopRounds : existing.ShopRounds;
        var shopLuck = scope.IncludeShop ? incoming.ShopLuck : existing.ShopLuck;
        var finalTraits = scope.IncludeTraits ? incoming.FinalTraits : existing.FinalTraits;
        var traitOverflow = scope.IncludeTraits ? incoming.TraitOverflowCount : existing.TraitOverflowCount;
        var detectedComp = scope.IncludeTraits
            ? incoming.DetectedComp
            : (incoming.DetectedComp ?? existing.DetectedComp);
        return incoming with { Rounds = rounds, ShopRounds = shopRounds, ShopLuck = shopLuck, FinalTraits = finalTraits,
            ReplayLosses = (scope.IncludeAugments || scope.IncludeShop) && incoming.ReplayLosses != null
                ? incoming.ReplayLosses : existing.ReplayLosses,
            TraitOverflowCount = traitOverflow, DetectedComp = detectedComp };
    }

    private Task<TftCompCatalogResult[]> LoadTftCompCatalogsAsync(string? selection, IReadOnlyList<TftChampionInfo> champions, CancellationToken ct, bool forceRefresh = false) =>
        Task.WhenAll(TftCompSources.SelectedProviders(selection).Select(provider => _tftAugmentCatalog.LoadCompsAsync(provider, champions, ct, forceRefresh)));

    public Task<string> ReanalyzeTftCompsAsync(string clipId) => RefreshTftCompsAsync(clipId, forceRefresh: true);

    private async Task<string> RefreshTftCompsAsync(string clipId, bool forceRefresh)
    {
        if (GetTftPluginLifetime() is not { } plugin) return "noEvidence";
        if (!_settings.TftAugmentReviewEnabled) return "featureDisabled";
        if (IsTftReviewPausedByActiveMatch) return "duringMatch";
        using var work = plugin.TryAcquire();
        if (work is null) return "noEvidence";
        if (plugin.Composition is not { } composition) return "pluginUpdateRequired";
        var ct = plugin.Token;
        var (snapshot, version) = await _clipRepo.LoadTftReviewVersionAsync(clipId);
        if (snapshot?.State is "Queued" or "Paused") return "busy";
        if (snapshot is not { State: "Ready" } || version is null) return "noEvidence";
        var clip = await _clipRepo.GetClipByIdAsync(clipId);
        if (clip is not { GameId: "tft", DeletedAtUtc: null }) return "noEvidence";
        var finalBoard = clip.Metadata?.TftFinalBoard;
        snapshot = HostTraitEvidence.RemoveLegacyEstimates(snapshot);
        if (!TftCompSources.HasCompEvidence(snapshot, finalBoard)) return "noEvidence";

        // Saved evidence only: re-match the final board without reopening the video.
        var selection = _settings.TftCompSource;
        var champions = await _tftAugmentCatalog.LoadChampionsAsync(ct);
        var traits = await _tftAugmentCatalog.LoadTraitsAsync(ct);
        if (IsTftReviewPausedByActiveMatch) return "duringMatch";
        var catalogs = await LoadTftCompCatalogsAsync(selection, champions, ct, forceRefresh);
        if (IsTftReviewPausedByActiveMatch) return "duringMatch";
        var anchor = HostTraitEvidence.FinalBoardAnchor(clip);
        if (finalBoard is not null && composition.ReadBoardTraits(finalBoard, champions, traits, anchor) is { } derived)
            snapshot = snapshot with { FinalTraits = derived, TraitOverflowCount = null };
        var updated = TftCompSources.KeepInactiveResults(snapshot, TftCompSources.WithCatalogRefresh(
            composition.Analyze(snapshot, catalogs, traits, champions, anchor, finalBoard), catalogs))
            with { FinalTraits = snapshot.FinalTraits };
        // A full re-scan or another window can replace the same review while the catalogs are loading.
        if (ct.IsCancellationRequested || !await _clipRepo.TrySaveRefreshedTftCompsAsync(clipId, updated, version, ct)) return "busy";
        await TryApplyCompletedTftTitleAsync(clip, updated, composition, catalogs, traits, champions, finalBoard, ct);
        TftAugmentReviewUpdated?.Invoke(clipId);
        return "ready";
    }

    public async Task<bool> SaveTftWaveGoalsAsync(string clipId, long startMs, TftWaveGoal[] goals)
    {
        if (!TftPluginFeaturesAvailable || !await _clipRepo.SetWaveGoalsAsync(clipId, startMs, goals)) return false;
        TftAugmentReviewUpdated?.Invoke(clipId);
        return true;
    }

    private delegate Task<TftAugmentReview> RefineWave(ClipRecord clip, string ffmpeg, IReadOnlyList<TftChampionInfo> champions,
        TftAugmentReview previous, double start, double end, CancellationToken ct, Action<int> progress);

    public async Task<bool> ReanalyzeTftAugmentReviewAsync(string clipId, TftReviewScope? scope = null)
    {
        if (!_settings.TftAugmentReviewEnabled || !_ffmpegLocation.IsReady || GetTftPluginLifetime() is not { } plugin) return false;
        using var work = plugin.TryAcquire();
        if (work is null) return false;
        var effectiveScope = scope is { HasAny: true } ? scope : TftReviewScope.All;

        if (!await _clipRepo.RequeueTftAugmentReviewAsync(clipId, plugin.Token, effectiveScope)) return false;
        _nextTftReviewCheckUtc = DateTimeOffset.MinValue;
        TftAugmentReviewUpdated?.Invoke(clipId);
        return true;
    }

    private DateTimeOffset _nextTftBoardArtBackfillUtc;
    private DateTimeOffset _nextTftPreferredBoardCheckUtc;
    private DateTimeOffset _lastTftPreferredBoardCheckUtc;
    private string? _lastTftPreferredArtClip;
    private string? _preferredTftBoardArtClip;
    private Task? _tftBoardArtBackfillTask;
    private bool CanWarmTftBoardArt(bool requestedByReview) =>
        TftBoardArtWarmPolicy.CanRun(_currentGame?.Profile.GameId, requestedByReview, IsTftReviewPausedByActiveMatch);

    public bool RequestTftBoardArt(string clipId)
    {
        if (!TftPluginFeaturesAvailable || clipId.Length is 0 or > 100 ||
            !clipId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
        Interlocked.Exchange(ref _preferredTftBoardArtClip, clipId);
        return true;
    }

    private void StartTftBoardArtBackfill()
    {
        var now = DateTimeOffset.UtcNow;
        var pending = Volatile.Read(ref _preferredTftBoardArtClip);
        var prioritize = pending is not null && (now >= _nextTftPreferredBoardCheckUtc ||
            (pending != _lastTftPreferredArtClip && now - _lastTftPreferredBoardCheckUtc >= TimeSpan.FromSeconds(5)));
        if (!CanWarmTftBoardArt(prioritize) || _tftBoardArtBackfillTask is { IsCompleted: false } ||
            (!prioritize && now < _nextTftBoardArtBackfillUtc) ||
            GetTftPluginLifetime() is not { } plugin || plugin.TryAcquire() is not { } work) return;

        // Recent recordings get art without reanalysis. An explicitly opened older recording
        // can get first priority, but repeated review opens don't start an unbounded job queue.
        var preferredClip = prioritize ? Interlocked.Exchange(ref _preferredTftBoardArtClip, null) : null;
        if (prioritize)
        {
            _lastTftPreferredArtClip = preferredClip;
            _lastTftPreferredBoardCheckUtc = now;
            _nextTftPreferredBoardCheckUtc = now.AddMinutes(1);
        }
        else _nextTftBoardArtBackfillUtc = now.AddMinutes(15);
        _tftBoardArtBackfillTask = Task.Run(async () =>
        {
            using (work)
            {
                try
                {
                    if (!CanWarmTftBoardArt(prioritize)) return;
                    var ids = await _clipRepo.GetRecentTftBoardArtIdsAsync(plugin.Token, preferredClip);
                    await WarmTftBoardArtAsync(ids.Champions, ids.Items, prioritize, plugin.Token);
                }
                catch (OperationCanceledException) when (plugin.Token.IsCancellationRequested) { }
                catch (Exception ex) { Debug.WriteLine(ex); }
                finally
                {
                    if (preferredClip is not null && !plugin.Token.IsCancellationRequested && !CanWarmTftBoardArt(prioritize))
                        Interlocked.CompareExchange(ref _preferredTftBoardArtClip, preferredClip, null);
                }
            }
        });
    }

    private async Task WarmTftBoardArtAsync(IEnumerable<string> championIds, IEnumerable<string> itemIds,
        bool requestedByReview, CancellationToken ct)
    {
        bool IsIdle() => CanWarmTftBoardArt(requestedByReview);
        if (!IsIdle()) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monitor = CancelWhenBusyAsync();
        try { await Task.WhenAll(WarmItemsAsync(), WarmPortraitsAsync()); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { stop.Cancel(); await monitor; }

        async Task WarmItemsAsync()
        {
            await _tftAugmentCatalog.WarmBoardItemArtAsync(itemIds, IsIdle, stop.Token,
                onCommitted: id =>
                {
                    if (!ct.IsCancellationRequested) TftItemArtUpdated?.Invoke(id);
                }, requestedByReview: requestedByReview);
        }

        async Task WarmPortraitsAsync()
        {
            var portraits = await _tftAugmentCatalog.WarmBoardPortraitsAsync(championIds, IsIdle, stop.Token);
            if (portraits.Length > 0 && !ct.IsCancellationRequested) TftChampionArtUpdated?.Invoke(portraits);
        }

        async Task CancelWhenBusyAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
                while (await timer.WaitForNextTickAsync(stop.Token))
                    if (!IsIdle()) { stop.Cancel(); break; }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private TftReviewToolUpdateStatus VisibleTftUpdateStatus(TftReviewToolUpdateStatus status)
    {
        if (!TftAugmentCatalogInstalled) return new("notInstalled", null, null);
        if (TftPluginFeaturesAvailable) return status;
        var blocker = GetTftHostRefreshBlocker(out _);
        var unavailable = blocker == TftClientRestartRequired ? blocker
            : status.State is "checking" or "waitingForIdle" or "error" or "unavailable" or "standardLaunchRequired"
                ? status.State
                : blocker ?? "repairRequired";
        return status with { State = unavailable, InstalledVersion = null, InstalledSource = null,
            AvailableVersion = null, CompatibleHostVersion = null, ReleaseNotes = null, InstalledReleaseNotes = null };
    }

    private TftReviewToolUpdateStatus ReportTftHostStatus(string state)
    {
        // The refresh loop rechecks every few seconds. Do not repeatedly notify
        // the UI about the same outstanding in-match restart.
        var previous = _tftReviewToolUpdater.Status;
        return VisibleTftUpdateStatus(state == TftClientRestartRequired && previous.State == state
            ? previous : _tftReviewToolUpdater.ReportHostStatus(state));
    }

    public TftReviewToolUpdateStatus GetTftReviewToolUpdateStatus()
    {
        ObserveActiveTftPackage(verifyBytes: true);
        return VisibleTftUpdateStatus(_tftReviewToolUpdater.Status);
    }

    public async Task<TftReviewToolUpdateStatus> CheckTftReviewToolUpdateAsync()
    {
        var shutdown = _tickCts?.Token ?? CancellationToken.None;
        var verified = ObserveActiveTftPackage(verifyBytes: true);
        if (verified) StartReferenceDiscovery(shutdown, manual: true);
        if (!verified || NeedsInstalledTftCaptureExtras())
        {
            var repaired = await RefreshInstalledTftPluginAsync(shutdown);
            if (!verified && TftPluginFeaturesAvailable) StartReferenceDiscovery(shutdown, manual: true);
            return repaired;
        }
        // Compatibility is not proof that the independently signed binary feed was queried.
        if (!_tftReviewToolUpdater.CanCheckAutomatically) return ReportTftHostStatus("hostCompatible");
        if (_tftReviewToolUpdater.Status is { State: "restartRequired" } staged) return staged;
        if (GetSignedTftUpdateBlocker() is { } blocker) return ReportTftHostStatus(blocker);
        return VisibleTftUpdateStatus(await _tftReviewToolUpdater.CheckAsync(shutdown));
    }

    public async Task<TftReviewToolUpdateStatus> ApplyTftReviewToolUpdateAsync()
    {
        if (!ObserveActiveTftPackage(verifyBytes: true)) return VisibleTftUpdateStatus(_tftReviewToolUpdater.Status);
        var shutdown = _tickCts?.Token ?? CancellationToken.None;
        // One UI action covers both verified channels, but neither waits for
        // the other's download or claims its completion. Reuse in-flight data work.
        if (_tftReviewToolUpdater.Status is { State: "available", HostVersion: { } host, CompatibleHostVersion: { } compatible }
            && string.Equals(host, compatible, StringComparison.Ordinal))
            StartReferenceDiscovery(shutdown, manual: true);
        return VisibleTftUpdateStatus(await _tftReviewToolUpdater.ApplyAsync(_opGate, _tftPackageGate, GetSignedTftUpdateBlocker, shutdown));
    }

    public string RequestTftHelperRestart(Func<bool> queueRestart)
    {
        if (!_opGate.Wait(0)) return "busy";
        try
        {
            if (!_tftPackageGate.Wait(0)) return "busy";
            try
            {
                if (_tftRestartReserved) return "accepted";
                var staged = GetTftReviewToolUpdateStatus();
                if (staged.State != "restartRequired" || !staged.IndependentUpdatesSupported ||
                    string.IsNullOrEmpty(staged.AvailableVersion) || string.IsNullOrEmpty(staged.HostVersion) ||
                    staged.HostVersion != staged.CompatibleHostVersion)
                    return "notReady";
                _tftRestartReserved = true;
                var accepted = false;
                try
                {
                    if (_isManualRecording || _recorder.IsRunning || GetSignedTftUpdateBlocker() is not null)
                        return "busy";
                    accepted = queueRestart();
                    return accepted ? "accepted" : "error";
                }
                finally { if (!accepted) _tftRestartReserved = false; }
            }
            finally { _tftPackageGate.Release(); }
        }
        finally { _opGate.Release(); }
    }

    // Shares the closed/verified-lobby and recorder guard of host repair, but
    // does not set that channel's TFT-client restart marker. A signed package
    // is only ever selected by a new Owl.Rec process.
    private string? GetSignedTftUpdateBlocker() =>
        GetTftHostRefreshBlocker(out _) is null ? null : "waitingForIdle";

    private void StartReviewToolUpdateCheck(CancellationToken shutdown)
    {
        if (_tftUpdateCheckTask is { IsCompleted: false } || DateTimeOffset.UtcNow < _nextTftReviewToolCheckUtc ||
            !TftPluginFeaturesAvailable || !_tftReviewToolUpdater.CanCheckAutomatically || GetSignedTftUpdateBlocker() is not null) return;
        _nextTftReviewToolCheckUtc = DateTimeOffset.UtcNow.AddHours(6);
        _tftUpdateCheckTask = Task.Run(async () =>
        {
            if (!_tftReviewToolUpdater.CanCheckAutomatically || GetSignedTftUpdateBlocker() is not null) return;
            try { await _tftReviewToolUpdater.CheckAsync(shutdown); }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        }, CancellationToken.None);
    }

    private void StartInstalledTftPluginRefresh(CancellationToken shutdown)
    {
        if (TftPluginFeaturesAvailable ? !NeedsInstalledTftCaptureExtras() : !_tftAugmentCatalog.ShouldRefreshInstalledModule) return;
        lock (_tftPluginRefreshSync)
        {
            if (_tftPluginRefreshTask is { IsCompleted: false } || DateTimeOffset.UtcNow < _nextTftPluginRefreshUtc) return;
            _ = RefreshInstalledTftPluginAsync(shutdown);
        }
    }

    private bool TryGetTftHostRefreshScope(out ActiveGameProcess? game) => GetTftHostRefreshBlocker(out game) is null;

    private string? GetTftHostRefreshBlocker(out ActiveGameProcess? game, bool deferActiveRepair = false)
    {
        game = _currentGame;
        if (_gameDetector.CurrentGame is { } detected && detected.ProcessId != game?.ProcessId ||
            game is not null && (!IsTftGame(game.Profile.GameId) ||
                !game.ProcessName.Equals(TftStandaloneLobbyEvidence.ProcessName, StringComparison.OrdinalIgnoreCase)))
            return "waitingForIdle";

        var observation = _observeTftRefreshPhase(game);
        if (!TftPluginFeaturesAvailable && observation.Client is { } client && _tftAugmentCatalog.ShouldRefreshInstalledModule)
        {
            var pending = Volatile.Read(ref _pendingTftClientRestart);
            if (client == pending) return TftClientRestartRequired;
            if (deferActiveRepair && observation.Phase == TftStandaloneLobbyEvidence.RefreshPhase.ActiveMatch)
            {
                Volatile.Write(ref _pendingTftClientRestart, client);
                _tftAugmentCatalog.StoreClientRestartDeferral(client);
                return TftClientRestartRequired;
            }
        }

        return observation.Idle && !IsTftReviewPausedByActiveMatch && Volatile.Read(ref _replayOrBookmarkPending) == 0 &&
            _pendingModePromptGame is null ? null : "waitingForIdle";
    }

    internal Task<TftReviewToolUpdateStatus> RefreshInstalledTftPluginAsync(CancellationToken shutdown)
    {
        lock (_tftPluginRefreshSync)
        {
            if (_tftPluginRefreshTask is { IsCompleted: false } alreadyRunning) return alreadyRunning;
            _nextTftPluginRefreshUtc = DateTimeOffset.UtcNow.Add(TftPluginRefreshRetry);
            return _tftPluginRefreshTask = Task.Run(async () =>
            {
                var result = await RefreshInstalledTftPluginCoreAsync(shutdown);
                // The TFT client can close between the blocker report and its UI
                // projection. Use the recorded decision as well as the visible
                // state so this race cannot skip the prompt idle retry.
                if (result.State is "waitingForIdle" or TftClientRestartRequired ||
                    _tftReviewToolUpdater.Status.State is "waitingForIdle" or TftClientRestartRequired)
                    lock (_tftPluginRefreshSync) _nextTftPluginRefreshUtc = DateTimeOffset.UtcNow.Add(TftPluginIdleRecheck);
                return result;
            }, CancellationToken.None);
        }
    }

    private async Task<TftReviewToolUpdateStatus> RefreshInstalledTftPluginCoreAsync(CancellationToken shutdown)
    {
        try
        {
            if (!TftAugmentCatalogInstalled) return ReportTftHostStatus("notInstalled");
            var packageAvailable = ObserveActiveTftPackage();
            if (packageAvailable && !NeedsInstalledTftCaptureExtras())
                return ReportTftHostStatus("hostCompatible");
            if (GetTftHostRefreshBlocker(out _, deferActiveRepair: !packageAvailable) is { } blocker)
                return ReportTftHostStatus(blocker);
            if (!packageAvailable && _tftAugmentCatalog.ShouldRefreshInstalledModule)
            {
                ReportTftHostStatus("checking");
                string? publicationBlocker = null;
                if (!await _tftAugmentCatalog.RefreshInstalledModuleAsync(shutdown,
                    () => (publicationBlocker = GetTftHostRefreshBlocker(out _, deferActiveRepair: true)) is null))
                    return ReportTftHostStatus(publicationBlocker ??
                        GetTftHostRefreshBlocker(out _, deferActiveRepair: true) ?? "error");
            }

            // Downloads and disk staging never hold recording or install controls.
            // Only activate while idle, after any concurrently requested manual operation.
            await _opGate.WaitAsync(shutdown);
            try
            {
                if (!await _tftPackageGate.WaitAsync(0, shutdown))
                    return ReportTftHostStatus("waitingForIdle");
                try
                {
                    // The game may have entered or left a match during the file download.
                    if (GetTftHostRefreshBlocker(out var lobby, deferActiveRepair: !packageAvailable) is { } activationBlocker)
                        return ReportTftHostStatus(activationBlocker);
                    if (Volatile.Read(ref _tftPluginLifetime) is not null && !ObserveActiveTftPackage())
                        await DeactivateTftPluginAsync();
                    ActivateInstalledTftPlugin();
                    if (TftPluginFeaturesAvailable)
                    {
                        _tftAugmentCatalog.MarkHostRefreshActivated();
                        _tftAugmentCatalog.ClearClientRestartDeferral();
                        Volatile.Write(ref _pendingTftClientRestart, null);
                    }
                    if (lobby is not null && TftPluginFeaturesAvailable && NeedsInstalledTftCaptureExtras() &&
                        _activeIntegration is TeamfightTacticsIntegration capture &&
                        !await capture.TryEnableCaptureExtrasAsync(CreateTftCaptureExtras, shutdown))
                        return ReportTftHostStatus("captureUnavailable");
                }
                finally { _tftPackageGate.Release(); }
            }
            finally { _opGate.Release(); }
            return ReportTftHostStatus(TftPluginFeaturesAvailable ? "hostCompatible" :
                !_tftAugmentCatalog.HostRefreshMayUseUserCache ? "standardLaunchRequired" : "unavailable");
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return VisibleTftUpdateStatus(_tftReviewToolUpdater.Status); }
        catch (Exception ex)
        {
            Debug.WriteLine($"Couldn't activate refreshed TFT Helper: {ex.Message}");
            return ReportTftHostStatus("error");
        }
    }

    internal static TftAugmentReview? ApplyTftBoardPreview(TftAugmentReview? review, IReadOnlyList<TftFinalTrait>? display,
        TftAugmentReview? matched, string pendingState)
    {
        if (display is not { Count: > 0 }) return review;
        review ??= new(pendingState, []);
        // A completed/sidebar result takes precedence; never change review state or counts.
        if (review.FinalTraits is not { Count: > 0 }) review = review with { FinalTraits = display };
        return matched is null || review.CompProviderReviews is { Count: > 0 } ? review : review with
        {
            DetectedComp = matched.DetectedComp,
            CompProviderReviews = matched.CompProviderReviews,
            CompCatalogProvider = matched.CompCatalogProvider,
            CompCatalogStatus = matched.CompCatalogStatus
        };
    }

    private void RequestTftBoardPreview(string id)
    {
        if (Volatile.Read(ref _tftBoardPreviewActiveId) == id || _tftBoardPreviewPending.Count >= 64 ||
            _tftBoardPreviews.TryGetValue(id, out var prior) && prior.Selection == _settings.TftCompSource &&
            DateTimeOffset.UtcNow - prior.Checked < TimeSpan.FromMinutes(10)) return;
        _tftBoardPreviewPending.TryAdd(id, 0);
    }

    private void StartQueuedTftBoardPreview()
    {
        if (!_settings.TftAugmentReviewEnabled || IsTftReviewPausedByActiveMatch ||
            _tftBoardPreviewTask is { IsCompleted: false } || _tftBoardPreviewPending.IsEmpty ||
            GetTftPluginLifetime() is not { Composition: { } composition } plugin ||
            plugin.TryAcquire() is not { } work) return;
        var id = _tftBoardPreviewPending.Keys.FirstOrDefault();
        if (id is null || !_tftBoardPreviewPending.TryRemove(id, out _))
        {
            work.Dispose();
            return;
        }

        var selection = _settings.TftCompSource;
        Volatile.Write(ref _tftBoardPreviewActiveId, id);
        _tftBoardPreviewTask = Task.Run(async () =>
        {
            using (work)
            {
                var ct = plugin.Token;
                TftAugmentReview? projection = null;
                try
                {
                    if (await _clipRepo.GetClipByIdAsync(id, ct) is not
                        { GameId: "tft", DeletedAtUtc: null, Metadata.TftFinalBoard: { } board } clip) return;
                    var (champions, traits) = await _tftAugmentCatalog.ReadLocalBoardTraitCatalogsAsync(ct);
                    if (champions.Length == 0 || traits.Length == 0) return;
                    var anchor = HostTraitEvidence.FinalBoardAnchor(clip);
                    var full = composition.ReadBoardTraits(board, champions, traits, anchor);
                    if (full is not { Count: > 0 } || IsTftReviewPausedByActiveMatch) return;
                    var catalogs = await LoadTftCompCatalogsAsync(selection, champions, ct);
                    if (ct.IsCancellationRequested || IsTftReviewPausedByActiveMatch ||
                        selection != _settings.TftCompSource) return;
                    var seed = new TftAugmentReview("Queued", [], FinalTraits: full);
                    projection = TftCompSources.WithCatalogRefresh(
                        composition.Analyze(seed, catalogs, traits, champions, anchor, board), catalogs);
                    var evidence = TftPostgameTitlePhase.VerifiedTraits(full);
                    await MatchAndApplyTftTitleAsync(clip, composition, catalogs, traits, champions, board, evidence, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Debug.WriteLine($"TFT board-only preview skipped: {ex.Message}");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                finally
                {
                    if (!ct.IsCancellationRequested && !IsTftReviewPausedByActiveMatch)
                    {
                        if (_tftBoardPreviews.Count >= 128)
                        {
                            var oldest = _tftBoardPreviews.MinBy(pair => pair.Value.Checked).Key;
                            if (oldest is not null) _tftBoardPreviews.TryRemove(oldest, out _);
                        }
                        _tftBoardPreviews[id] = (selection, DateTimeOffset.UtcNow, projection);
                        if (projection is not null) TftAugmentReviewUpdated?.Invoke(id);
                    }
                    Volatile.Write(ref _tftBoardPreviewActiveId, null);
                }
            }
        });
    }

    private void StartQueuedTftReview(CancellationToken shutdown)
    {
        if (!_settings.TftAugmentReviewEnabled || GetTftPluginLifetime() is not { } plugin ||
            !_ffmpegLocation.IsReady || _tftReviewTask is { IsCompleted: false } ||
            IsTftReviewPausedByActiveMatch ||
            DateTimeOffset.UtcNow < _nextTftReviewCheckUtc) return;
        _nextTftReviewCheckUtc = DateTimeOffset.UtcNow.AddSeconds(15);
        _tftReviewCts?.Dispose();
        _tftReviewCts = CancellationTokenSource.CreateLinkedTokenSource(shutdown, plugin.Token);
        var ct = _tftReviewCts.Token;
        var ffmpeg = _ffmpegLocation.FfmpegPath;
        _tftReviewTask = Task.Run(() => AnalyzeQueuedTftReviewAsync(ffmpeg, ct), CancellationToken.None);
    }

    private async Task AnalyzeQueuedTftReviewAsync(string ffmpeg, CancellationToken ct)
    {
        string? activeClipId = null;
        try
        {
            if (GetTftPluginLifetime() is not { } plugin) return;
            var id = await _clipRepo.NextTftAugmentReviewAsync(ct);
            if (id is null) return;
            activeClipId = id;
            var clip = await _clipRepo.GetClipByIdAsync(id, ct);
            if (clip is null || clip.DeletedAtUtc.HasValue) return;
            var (requestedScope, existingReview) = await _clipRepo.LoadTftRescanAsync(id, ct);
            if (existingReview?.State != "Ready") existingReview = null;
            var scope = requestedScope ?? TftReviewScope.All;
            TftAugmentReview result;
            Func<TftAugmentReview, Task>? completeTitle = null;
            var finalBoard = clip.Metadata?.TftFinalBoard;
            try
            {
                var initialProgress = new TftAugmentReviewProgress(id, "Preparing", 2);
                _tftReviewProgress[id] = initialProgress;
                TftAugmentReviewProgressChanged?.Invoke(initialProgress);

                var (pluginDllPath, pluginManifestPath) = _tftAugmentCatalog.GetActivePluginPaths();
                var analyzer = LoadVerifiedTftAnalyzer();
                if (analyzer is null)
                {
                    LogTftReviewDiagnostic($"clip={id} Failed to load TFT plugin from '{pluginDllPath}' (exists={File.Exists(pluginDllPath)}, manifestExists={File.Exists(pluginManifestPath)})");
                    result = new("Failed", []);
                }
                else if (scope.WaveStart is double startAt && scope.WaveEnd is double endAt && existingReview is not null)
                {
                    var refine = analyzer.GetType().GetMethod("RefineShopWaveAsync")?.CreateDelegate<RefineWave>(analyzer)
                        ?? throw new InvalidOperationException("TFT wave refinement unavailable");
                    var champions = await _tftAugmentCatalog.LoadChampionsAsync(ct);
                    result = await refine(clip, ffmpeg, champions, existingReview, startAt, endAt, ct, percent =>
                    {
                        var progress = new TftAugmentReviewProgress(id, "AnalyzingShop", Math.Max(2, percent));
                        _tftReviewProgress[id] = progress;
                        TftAugmentReviewProgressChanged?.Invoke(progress);
                    });
                    result = result with { RescanFailed = false };
                }
                else
                {
                    var cards = await _tftAugmentCatalog.LoadAsync(ct);
                    var champions = await _tftAugmentCatalog.LoadChampionsAsync(ct);
                    var traits = await _tftAugmentCatalog.LoadTraitsAsync(ct);
                    var composition = plugin.Composition;
                    var sourceSelection = _settings.TftCompSource;
                    Task<TftCompCatalogResult[]>? catalogTask = null;
                    TftCompCatalogResult[] catalogs = [];
                    Task<TftCompCatalogResult[]> GetCatalogsAsync() => composition is null
                        ? Task.FromResult(Array.Empty<TftCompCatalogResult>())
                        : catalogTask ??= LoadCatalogsSafelyAsync();
                    async Task<TftCompCatalogResult[]> LoadCatalogsSafelyAsync()
                    {
                        try { return await LoadTftCompCatalogsAsync(sourceSelection, champions, ct); }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            Debug.WriteLine($"TFT comp catalogs unavailable: {ex.Message}");
                            return [];
                        }
                    }
                    _tftCatalogLookupCache = null;
                    _tftChampionImageLookupCache = null;
                    var cardInfos = cards
                        .Select(c => new TftAugmentCardInfo(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category))
                        .ToArray();

                    var anchor = HostTraitEvidence.FinalBoardAnchor(clip);

                    void PublishPartial(TftAugmentReview partial) => PublishPartialForBoard(partial, finalBoard);

                    void PublishPartialForBoard(TftAugmentReview partial, TftFinalBoard? board)
                    {
                        if (ct.IsCancellationRequested) return;
                        var partialScope = new TftReviewScope(
                            IncludeAugments: scope.IncludeAugments && partial.Rounds.Count > 0,
                            IncludeShop: scope.IncludeShop && partial.ShopRounds is not null,
                            IncludeTraits: scope.IncludeTraits && partial.FinalTraits is not null);
                        var merged = MergeTftReviewWithScope(existingReview, partial with { State = "Queued" }, partialScope) with { DetectedComp = null };
                        merged = composition is null || catalogs.Length == 0 ? HostTraitEvidence.RemoveLegacyEstimates(merged)
                            : TftCompSources.WithCatalogRefresh(composition.Analyze(merged, catalogs, traits, champions, anchor, board), catalogs);
                        _inProgressTftReviews[id] = merged;
                        PrewarmTftReview(merged);
                        TftAugmentReviewUpdated?.Invoke(id);
                    }

                    void PublishProgress(TftAugmentReviewProgress progress)
                    {
                        _tftReviewProgress[id] = progress;
                        TftAugmentReviewProgressChanged?.Invoke(progress);
                    }

                    var earlyAttempted = false;
                    async Task ApplyEarlyTitleAsync(TftAugmentReview checkpoint, CancellationToken phaseToken)
                    {
                        if (earlyAttempted || requestedScope is not null || composition is null ||
                            IsTftReviewPausedByActiveMatch) return;
                        try
                        {
                            phaseToken.ThrowIfCancellationRequested();
                            var checkpointBoard = finalBoard;
                            // Settlement can arrive while the initial traits-only pass is running.
                            if (checkpointBoard is null && clip.Metadata?.MatchStartedAtUtc is { } matchStart &&
                                await _clipRepo.GetClipByIdAsync(id, phaseToken) is { DeletedAtUtc: null, Metadata: { } fresh } &&
                                fresh.MatchStartedAtUtc == matchStart && fresh.TftFinalBoard is { } lateBoard)
                            {
                                checkpointBoard = lateBoard;
                                if (composition.ReadBoardTraits(lateBoard, champions, traits, anchor) is { } derived)
                                    checkpoint = checkpoint with { FinalTraits = derived, TraitOverflowCount = null };
                            }

                            if (checkpointBoard?.Units is not { Count: >= 2 }) return;
                            var observed = TftPostgameTitlePhase.VerifiedTraits(checkpoint.FinalTraits);
                            if (observed.Length == 0) return;
                            earlyAttempted = true;
                            catalogs = await GetCatalogsAsync();
                            phaseToken.ThrowIfCancellationRequested();
                            if (!IsTftReviewPausedByActiveMatch)
                                await MatchAndApplyTftTitleAsync(clip, composition, catalogs, traits, champions,
                                    checkpointBoard, observed, phaseToken);
                            PublishPartialForBoard(checkpoint, checkpointBoard);
                        }
                        catch (Exception ex) when (!phaseToken.IsCancellationRequested)
                        {
                            Debug.WriteLine($"Early TFT title was skipped: {ex.Message}");
                        }
                    }

                    var checkpointAnalyzer = TftPostgameTitlePhase.Bind(analyzer);
                    result = checkpointAnalyzer is not null
                        ? await checkpointAnalyzer(clip, ffmpeg, cardInfos, champions, traits, _tftAugmentCatalog.IconsDirectoryPath,
                            scope, PublishPartial, ApplyEarlyTitleAsync, ct, PublishProgress)
                        : await analyzer.AnalyzeAsync(clip, ffmpeg, cardInfos, champions, traits, _tftAugmentCatalog.IconsDirectoryPath,
                            scope, PublishPartial, ct, PublishProgress);

                    result = MergeTftReviewWithScope(existingReview, result, scope);

                    catalogs = await GetCatalogsAsync();

                    // The saved clip may receive its verified board while OCR is running.
                    // Prefer it for the selected trait pass without running another scan.
                    if (finalBoard is null && composition is not null && clip.Metadata?.MatchStartedAtUtc is { } start &&
                        await _clipRepo.GetClipByIdAsync(id, ct) is { DeletedAtUtc: null, Metadata: { } latest } &&
                        latest.MatchStartedAtUtc == start)
                    {
                        finalBoard = latest.TftFinalBoard;
                        if (scope.IncludeTraits && finalBoard is not null &&
                            composition.ReadBoardTraits(finalBoard, champions, traits, anchor) is { } derived)
                            result = result with { FinalTraits = derived, TraitOverflowCount = null };
                    }

                    result = composition is null ? HostTraitEvidence.RemoveLegacyEstimates(result)
                        : TftCompSources.WithCatalogRefresh(composition.Analyze(result, catalogs, traits, champions,
                            anchor, finalBoard), catalogs);
                    if (scope.IncludeTraits && composition is not null)
                        completeTitle = saved => TryApplyCompletedTftTitleAsync(clip, saved, composition, catalogs, traits, champions, finalBoard, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Debug.WriteLine(ex);
                LogTftReviewDiagnostic($"clip={id} AnalyzeAsync exception: {ex}");
                result = new("Failed", []);
            }
            ct.ThrowIfCancellationRequested();
            result = ProtectTftRescan(existingReview, result, scope);
            await _clipRepo.SaveTftAugmentReviewAsync(id, result, ct);
            _inProgressTftReviews.TryRemove(id, out _);
            if (completeTitle is not null && !result.RescanFailed) await completeTitle(result);
            PrewarmTftReview(result, result.State == "Ready" ? finalBoard : null);
            _nextTftReviewCheckUtc = DateTimeOffset.MinValue;
            TftAugmentReviewUpdated?.Invoke(id);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            if (activeClipId is not null)
            {
                _tftReviewProgress.TryRemove(activeClipId, out _);
                if (ct.IsCancellationRequested)
                {
                    TftAugmentReviewUpdated?.Invoke(activeClipId);
                }
            }
        }
    }

    private async Task TryApplyCompletedTftTitleAsync(ClipRecord clip, TftAugmentReview review,
        ITftPluginCompAnalysis composition, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions,
        TftFinalBoard? finalBoard, CancellationToken ct)
    {
        if (review.State != "Ready" || IsTftReviewPausedByActiveMatch || ct.IsCancellationRequested) return;
        try
        {
            var finalTraits = review.FinalTraits;
            // The board can be written between the first metadata read and the
            // review commit. Re-read after commit so either completion path sees it.
            if (finalBoard is null && clip.Metadata?.MatchStartedAtUtc is { } matchStart &&
                await _clipRepo.GetClipByIdAsync(clip.Id, ct) is { DeletedAtUtc: null, Metadata: { } fresh } &&
                matchStart == fresh.MatchStartedAtUtc && fresh.TftFinalBoard is { } lateBoard)
            {
                finalBoard = lateBoard;
                finalTraits = composition.ReadBoardTraits(lateBoard, champions, traits,
                    HostTraitEvidence.FinalBoardAnchor(clip)) ?? finalTraits;
            }
            if (finalBoard?.Units is not { Count: >= 2 }) return;
            var evidence = TftPostgameTitlePhase.VerifiedTraits(finalTraits);
            if (evidence.Length == 0) return;
            await MatchAndApplyTftTitleAsync(clip, composition, catalogs, traits, champions, finalBoard, evidence, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Debug.WriteLine($"Completed TFT title was skipped: {ex.Message}");
        }
    }

    private string TftTitleLanguage => _settings.TftCompTitleLanguage is "zh" or "en" ? _settings.TftCompTitleLanguage : "auto";

    private async Task MatchAndApplyTftTitleAsync(ClipRecord clip, ITftPluginCompAnalysis composition,
        IReadOnlyList<TftCompCatalogResult> catalogs, IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions, TftFinalBoard board, IReadOnlyList<TftFinalTrait> evidence,
        CancellationToken ct)
    {
        if (evidence.Count == 0 || clip.Metadata?.TftTitleManuallyEdited == true || IsTftReviewPausedByActiveMatch) return;
        var language = TftTitleLanguage;
        TftDetectedComp? comp;
        if (language == "auto")
        {
            comp = composition.MatchForAutoTitle(evidence, catalogs, traits, champions, board);
        }
        else
        {
            // Naming may consult both sources without changing the review's
            // visible sources or persisting an extra provider result.
            if (composition is not ITftPluginLocalizedTitles localized) return;
            var missing = TftCompSources.SelectedProviders("both").Where(provider => catalogs.All(c => c.Provider != provider));
            var extra = await Task.WhenAll(missing.Select(provider => _tftAugmentCatalog.LoadCompsAsync(provider, champions, ct)));
            if (language != TftTitleLanguage || ct.IsCancellationRequested || IsTftReviewPausedByActiveMatch) return;
            comp = localized.MatchForPreferredAutoTitle(evidence, [.. catalogs, .. extra], traits, champions, board, language);
        }
        await TryApplyTftAutoCompTitleAsync(clip, composition, comp, evidence, language, ct);
    }

    private async Task TryApplyTftAutoCompTitleAsync(ClipRecord clip, ITftPluginCompAnalysis composition,
        TftDetectedComp? comp, IReadOnlyList<TftFinalTrait> evidence, string language, CancellationToken ct)
    {
        try
        {
            if (comp is null) return;
            var freshClip = await _clipRepo.GetClipByIdAsync(clip.Id, ct);
            if (freshClip is null || freshClip.DeletedAtUtc.HasValue || freshClip.Metadata?.TftTitleManuallyEdited == true) return;

            var autoTitle = composition.TryBuildAutoTitle(freshClip, comp, evidence);
            if (string.IsNullOrWhiteSpace(autoTitle)) return;

            if (string.Equals(freshClip.Title, autoTitle, StringComparison.Ordinal) &&
                string.Equals(freshClip.Metadata?.TftAutoCompTitle, autoTitle, StringComparison.Ordinal))
            {
                return;
            }

            if (language != TftTitleLanguage || IsTftReviewPausedByActiveMatch ||
                !await _clipRepo.TryUpdateTftAutoTitleAsync(freshClip.Id, freshClip.Title,
                    freshClip.Metadata?.TftAutoCompTitle, autoTitle, ct)) return;
            var updated = await _clipRepo.GetClipByIdAsync(freshClip.Id, ct);
            if (updated is not null)
            {
                ClipUpdated?.Invoke(updated);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Debug.WriteLine($"Auto-rename TFT comp title failed: {ex.Message}");
        }
    }

    private void LogTftReviewDiagnostic(string message)
    {
        try
        {
            Directory.CreateDirectory(_paths.DataRoot);
            var logPath = Path.Combine(_paths.DataRoot, "tft-review-error.log");
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 64 * 1024)
            {
                File.Delete(logPath);
            }
            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    public void SaveWindowBounds(double width, double height, bool maximized)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height)) return;
        var clampedW = Math.Clamp(Math.Round(width), 600, 7680);
        var clampedH = Math.Clamp(Math.Round(height), 400, 4320);

        lock (_windowBoundsGate)
        {
            if (_settings.WindowWidth is { } prevW && Math.Abs(prevW - clampedW) < 1 &&
                _settings.WindowHeight is { } prevH && Math.Abs(prevH - clampedH) < 1 &&
                _settings.WindowMaximized == maximized)
            {
                return;
            }

            _settings.WindowWidth = clampedW;
            _settings.WindowHeight = clampedH;
            _settings.WindowMaximized = maximized;
            _settingsStore.Save(_settings);
        }
    }

    public void SaveMiniDashboardPosition(double leftPx, double topPx)
    {
        if (!double.IsFinite(leftPx) || !double.IsFinite(topPx)) return;
        var clampedL = Math.Clamp(Math.Round(leftPx), -32768, 32768);
        var clampedT = Math.Clamp(Math.Round(topPx), -32768, 32768);

        lock (_windowBoundsGate)
        {
            if (_settings.MiniDashboardLeft is { } prevL && Math.Abs(prevL - clampedL) < 1 &&
                _settings.MiniDashboardTop is { } prevT && Math.Abs(prevT - clampedT) < 1)
            {
                return;
            }

            _settings.MiniDashboardLeft = clampedL;
            _settings.MiniDashboardTop = clampedT;
            _settingsStore.Save(_settings);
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
            if (_tftPluginRefreshTask is not null)
            {
                try { await _tftPluginRefreshTask; } catch (OperationCanceledException) { }
            }
            if (_tftUpdateCheckTask is not null)
            {
                try { await _tftUpdateCheckTask; } catch (OperationCanceledException) { }
            }
            _tickCts.Dispose();
        }
        _gameDetector.GameStarted -= OnGameStarted;
        _gameDetector.GameExited -= OnGameExited;
        _lolIntegration.TftModeDetected -= OnTftModeDetected;
        await _gameDetector.DisposeAsync();
        await DeactivateTftPluginAsync();
        await StopTftLiveIntegrationAsync();
        _tftReviewCts?.Dispose();
        if (_activeIntegration is not null) DetachIntegration(_activeIntegration);
        await _lolIntegration.DisposeAsync();
        await _darktideIntegration.DisposeAsync();
        await _valorantIntegration.DisposeAsync();
        await _lorIntegration.DisposeAsync();
        await _apexIntegration.DisposeAsync();
        await _ow2Integration.DisposeAsync();
        await _cs2Integration.DisposeAsync();
        await _pubgIntegration.DisposeAsync();
        await _r6Integration.DisposeAsync();
        await _recorder.DisposeAsync();
        _tftPackageGate.Dispose();
        _opGate.Dispose();
    }
}
