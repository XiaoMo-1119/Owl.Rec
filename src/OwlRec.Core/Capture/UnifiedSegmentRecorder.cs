using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Capture;

public sealed class UnifiedSegmentRecorder : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly MonitorLocator _monitorLocator;
    private readonly RingBufferManager _ringBuffer = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private string _ffmpegPath = string.Empty;
    private string _ffprobePath = string.Empty;
    private AppSettings? _settings;
    private string _activeEncoder = "libx264";
    private string _sessionBufferDir = string.Empty;

    private Process? _ffmpegProcess;
    private WasapiAudioPipeMixer? _audioMixer;
    private readonly HashSet<long> _registeredSegmentIndices = [];
    private long _nextSegmentIndex;
    private WgcWindowCapture? _wgcCapture;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;

    private readonly List<TimelineEvent> _sessionEvents = [];
    private readonly object _eventsGate = new();
    private RingBufferManager.PinHandle? _fullMatchPin;
    private DateTimeOffset? _fullMatchStartUtc;
    private DateTimeOffset? _sessionStartUtc;
    private string _currentGameId = "generic";
    private string _currentGameName = "通用遊戲";
    private RecordingMode _currentMode = RecordingMode.ReplayBufferAndHighlights;
    private bool _isManualCapture;
    private string _sessionId = string.Empty;
    private IReadOnlyList<string>? _lastReplaySegments;
    private bool _disposed;

    public bool IsRunning => _ffmpegProcess is { HasExited: false };
    internal bool IsWindowCapture => _wgcCapture is not null;
    internal const string WindowUnavailable = "WGC_WINDOW_UNAVAILABLE";
    internal const string WindowCaptureFailed = "WGC_CAPTURE_FAILED";
    internal const string WindowBorderlessUnavailable = WgcWindowCapture.BorderlessUnavailable;
    public string ActiveEncoder => _activeEncoder;
    public RecordingMode CurrentMode => _currentMode;
    public string CurrentSessionId => _sessionId;
    public DateTimeOffset? MatchStartUtc => _fullMatchStartUtc;
    public DateTimeOffset? SessionStartUtc => _sessionStartUtc;
    internal sealed record MatchClock(string GameId, DateTimeOffset StartUtc, double? DurationSeconds = null);
    internal MatchClock? GameMatchClock { get; set; }
    internal (int PreRoll, int PostRoll) MinimumHighlightRoll { get; set; }
    public double CurrentBufferedSeconds => IsRunning ? _ringBuffer.GetCurrentBufferedSeconds(DateTimeOffset.UtcNow) : 0;

    public void UpdateLiveSettings(AppSettings settings)
    {
        _settings = settings;
        _audioMixer?.ApplySystemAudioSettings(settings.Audio);
        _audioMixer?.ApplyMicrophoneSettings(settings.Audio);
    }

    public event Action<string>? RecorderError;
    public event Action? AudioIsolationUnavailable;
    public event Action? MicrophoneUnavailable;

    public UnifiedSegmentRecorder(AppPaths paths, MonitorLocator monitorLocator)
    {
        _paths = paths;
        _monitorLocator = monitorLocator;
    }

    public async Task StartAsync(
        string ffmpegPath,
        string ffprobePath,
        AppSettings settings,
        IReadOnlyList<string> availableEncoders,
        string gameId,
        string gameName,
        RecordingMode mode,
        IntPtr targetWindowHandle,
        CancellationToken ct = default,
        int? targetProcessId = null,
        bool isManualCapture = false)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            await StopInternalAsync();

            MinimumHighlightRoll = default;
            _ffmpegPath = ffmpegPath;
            _ffprobePath = ffprobePath;
            _settings = settings;
            _currentGameId = gameId;
            _currentGameName = gameName;
            _currentMode = mode;
            _isManualCapture = isManualCapture;
            _sessionId = Guid.NewGuid().ToString("N");
            _lastReplaySegments = null;
            _activeEncoder = EncoderProber.ResolveEncoder(settings.EncoderPreference, settings.VideoCodec, availableEncoders);

            lock (_registeredSegmentIndices)
            {
                _registeredSegmentIndices.Clear();
                _nextSegmentIndex = 0;
            }
            _sessionBufferDir = Path.Combine(_paths.BufferRootDir, $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..24]);
            Directory.CreateDirectory(_sessionBufferDir);

            lock (_eventsGate)
            {
                _sessionEvents.Clear();
            }

            if (mode is RecordingMode.FullMatch or RecordingMode.FullGame)
            {
                _fullMatchStartUtc = DateTimeOffset.UtcNow;
                _fullMatchPin = _ringBuffer.PinFrom(_fullMatchStartUtc.Value);
                _sessionStartUtc = _fullMatchStartUtc;
            }
            else
            {
                _fullMatchStartUtc = null;
                _fullMatchPin = null;
                _sessionStartUtc = DateTimeOffset.UtcNow;
            }

            if (settings.CaptureSource == CaptureSourceMode.GameWindowWgc)
            {
                if (!await TryLaunchPipelineAsync(settings, targetWindowHandle, targetProcessId, false, false, ct))
                    throw new InvalidOperationException(WindowCaptureFailed);
                return;
            }

            var canTryZeroCopy = settings.Resolution != VideoResolutionPreset.P720 &&
                                 (_activeEncoder is "h264_nvenc" or "h264_amf" or "hevc_nvenc" or "hevc_amf");

            var started = false;
            if (canTryZeroCopy)
            {
                started = await TryLaunchPipelineAsync(settings, targetWindowHandle, targetProcessId, useZeroCopyGpu: true, useGdigrabFallback: false, ct);
            }
            if (!started)
            {
                started = await TryLaunchPipelineAsync(settings, targetWindowHandle, targetProcessId, useZeroCopyGpu: false, useGdigrabFallback: false, ct);
            }
            if (!started)
            {
                // Fallback automatically to gdigrab if ddagrab fails in the current environment.
                started = await TryLaunchPipelineAsync(settings, targetWindowHandle, targetProcessId, useZeroCopyGpu: false, useGdigrabFallback: true, ct);
            }

            if (!started)
            {
                throw new InvalidOperationException("無法啟動錄影管線（DXGI 與 GDI 皆啟動失敗）。");
            }
        }
        catch
        {
            await StopInternalAsync();
            throw;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task<bool> TryLaunchPipelineAsync(
        AppSettings settings,
        IntPtr targetWindowHandle,
        int? targetProcessId,
        bool useZeroCopyGpu,
        bool useGdigrabFallback,
        CancellationToken ct)
    {
        var resolvedPid = targetProcessId;
        var useWgc = settings.CaptureSource == CaptureSourceMode.GameWindowWgc;
        if (!useWgc && resolvedPid is not > 0 && targetWindowHandle != IntPtr.Zero)
        {
            GetWindowThreadProcessId(targetWindowHandle, out var pid);
            if (pid > 0) resolvedPid = (int)pid;
        }

        if (useWgc)
        {
            var resolvedHwnd = WgcWindowCapture.ResolveBestWindowHandle(resolvedPid, targetWindowHandle);
            for (var attempt = 0; attempt < 4 && resolvedHwnd == IntPtr.Zero && resolvedPid is > 0; attempt++)
            {
                await Task.Delay(1000, ct);
                resolvedHwnd = WgcWindowCapture.ResolveBestWindowHandle(resolvedPid, targetWindowHandle);
            }

            if (resolvedHwnd == IntPtr.Zero || resolvedPid is not > 0)
            {
                WriteDiagnosticLog($"Could not resolve the game window (PID={resolvedPid}, HWND=0x{targetWindowHandle:X}).");
                throw new InvalidOperationException(WindowUnavailable);
            }
            targetWindowHandle = resolvedHwnd;
            (_wgcCapture, var wgcError) = await WgcWindowCapture.TryStartAsync(
                resolvedHwnd, resolvedPid.Value, settings.Fps, WriteDiagnosticLog, ct);
            if (_wgcCapture is null)
            {
                if (wgcError == WindowBorderlessUnavailable)
                    throw new InvalidOperationException(WindowBorderlessUnavailable);
                WriteDiagnosticLog($"WGC window capture failed: {wgcError}");
                throw new InvalidOperationException(WindowCaptureFailed);
            }
            _wgcCapture.CaptureStopped += msg => RecorderError?.Invoke(msg);
        }

        _audioMixer = new WasapiAudioPipeMixer(WriteDiagnosticLog,
            () => AudioIsolationUnavailable?.Invoke(), () => MicrophoneUnavailable?.Invoke());
        Func<long>? windowClock = useWgc && _wgcCapture is { } window ? window.GetOutputElapsedMilliseconds : null;
        _audioMixer.Start(settings.Audio, resolvedPid, windowClock);

        var monitorIndex = settings.CaptureSource == CaptureSourceMode.SpecificMonitorDxgi
            ? settings.MonitorIndex
            : _monitorLocator.ResolveMonitorIndexForWindow(targetWindowHandle, settings.MonitorIndex);

        var monitors = _monitorLocator.EnumerateMonitors();
        if (monitorIndex < 0 || monitorIndex >= monitors.Count)
        {
            monitorIndex = 0;
        }

        var monitor = monitors.Count > monitorIndex ? monitors[monitorIndex] : new MonitorInfo(0, "Default", 1920, 1080, true);
        var input = _wgcCapture is { } capture
            ? new WindowInput(capture.Width, capture.Height, capture.Fps, capture.PipePath) : null;
        if (input != null) monitor = monitor with { Width = input.Width, Height = input.Height };
        var (targetW, targetH) = ResolveTargetDimensions(settings.Resolution, monitor);
        if (settings.Resolution == VideoResolutionPreset.P2160 &&
            (targetW != monitor.Width || targetH != monitor.Height))
        {
            useZeroCopyGpu = false;
        }

        var args = BuildFfmpegArguments(
            settings,
            _activeEncoder,
            monitorIndex,
            targetW,
            targetH,
            input,
            useZeroCopyGpu,
            useGdigrabFallback,
            _audioMixer.SystemPipePath,
            _audioMixer.MicPipePath,
            _sessionBufferDir);

        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = args,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        _ffmpegProcess = Process.Start(psi);
        if (_ffmpegProcess is null)
        {
            await CleanupPartialPipelineAsync();
            return false;
        }

        var stderrLines = new List<string>();
        var stderr = _ffmpegProcess.StandardError;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await stderr.ReadLineAsync() is { } line)
                {
                    lock (stderrLines)
                    {
                        if (stderrLines.Count > 40) stderrLines.RemoveAt(0);
                        stderrLines.Add(line);
                    }
                }
            }
            catch { }
        }, CancellationToken.None);

        var exit = _ffmpegProcess.WaitForExitAsync(ct);
        if (useWgc)
        {
            // A live FFmpeg process can still be waiting on one of its input pipes.
            var startup = Stopwatch.StartNew();
            var startupTimeout = _wgcCapture is { Width: >= 2560 }
                ? TimeSpan.FromSeconds(12)
                : TimeSpan.FromSeconds(8);
            var hasVideo = false;
            while (!exit.IsCompleted && startup.Elapsed < startupTimeout)
            {
                hasVideo = Directory.EnumerateFiles(_sessionBufferDir, "seg_*.ts")
                    .Any(path => new FileInfo(path).Length > 0);
                if (hasVideo) break;
                await Task.WhenAny(exit, Task.Delay(150, ct));
                ct.ThrowIfCancellationRequested();
            }
            if (!exit.IsCompleted && !hasVideo)
            {
                WriteDiagnosticLog("WGC FFmpeg started but did not write any video segments within 8 seconds.");
                await CleanupPartialPipelineAsync();
                return false;
            }
        }
        else
        {
            // Check for immediate driver or filter errors on display capture.
            await Task.WhenAny(exit, Task.Delay(1200, ct));
        }
        ct.ThrowIfCancellationRequested();
        if (_ffmpegProcess.HasExited)
        {
            string reason;
            lock (stderrLines) { reason = string.Join(" | ", stderrLines.TakeLast(6)); }
            WriteDiagnosticLog($"Pipeline failed (zeroCopy={useZeroCopyGpu}, gdi={useGdigrabFallback}, exit={_ffmpegProcess.ExitCode}): {args}\n{reason}");

            if (!useGdigrabFallback)
            {
                await CleanupPartialPipelineAsync();
                return false;
            }

            RecorderError?.Invoke(string.IsNullOrWhiteSpace(reason) ? "FFmpeg 錄影進程啟動失敗" : $"錄影進程異常結束：{reason}");
            await CleanupPartialPipelineAsync();
            return false;
        }

        _monitorCts = new CancellationTokenSource();
        _monitorTask = Task.Run(() => MonitorSegmentsLoopAsync(_monitorCts.Token, stderrLines), CancellationToken.None);
        return true;
    }

    public void RecordTimelineEvent(
        TimelineEventType eventType,
        string label,
        DateTimeOffset timestampUtc,
        double? gameTimeSeconds = null) => RecordTimelineEvent(eventType, label, timestampUtc, gameTimeSeconds, null);

    internal void RecordTimelineEvent(
        TimelineEventType eventType,
        string label,
        DateTimeOffset timestampUtc,
        double? gameTimeSeconds,
        TftOwnedUpgradeObservation? tftOwnedUpgrade)
    {
        lock (_eventsGate)
        {
            _sessionEvents.Add(new TimelineEvent(
                Guid.NewGuid().ToString("N"),
                string.Empty,
                eventType,
                label,
                0,
                timestampUtc,
                gameTimeSeconds) { TftOwnedUpgrade = tftOwnedUpgrade });
        }
    }

    public async Task<ClipRecord?> SaveRangeAsync(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        ClipType clipType,
        string title,
        string gameId,
        string gameName,
        ClipMetadata? metadata = null,
        IReadOnlyList<TimelineEvent>? explicitEvents = null,
        CancellationToken ct = default)
    {
        if (_settings is null || string.IsNullOrEmpty(_ffmpegPath))
        {
            return null;
        }

        using var pin = _ringBuffer.PinRange(startUtc, endUtc);

        // Wait briefly for the segment covering endUtc to finish writing & close.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3.0);
        while (DateTimeOffset.UtcNow < deadline && IsRunning)
        {
            RegisterNewSegments();
            if (_ringBuffer.IsEndCoveredByFinalizedSegment(endUtc))
            {
                break;
            }
            await Task.Delay(200, ct);
        }

        var (files, firstSegStart) = _ringBuffer.GetSegmentsForRange(startUtc, endUtc, includeNonFinalized: !IsRunning);
        if (files.Count == 0 || firstSegStart is null)
        {
            return null;
        }
        if (clipType == ClipType.ManualReplay && _lastReplaySegments is not null &&
            files.SequenceEqual(_lastReplaySegments, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        Directory.CreateDirectory(_settings.OutputDirectory);
        var gameSubDir = Path.Combine(_settings.OutputDirectory, SanitizeFileName(gameName));
        Directory.CreateDirectory(gameSubDir);

        var clipId = Guid.NewGuid().ToString("N");
        var fileStamp = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var mp4Path = Path.Combine(gameSubDir, $"{SanitizeFileName(gameId)}_{fileStamp}_{clipId[..6]}.mp4");
        var thumbPath = Path.Combine(_paths.ThumbnailsDir, $"{clipId}.jpg");

        var exporter = new ClipExporter(_ffmpegPath, _ffprobePath);
        await exporter.ConcatSegmentsToMp4Async(files, mp4Path, ct, EncoderProber.IsHevcEncoder(_activeEncoder));

        var probedDuration = await exporter.ProbeDurationSecondsAsync(mp4Path, ct);
        var actualStart = firstSegStart.Value;
        var duration = probedDuration > 0 ? probedDuration : Math.Max(1, (endUtc - actualStart).TotalSeconds);
        var actualEnd = actualStart.AddSeconds(duration);

        List<TimelineEvent> eventsToAttach;
        lock (_eventsGate)
        {
            eventsToAttach = IncludeTftPassiveMarkers(explicitEvents, _sessionEvents, gameId, startUtc, endUtc, actualStart, duration)
                .Where(e => e.TimestampUtc >= actualStart && e.TimestampUtc <= actualEnd)
                .Select(e => e with
                {
                    ClipId = clipId,
                    OffsetSeconds = Math.Max(0, (e.TimestampUtc - actualStart).TotalSeconds)
                })
                .OrderBy(e => e.OffsetSeconds)
                .ToList();
        }

        var thumbnailAnchor = eventsToAttach.FirstOrDefault(e => !TftReplayAnnotations.IsPassive(e.EventType));
        var thumbSeek = thumbnailAnchor is not null
            ? Math.Max(0.5, thumbnailAnchor.OffsetSeconds)
            : Math.Max(0.5, probedDuration * 0.25);

        await exporter.GenerateThumbnailAsync(mp4Path, thumbPath, thumbSeek, ct);

        var fileInfo = new FileInfo(mp4Path);
        var audioTrackCount = await exporter.CountAudioStreamsAsync(mp4Path, ct);

        metadata = metadata?.Copy() ?? new ClipMetadata();
        metadata.RecordedAtUtc = actualStart;
        if (clipType == ClipType.FullMatch)
            metadata.RecordingMode = _isManualCapture ? RecordingMode.ManualOnly : _currentMode;
        if ((_currentMode != RecordingMode.FullGame || gameId.Equals("lol", StringComparison.OrdinalIgnoreCase)) &&
            GameMatchClock is { } clock &&
            string.Equals(gameId, clock.GameId, StringComparison.OrdinalIgnoreCase))
        {
            var gameStart = (actualStart - clock.StartUtc).TotalSeconds;
            if (gameStart + duration > 0 && (clock.DurationSeconds is not double matchEnd || gameStart < matchEnd))
            {
                metadata.RecordingStartGameSeconds = gameStart;
                metadata.MatchStartedAtUtc = clock.StartUtc;
                metadata.MatchDurationSeconds ??= clock.DurationSeconds;
            }
        }
        metadata.AudioTrackCount = audioTrackCount;
        metadata.EncoderUsed = _activeEncoder;
        metadata.Resolution = _settings.Resolution.ToString();
        metadata.Fps = _settings.Fps;

        if (clipType == ClipType.ManualReplay) _lastReplaySegments = files;

        return new ClipRecord
        {
            Id = clipId,
            GameId = gameId,
            GameName = gameName,
            Title = title,
            FilePath = mp4Path,
            ThumbnailPath = File.Exists(thumbPath) ? thumbPath : string.Empty,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = duration,
            FileSizeBytes = fileInfo.Exists ? fileInfo.Length : 0,
            ClipType = clipType,
            IsFavorite = false,
            Metadata = metadata,
            Events = eventsToAttach
        };
    }

    public async Task<(DateTimeOffset StartUtc, double DurationSeconds, List<TimelineEvent> Events)?> ExportRangePartAsync(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        string partOutputPath,
        IReadOnlyList<TimelineEvent>? explicitEvents = null,
        CancellationToken ct = default)
    {
        if (_settings is null || string.IsNullOrEmpty(_ffmpegPath))
        {
            return null;
        }

        using var pin = _ringBuffer.PinRange(startUtc, endUtc);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3.0);
        while (DateTimeOffset.UtcNow < deadline && IsRunning)
        {
            RegisterNewSegments();
            if (_ringBuffer.IsEndCoveredByFinalizedSegment(endUtc))
            {
                break;
            }
            await Task.Delay(200, ct);
        }

        var (files, firstSegStart) = _ringBuffer.GetSegmentsForRange(startUtc, endUtc, includeNonFinalized: !IsRunning);
        if (files.Count == 0 || firstSegStart is null)
        {
            return null;
        }

        var exporter = new ClipExporter(_ffmpegPath, _ffprobePath);
        await exporter.ConcatSegmentsToMp4Async(files, partOutputPath, ct, EncoderProber.IsHevcEncoder(_activeEncoder), fastStart: false);

        var probedDuration = await exporter.ProbeDurationSecondsAsync(partOutputPath, ct);
        var actualStart = firstSegStart.Value;
        var duration = probedDuration > 0 ? probedDuration : Math.Max(1, (endUtc - actualStart).TotalSeconds);

        List<TimelineEvent> events;
        lock (_eventsGate)
        {
            var recorded = IncludeTftPassiveMarkers(explicitEvents, _sessionEvents, _currentGameId, startUtc, endUtc, actualStart, duration);
            events = recorded
                .Where(e => explicitEvents is not null || e.TimestampUtc >= actualStart && e.TimestampUtc <= endUtc.AddSeconds(2))
                .Select(e => e with { OffsetSeconds = Math.Clamp((e.TimestampUtc - actualStart).TotalSeconds, 0, duration) })
                .OrderBy(e => e.OffsetSeconds)
                .ToList();
        }

        return (actualStart, duration, events);
    }

    // Explicit highlight windows keep their existing trigger events. Add passive
    // TFT annotations only when the result is inside the requested AND encoded
    // range; never clamp an out-of-range result onto a chapter boundary.
    private static IEnumerable<TimelineEvent> IncludeTftPassiveMarkers(IReadOnlyList<TimelineEvent>? explicitEvents,
        List<TimelineEvent> sessionEvents, string? gameId, DateTimeOffset requestedStart, DateTimeOffset requestedEnd,
        DateTimeOffset actualStart, double duration)
    {
        var first = requestedStart > actualStart ? requestedStart : actualStart;
        var actualEnd = actualStart.AddSeconds(duration);
        var last = requestedEnd < actualEnd ? requestedEnd : actualEnd;
        if (explicitEvents is not null)
        {
            foreach (var ev in explicitEvents)
                if (!TftReplayAnnotations.IsPassive(ev.EventType))
                    yield return ev;
            if (gameId != "tft") yield break;
        }
        foreach (var ev in sessionEvents)
        {
            if (TftReplayAnnotations.IsPassive(ev.EventType))
            {
                if (gameId == "tft" && ev.TimestampUtc >= first && ev.TimestampUtc < last)
                    yield return ev;
            }
            else if (explicitEvents is null) yield return ev;
        }
    }

    internal IDisposable PinBufferFrom(DateTimeOffset startUtc) => _ringBuffer.PinFrom(startUtc);

    internal bool HasGameBuffer(string gameId) => !string.IsNullOrEmpty(_sessionBufferDir) &&
        string.Equals(_currentGameId, gameId, StringComparison.OrdinalIgnoreCase);

    internal async Task<bool> BeginBufferedMatchAsync(string gameId, DateTimeOffset startUtc)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (!IsRunning || _currentMode != RecordingMode.ReplayBufferAndHighlights ||
                !string.Equals(_currentGameId, gameId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _fullMatchPin = _ringBuffer.PinFrom(startUtc);
            _fullMatchStartUtc = startUtc;
            _currentMode = RecordingMode.FullMatch;
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal async Task<bool> AbandonBufferedAutomaticMatchAsync(string gameId)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_isManualCapture || _currentMode != RecordingMode.FullMatch || !_fullMatchStartUtc.HasValue ||
                !string.Equals(_currentGameId, gameId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _fullMatchPin?.Dispose();
            _fullMatchPin = null;
            _fullMatchStartUtc = null;
            _currentMode = RecordingMode.ReplayBufferAndHighlights;
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal async Task<bool> BeginBufferedManualRecordingAsync(DateTimeOffset startUtc)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (!IsRunning || _currentMode is not (RecordingMode.ReplayBufferAndHighlights or RecordingMode.ManualOnly))
            {
                return false;
            }

            _fullMatchPin = _ringBuffer.PinFrom(startUtc);
            _fullMatchStartUtc = startUtc;
            _currentMode = RecordingMode.FullMatch;
            _isManualCapture = true;
            return true;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<ClipRecord?> StopAndFinalizeMatchAsync(
        string? overrideTitle = null,
        ClipMetadata? matchMetadata = null,
        CancellationToken ct = default) =>
        await FinalizeMatchAsync(overrideTitle, matchMetadata, null, keepBufferRunning: false, ct);

    internal async Task StopAndDiscardAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            await StopInternalAsync();
            _currentMode = RecordingMode.ReplayBufferAndHighlights;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    internal async Task<ClipRecord?> FinalizeMatchAsync(
        string? overrideTitle, ClipMetadata? matchMetadata, DateTimeOffset? matchEndUtc,
        bool keepBufferRunning, CancellationToken ct = default,
        RecordingMode restoreMode = RecordingMode.ReplayBufferAndHighlights)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            var wasFullMatch = _currentMode is RecordingMode.FullMatch or RecordingMode.FullGame && _fullMatchStartUtc.HasValue;
            var matchStart = _fullMatchStartUtc ?? DateTimeOffset.UtcNow;
            var gameId = _currentGameId;
            var gameName = _currentGameName;

            keepBufferRunning &= IsRunning;
            if (!keepBufferRunning) await StopFfmpegGracefullyAsync();

            ClipRecord? savedMatch = null;
            if (wasFullMatch && _settings is not null)
            {
                var endUtc = matchEndUtc ?? DateTimeOffset.UtcNow;
                var title = string.IsNullOrWhiteSpace(overrideTitle)
                    ? $"{gameName} 完整對局 {DateTimeOffset.Now:MM/dd HH:mm}"
                    : overrideTitle;

                savedMatch = await SaveRangeAsync(
                    matchStart,
                    endUtc,
                    ClipType.FullMatch,
                    title,
                    gameId,
                    gameName,
                    matchMetadata,
                    explicitEvents: null,
                    ct);
            }

            return savedMatch;
        }
        finally
        {
            _fullMatchPin?.Dispose();
            _fullMatchPin = null;
            _fullMatchStartUtc = null;
            _currentMode = restoreMode;
            _isManualCapture = false;
            try
            {
                if (!keepBufferRunning) await CleanupBufferFilesAsync();
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }
    }

    private async Task StopInternalAsync()
    {
        await StopFfmpegGracefullyAsync();
        _fullMatchPin?.Dispose();
        _fullMatchPin = null;
        _fullMatchStartUtc = null;
        _sessionStartUtc = null;
        await CleanupBufferFilesAsync();
    }

    private async Task StopFfmpegGracefullyAsync()
    {
        if (_monitorCts is not null)
        {
            _monitorCts.Cancel();
            if (_monitorTask is not null)
            {
                try { await _monitorTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
            _monitorCts.Dispose();
            _monitorCts = null;
            _monitorTask = null;
        }

        if (_ffmpegProcess is { HasExited: false })
        {
            try
            {
                await _ffmpegProcess.StandardInput.WriteAsync("q");
                await _ffmpegProcess.StandardInput.FlushAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _ffmpegProcess.WaitForExitAsync(cts.Token);
            }
            catch
            {
                try
                {
                    _ffmpegProcess.Kill(entireProcessTree: true);
                    await _ffmpegProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch { }
            }
        }

        _ffmpegProcess?.Dispose();
        _ffmpegProcess = null;

        if (_wgcCapture is not null)
        {
            await _wgcCapture.DisposeAsync();
            _wgcCapture = null;
        }

        if (_audioMixer is not null)
        {
            await _audioMixer.DisposeAsync();
            _audioMixer = null;
        }

        RegisterNewSegments(fullScan: true);
        _ringBuffer.FinalizeAll(DateTimeOffset.UtcNow);
    }

    private async Task CleanupPartialPipelineAsync()
    {
        _sessionStartUtc = null;
        try { _ffmpegProcess?.Kill(entireProcessTree: true); } catch { }
        _ffmpegProcess?.Dispose();
        _ffmpegProcess = null;

        if (_wgcCapture is not null)
        {
            await _wgcCapture.DisposeAsync();
            _wgcCapture = null;
        }

        if (_audioMixer is not null)
        {
            await _audioMixer.DisposeAsync();
            _audioMixer = null;
        }
    }

    private Task CleanupBufferFilesAsync()
    {
        lock (_registeredSegmentIndices)
        {
            _registeredSegmentIndices.Clear();
            _nextSegmentIndex = 0;
        }
        _ringBuffer.ClearAll(deleteFiles: true);
        if (!string.IsNullOrEmpty(_sessionBufferDir) && Directory.Exists(_sessionBufferDir))
        {
            try { Directory.Delete(_sessionBufferDir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    }

    private async Task MonitorSegmentsLoopAsync(CancellationToken ct, List<string> stderrLines)
    {
        var retentionFloorSeconds = 60;

        while (!ct.IsCancellationRequested)
        {
            var profile = _settings?.GameProfiles.FirstOrDefault(p =>
                string.Equals(p.GameId, _currentGameId, StringComparison.OrdinalIgnoreCase));
            var roll = MinimumHighlightRoll;
            var maxPreRoll = Math.Max(roll.PreRoll, Math.Max(_settings?.ReplayBufferSeconds ?? 30, profile?.PreRollSeconds ?? 30));
            var maxPostRoll = Math.Max(roll.PostRoll,
                Math.Max(_settings?.ReplayPostSeconds ?? 5, profile?.PostRollSeconds ?? 8));
            var computedRetentionSeconds = Math.Max(maxPreRoll + maxPostRoll + 25, 60);
            if (computedRetentionSeconds > retentionFloorSeconds)
            {
                retentionFloorSeconds = computedRetentionSeconds;
            }
            var retention = TimeSpan.FromSeconds(retentionFloorSeconds);
            try
            {
                RegisterNewSegments();
                if (_ffmpegProcess is { HasExited: true } && !ct.IsCancellationRequested)
                {
                    string reason;
                    lock (stderrLines) { reason = string.Join(" | ", stderrLines.TakeLast(5)); }
                    WriteDiagnosticLog($"FFmpeg exited unexpectedly (exit={_ffmpegProcess.ExitCode}): {reason}");
                    RecorderError?.Invoke(string.IsNullOrWhiteSpace(reason) ? "FFmpeg 錄影進程意外中止" : $"錄影進程意外中止：{reason}");
                    break;
                }

                if (_currentMode is not (RecordingMode.FullMatch or RecordingMode.FullGame))
                {
                    _ringBuffer.PruneExpiredSegments(DateTimeOffset.UtcNow, retention);
                }

                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(500, ct);
            }
        }
    }

    private void RegisterNewSegments(bool fullScan = false)
    {
        lock (_registeredSegmentIndices)
        {
            if (!Directory.Exists(_sessionBufferDir)) return;

            if (!fullScan && _registeredSegmentIndices.Count > 0)
            {
                while (true)
                {
                    var candidate = Path.Combine(_sessionBufferDir, $"seg_{_nextSegmentIndex:D8}.ts");
                    if (!File.Exists(candidate)) break;

                    if (!_registeredSegmentIndices.Contains(_nextSegmentIndex))
                    {
                        var created = File.GetCreationTimeUtc(candidate);
                        var startUtc = created > DateTime.MinValue ? new DateTimeOffset(created, TimeSpan.Zero) : DateTimeOffset.UtcNow;
                        _ringBuffer.RegisterActiveSegment(_nextSegmentIndex, candidate, startUtc);
                        _registeredSegmentIndices.Add(_nextSegmentIndex);
                    }
                    _nextSegmentIndex++;
                }
                return;
            }

            var files = Directory.GetFiles(_sessionBufferDir, "seg_*.ts");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (!long.TryParse(name.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                    continue;

                _nextSegmentIndex = Math.Max(_nextSegmentIndex, index + 1);
                if (_registeredSegmentIndices.Contains(index)) continue;

                var created = File.GetCreationTimeUtc(file);
                var startUtc = created > DateTime.MinValue ? new DateTimeOffset(created, TimeSpan.Zero) : DateTimeOffset.UtcNow;
                _ringBuffer.RegisterActiveSegment(index, file, startUtc);
                _registeredSegmentIndices.Add(index);
            }
        }
    }

    internal static (int Width, int Height) ResolveTargetDimensions(VideoResolutionPreset preset, MonitorInfo mon)
    {
        var srcW = Math.Max(640, mon.Width);
        var srcH = Math.Max(360, mon.Height);

        var targetH = preset switch
        {
            VideoResolutionPreset.P720 => 720,
            VideoResolutionPreset.P1080 => 1080,
            VideoResolutionPreset.P1440 => 1440,
            VideoResolutionPreset.P2160 => 2160,
            _ => srcH
        };

        if (targetH >= srcH || preset == VideoResolutionPreset.Native)
        {
            return (srcW & ~1, srcH & ~1);
        }

        var scaledW = (int)Math.Round(srcW * (targetH / (double)srcH));
        return (Math.Max(2, scaledW & ~1), Math.Max(2, targetH & ~1));
    }

    internal sealed record WindowInput(int Width, int Height, int Fps, string PipePath);

    internal static string BuildFfmpegArguments(
        AppSettings settings,
        string encoder,
        int monitorIndex,
        int targetW,
        int targetH,
        WindowInput? wgc,
        bool useZeroCopyGpu,
        bool useGdigrabFallback,
        string? sysPipe,
        string? micPipe,
        string bufferDir)
    {
        var fps = settings.Fps;
        var gop = fps * 2;
        var bitrate = settings.VideoBitrateKbps;

        var args = new List<string> { "-y", "-hide_banner", "-loglevel warning" };

        // Video input (FFmpeg 9.1 rejects -thread_queue_size on lavfi/non-demuxer inputs; do not pass it as an input option)
        string? videoFilter;
        if (settings.CaptureSource == CaptureSourceMode.GameWindowWgc)
        {
            if (wgc is null) throw new InvalidOperationException(WindowUnavailable);
            // WgcVideoPipe timestamps BGRA on the same monotonic clock as PCM. Preserve
            // gaps through input, then convert to the requested CFR at the encoder.
            args.Add($"-f matroska -probesize 32 -analyzeduration 0 -i \"{wgc.PipePath}\"");
            videoFilter = wgc.Width != targetW || wgc.Height != targetH
                ? $"scale={targetW}:{targetH}:flags=fast_bilinear,format=nv12"
                : "format=nv12";
        }
        else if (useGdigrabFallback)
        {
            args.Add($"-f gdigrab -framerate {fps} -draw_mouse 1 -i desktop");
            videoFilter = $"scale={targetW}:{targetH}:flags=fast_bilinear,format=nv12";
        }
        else
        {
            args.Add($"-f lavfi -i \"ddagrab=output_idx={monitorIndex}:framerate={fps}:draw_mouse=1:dup_frames=1\"");
            // Zero-copy GPU path: feed ddagrab's D3D11 textures straight to h264_nvenc/h264_amf with NO video filter!
            videoFilter = useZeroCopyGpu
                ? null
                : $"hwdownload,format=bgra,scale={targetW}:{targetH}:flags=fast_bilinear,format=nv12";
        }

        // Audio inputs
        var audioInputs = new List<(int Index, string Title)>();
        var nextInputIdx = 1;
        if (!string.IsNullOrEmpty(sysPipe))
        {
            args.Add($"-probesize 32 -analyzeduration 0 -f s16le -ar {WasapiAudioPipeMixer.SampleRate} -ac {WasapiAudioPipeMixer.Channels} -i \"{sysPipe}\"");
            audioInputs.Add((nextInputIdx++, "遊戲音訊"));
        }
        if (!string.IsNullOrEmpty(micPipe))
        {
            args.Add($"-probesize 32 -analyzeduration 0 -f s16le -ar {WasapiAudioPipeMixer.SampleRate} -ac {WasapiAudioPipeMixer.Channels} -i \"{micPipe}\"");
            audioInputs.Add((nextInputIdx++, "麥克風"));
        }

        // Filter & stream mapping
        if (videoFilter is null)
        {
            // Direct GPU zero-copy: zero video filters!
            if (audioInputs.Count == 2 && settings.Audio.TrackMode == AudioTrackMode.SingleMixed)
            {
                args.Add("-filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:normalize=0[aout]\"");
                args.Add("-map 0:v -map \"[aout]\"");
            }
            else if (audioInputs.Count == 2 && settings.Audio.TrackMode == AudioTrackMode.DualTrack)
            {
                args.Add("-map 0:v -map 1:a -map 2:a");
                args.Add("-metadata:s:a:0 title=\"GameAudio\" -metadata:s:a:1 title=\"Microphone\"");
            }
            else if (audioInputs.Count == 1)
            {
                args.Add("-map 0:v -map 1:a");
            }
            else
            {
                args.Add("-map 0:v");
            }
        }
        else if (audioInputs.Count == 2 && settings.Audio.TrackMode == AudioTrackMode.SingleMixed)
        {
            args.Add($"-filter_complex \"[0:v]{videoFilter}[vout];[1:a][2:a]amix=inputs=2:duration=longest:normalize=0[aout]\"");
            args.Add("-map \"[vout]\" -map \"[aout]\"");
        }
        else if (audioInputs.Count == 2 && settings.Audio.TrackMode == AudioTrackMode.DualTrack)
        {
            args.Add($"-vf \"{videoFilter}\"");
            args.Add("-map 0:v -map 1:a -map 2:a");
            args.Add("-metadata:s:a:0 title=\"GameAudio\" -metadata:s:a:1 title=\"Microphone\"");
        }
        else if (audioInputs.Count == 1)
        {
            args.Add($"-vf \"{videoFilter}\"");
            args.Add("-map 0:v -map 1:a");
        }
        else
        {
            args.Add($"-vf \"{videoFilter}\"");
            args.Add("-map 0:v");
        }

        // Video encoder parameters tuned for real-time smooth 60fps CFR capture
        var isHardwareEncoder = encoder is "h264_nvenc" or "hevc_nvenc" or "h264_amf" or "hevc_amf" or "h264_qsv" or "hevc_qsv";
        if (isHardwareEncoder && videoFilter is not null)
        {
            // Prevent CPU swscale/format conversion from spawning all cores during gameplay when using a GPU encoder.
            args.Add("-filter_threads 2 -threads 2");
            // FFmpeg schedules a complex graph independently of the simple -vf thread cap.
            if (audioInputs.Count == 2 && settings.Audio.TrackMode == AudioTrackMode.SingleMixed)
                args.Add("-filter_complex_threads 2");
        }

        var encoderExtra = encoder switch
        {
            "h264_nvenc" or "hevc_nvenc" => "-preset p1 -tune ll -rc vbr -bf 0",
            "h264_amf" => "-quality speed -rc vbr_latency -bf 0",
            "hevc_amf" => "-quality speed -rc vbr_latency",
            "h264_qsv" => "-preset veryfast -bf 0",
            "hevc_qsv" => "-preset veryfast",
            "libx265" => "-preset veryfast -x265-params bframes=0:scenecut=0",
            _ => "-preset veryfast -tune zerolatency -bf 0"
        };

        var codecTag = EncoderProber.IsHevcEncoder(encoder) ? " -tag:v hvc1" : string.Empty;
        args.Add($"-c:v {encoder} {encoderExtra} -fps_mode cfr -r {fps} -b:v {bitrate}k -maxrate {(int)(bitrate * 1.2)}k -bufsize {bitrate * 2}k{codecTag}");
        args.Add($"-g {gop} -keyint_min {gop} -force_key_frames \"expr:gte(t,n_forced*2)\"");

        if (audioInputs.Count > 0)
        {
            args.Add("-c:a aac -b:a 192k");
        }

        // Keep continuous PTS/DTS across 2s segments (do NOT pass -reset_timestamps 1) so concat never stutters.
        var segPattern = Path.Combine(bufferDir, "seg_%08d.ts");
        args.Add($"-max_muxing_queue_size 1024 -f segment -segment_time 2 -segment_format mpegts \"{segPattern}\"");

        return string.Join(' ', args);
    }

    private void WriteDiagnosticLog(string message)
    {
        try
        {
            var path = Path.Combine(_paths.DataRoot, "last_ffmpeg_error.log");
            File.WriteAllText(path, $"[{DateTimeOffset.Now:O}]\n{message}\n");
        }
        catch { }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Clip" : cleaned;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopInternalAsync();
        _lifecycleGate.Dispose();
    }
}
