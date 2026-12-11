using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using OwlRec.Core.Models;

namespace OwlRec.Core.Capture;

/// <summary>
/// Captures WASAPI system loopback and microphone audio, resamples each stream to 48 kHz stereo 16-bit PCM,
/// and paces fixed 20ms frames (padding silence zeros when WASAPI callbacks pause) into Windows Named Pipes.
/// In SingleMixed mode, mixes system + mic in C# into ONE Named Pipe so FFmpeg requires zero audio filtergraph.
/// </summary>
public sealed class WasapiAudioPipeMixer(Action<string>? trace = null, Action? onIsolationUnavailable = null,
    Action? onMicrophoneUnavailable = null) : IAsyncDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerSample = 2;
    private const int TickMilliseconds = 20;
    private const int SourceBufferMilliseconds = 240;
    private const int SamplesPerFrame = SampleRate * Channels * TickMilliseconds / 1000; // 1920 floats
    private const int FrameBytes = SamplesPerFrame * BytesPerSample; // 3840 bytes

    private static readonly string[] DiscordProcessNames = ["Discord", "DiscordPTB", "DiscordCanary"];

    private readonly List<IAsyncDisposable> _pipelines = [];
    private readonly object _systemGate = new();
    private readonly CancellationTokenSource _refreshCts = new();
    private readonly Dictionary<int, AudioSourceStream> _processSources = [];
    private Task? _refreshTask;
    private bool _reportedUnavailableProcess;
    private PacedPipeWriter? _systemWriter;
    private AudioSettings? _systemSettings;
    private PacedPipeWriter? _micWriter;
    private AudioSettings? _micSettings;
    private int? _targetProcessId;
    private bool _timerPeriodAcquired;
    private bool _disposed;

    public string? SystemPipePath { get; private set; }
    public string? MicPipePath { get; private set; }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static List<int> SelectTreeRootPids(
        IEnumerable<(int Pid, int ParentPid, string Name)> processes,
        IReadOnlySet<string> targetNames)
    {
        var matched = new Dictionary<int, int>();
        foreach (var (pid, parentPid, name) in processes)
        {
            if (pid <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            var clean = Path.GetFileNameWithoutExtension(name.Trim());
            if (targetNames.Contains(clean))
            {
                matched[pid] = parentPid;
            }
        }

        if (matched.Count == 0) return [];

        return matched
            .Where(kv => !matched.ContainsKey(kv.Value))
            .Select(kv => kv.Key)
            .OrderBy(pid => pid)
            .ToList();
    }

    internal static List<int> ResolveRootProcessIdsByNames(IReadOnlyCollection<string> targetNames)
    {
        var nameSet = new HashSet<string>(targetNames, StringComparer.OrdinalIgnoreCase);
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return [];
        }

        try
        {
            var entries = new List<(int Pid, int ParentPid, string Name)>();
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>(), szExeFile = string.Empty };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    entries.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, entry.szExeFile ?? string.Empty));
                } while (Process32NextW(snapshot, ref entry));
            }

            return SelectTreeRootPids(entries, nameSet);
        }
        catch
        {
            return [];
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    public static (List<AudioDeviceInfo> Playback, List<AudioDeviceInfo> Recording) EnumerateDevices()
    {
        var playback = new List<AudioDeviceInfo>();
        var recording = new List<AudioDeviceInfo>();

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultRenderId = null;
            string? defaultCaptureId = null;

            try { defaultRenderId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            using var defaultCapture = FindDefaultMicrophone(enumerator);
            defaultCaptureId = defaultCapture?.ID;

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                playback.Add(new AudioDeviceInfo(dev.ID, dev.FriendlyName, dev.ID == defaultRenderId));
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                recording.Add(new AudioDeviceInfo(dev.ID, dev.FriendlyName, dev.ID == defaultCaptureId));
            }
        }
        catch
        {
            // Ignore audio enumeration failure on headless systems.
        }

        return (playback, recording);
    }

    public void Start(AudioSettings settings, int? targetProcessId = null)
        => Start(settings, targetProcessId, windowClock: null);

    internal void Start(AudioSettings settings, int? targetProcessId, Func<long>? windowClock)
    {
        if (!_timerPeriodAcquired)
        {
            timeBeginPeriod(1);
            _timerPeriodAcquired = true;
        }

        var mic = OpenMicrophone(settings);
        _micSettings = settings;
        if (settings.CaptureSystemAudio)
        {
            _targetProcessId = targetProcessId;
            _systemSettings = settings;
            var pipeName = $"owlrec_sys_{Guid.NewGuid():N}";
            var mixed = settings.TrackMode == AudioTrackMode.SingleMixed;
            _systemWriter = new PacedPipeWriter(pipeName, CreateSystemAudioSources(settings), mixed ? mic : null, windowClock);
            _pipelines.Add(_systemWriter);
            _refreshTask = Task.Run(() => RefreshProcessSourcesAsync(_refreshCts.Token));
            SystemPipePath = $@"\\.\pipe\{pipeName}";
            if (mixed)
            {
                _micWriter = _systemWriter;
                return;
            }
        }

        if (settings.CaptureMicrophone)
        {
            var pipeName = $"owlrec_mic_{Guid.NewGuid():N}";
            _micWriter = new PacedPipeWriter(pipeName, [], mic, windowClock);
            _pipelines.Add(_micWriter);
            MicPipePath = $@"\\.\pipe\{pipeName}";
        }
    }

    internal void ApplyMicrophoneSettings(AudioSettings settings)
    {
        if (_micWriter is not { } writer || _micSettings is not { } previous ||
            (previous.CaptureMicrophone == settings.CaptureMicrophone &&
             previous.MicrophoneDeviceId == settings.MicrophoneDeviceId &&
             previous.MicrophoneVolume == settings.MicrophoneVolume)) return;

        writer.ReplaceMicrophone(null);
        _micSettings = settings;
        writer.ReplaceMicrophone(OpenMicrophone(settings));
    }

    private AudioSourceStream? OpenMicrophone(AudioSettings settings)
    {
        if (!settings.CaptureMicrophone) return null;
        var source = AudioSourceStream.TryCreateMicrophone(settings.MicrophoneDeviceId,
            (float)settings.MicrophoneVolume, trace);
        if (source is null) onMicrophoneUnavailable?.Invoke();
        return source;
    }

    private static MMDevice? FindDefaultMicrophone(MMDeviceEnumerator enumerator)
    {
        foreach (var role in new[] { Role.Multimedia, Role.Communications, Role.Console })
        {
            try
            {
                var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                if (device.State == DeviceState.Active) return device;
                device.Dispose();
            }
            catch (COMException) { }
        }
        return null;
    }

    internal void ApplySystemAudioSettings(AudioSettings settings)
    {
        lock (_systemGate)
        {
            if (_disposed || _systemWriter is not { } writer || _systemSettings is not { } previous ||
                (previous.CaptureSystemAudio == settings.CaptureSystemAudio &&
                 previous.CaptureGameAudioOnly == settings.CaptureGameAudioOnly &&
                 previous.CaptureGameAndDiscordAudio == settings.CaptureGameAndDiscordAudio &&
                 previous.SystemDeviceId == settings.SystemDeviceId &&
                 previous.SystemVolume == settings.SystemVolume)) return;

            // Drop the old playback buffer before opening new sources on the same pipe.
            writer.ReplaceSystemSources([]);
            _processSources.Clear();
            _reportedUnavailableProcess = false;
            _systemSettings = settings;
            if (settings.CaptureSystemAudio) writer.ReplaceSystemSources(CreateSystemAudioSources(settings));
        }
    }

    private async Task RefreshProcessSourcesAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int delayMs;
                lock (_systemGate)
                {
                    delayMs = _reportedUnavailableProcess ? 2000 : 5000;
                }

                await Task.Delay(delayMs, ct);

                lock (_systemGate)
                {
                    if (_disposed) return;
                    if (_systemSettings is { CaptureSystemAudio: true } settings &&
                        UsesSelectedProcesses(settings) &&
                        TryRefreshSystemAudioSources(settings, out var updated))
                    {
                        _systemWriter?.ReplaceSystemSources(updated);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private static bool UsesSelectedProcesses(AudioSettings settings) =>
        settings.CaptureGameAudioOnly || settings.CaptureGameAndDiscordAudio;

    private List<AudioSourceStream> CreateSystemAudioSources(AudioSettings settings)
    {
        TryRefreshSystemAudioSources(settings, out var sources);
        return sources;
    }

    private bool TryRefreshSystemAudioSources(AudioSettings settings, out List<AudioSourceStream> sources)
    {
        var volume = (float)settings.SystemVolume;
        if (!UsesSelectedProcesses(settings))
        {
            var device = AudioSourceStream.TryCreateDeviceLoopback(settings.SystemDeviceId, volume);
            sources = device is null ? [] : [device];
            return true;
        }

        var changed = false;
        var processIds = settings.CaptureGameAndDiscordAudio
            ? ResolveRootProcessIdsByNames(DiscordProcessNames)
            : [];
        if (_targetProcessId is int gamePid && gamePid > 0 && !processIds.Contains(gamePid)) processIds.Insert(0, gamePid);

        foreach (var pid in _processSources.Keys.ToArray())
        {
            if (!processIds.Contains(pid) || !_processSources[pid].IsActive)
            {
                _processSources.Remove(pid);
                changed = true;
            }
        }

        foreach (var pid in processIds)
        {
            if (_processSources.ContainsKey(pid)) continue;
            if (ProcessLoopbackCapture.TryCreate(pid, trace) is not { } capture) continue;
            try
            {
                _processSources.Add(pid, AudioSourceStream.FromCapture(capture, volume));
                changed = true;
            }
            catch (Exception ex)
            {
                capture.Dispose();
                trace?.Invoke($"Process audio start failed for PID {pid}: 0x{ex.HResult:X8}");
            }
        }

        var sourceUnavailable = _processSources.Count < processIds.Count;
        if (sourceUnavailable && !_reportedUnavailableProcess) onIsolationUnavailable?.Invoke();
        _reportedUnavailableProcess = sourceUnavailable;
        sources = changed ? _processSources.Values.ToList() : [];
        return changed;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_systemGate)
        {
            if (_disposed) return;
            _disposed = true;
            _processSources.Clear();
            _refreshCts.Cancel();
        }
        if (_refreshTask is not null) await _refreshTask;
        _refreshCts.Dispose();

        foreach (var pipeline in _pipelines)
        {
            await pipeline.DisposeAsync();
        }
        _pipelines.Clear();

        if (_timerPeriodAcquired)
        {
            timeEndPeriod(1);
            _timerPeriodAcquired = false;
        }
    }

    internal sealed class AudioSourceStream : IDisposable
    {
        private readonly IWaveIn _capture;
        private readonly BufferedWaveProvider _buffer;
        private readonly ISampleProvider _resampled;
        private readonly float _volume;
        private readonly object _readGate = new();
        private readonly int _prebufferBytes;
        private readonly byte[] _discardBuffer;
        private bool _primed;
        private volatile bool _active = true;

        public bool IsActive => _active;

        private AudioSourceStream(IWaveIn capture, float volume)
        {
            _capture = capture;
            _volume = Math.Clamp(volume, 0f, 2f);

            var format = capture.WaveFormat;
            _prebufferBytes = format.ConvertLatencyToByteSize(80);
            var maxBufferBytes = format.ConvertLatencyToByteSize(SourceBufferMilliseconds);
            _discardBuffer = new byte[maxBufferBytes];
            _buffer = new BufferedWaveProvider(format)
            {
                BufferLength = maxBufferBytes,
                ReadFully = false
            };

            ISampleProvider sampleProvider = _buffer.ToSampleProvider();
            if (sampleProvider.WaveFormat.Channels == 1)
            {
                sampleProvider = new MonoToStereoSampleProvider(sampleProvider);
            }
            else if (sampleProvider.WaveFormat.Channels > 2)
            {
                sampleProvider = new MultiplexingSampleProvider([sampleProvider], 2);
            }

            if (sampleProvider.WaveFormat.SampleRate != SampleRate)
            {
                sampleProvider = new WdlResamplingSampleProvider(sampleProvider, SampleRate);
            }

            _resampled = sampleProvider;

            _capture.DataAvailable += (_, e) =>
            {
                var bytes = e.BytesRecorded - e.BytesRecorded % format.BlockAlign;
                if (bytes <= 0) return;
                lock (_readGate)
                {
                    var keep = Math.Min(bytes, maxBufferBytes);
                    var overflow = _buffer.BufferedBytes + keep - maxBufferBytes;
                    if (overflow > 0) _buffer.Read(_discardBuffer, 0, overflow);
                    _buffer.AddSamples(e.Buffer, bytes - keep, keep);
                }
            };

            _capture.RecordingStopped += (_, _) => _active = false;
            _capture.StartRecording();
        }

        public static AudioSourceStream FromCapture(IWaveIn capture, float volume) =>
            new(capture, volume);

        public static AudioSourceStream? TryCreateDeviceLoopback(
            string deviceId,
            float volume)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = !string.IsNullOrWhiteSpace(deviceId)
                    ? TryGetDevice(enumerator, deviceId) ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                    : enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

                return new AudioSourceStream(new WasapiLoopbackCapture(device), volume);
            }
            catch
            {
                return null;
            }
        }

        public static AudioSourceStream? TryCreateMicrophone(string deviceId, float volume, Action<string>? trace)
        {
            WasapiCapture? capture = null;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = !string.IsNullOrWhiteSpace(deviceId)
                    ? TryGetDevice(enumerator, deviceId) ?? FindDefaultMicrophone(enumerator)
                    : FindDefaultMicrophone(enumerator);
                if (device is null) return null;
                capture = new WasapiCapture(device);
                return new AudioSourceStream(capture, volume);
            }
            catch (Exception ex)
            {
                capture?.Dispose();
                trace?.Invoke($"Microphone capture failed: 0x{ex.HResult:X8}");
                return null;
            }
        }

        public int ReadScaledSamples(float[] dest, int count)
        {
            Array.Clear(dest, 0, count);
            int read;
            lock (_readGate)
            {
                // WASAPI can deliver several 20 ms frames in one callback. Build a small reserve
                // before reading and refill it after a gap instead of padding between callbacks.
                if (!_primed && _buffer.BufferedBytes < _prebufferBytes) return 0;
                read = _resampled.Read(dest, 0, count);
                _primed = read == count;
            }

            if (read > 0 && Math.Abs(_volume - 1.0f) > 0.001f)
            {
                for (var i = 0; i < read; i++)
                {
                    dest[i] *= _volume;
                }
            }

            return read;
        }

        private static MMDevice? TryGetDevice(MMDeviceEnumerator enumerator, string id)
        {
            try
            {
                var dev = enumerator.GetDevice(id);
                return dev.State == DeviceState.Active ? dev : null;
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            try { _capture.StopRecording(); } catch { }
            try { _capture.Dispose(); } catch { }
        }
    }

    // FFmpeg timestamps WGC video by wall time, but raw PCM by samples received. Silently
    // advancing an audio tick without writing its samples makes FFmpeg throttle the live
    // video input indefinitely; a single blocked write can turn 60 fps into a slideshow.
    // Only silence older than the source buffer is irrecoverable. Drain retained samples
    // normally and send skipped silence in bounded, cancellable chunks.
    internal static long MissingPcmFrames(long elapsedMs, long writtenFrames)
        => Math.Max(0, elapsedMs / TickMilliseconds - writtenFrames - SourceBufferMilliseconds / TickMilliseconds);

    internal static async Task PumpPcmAsync(Stream output, Func<long>? windowClock, Action<byte[]> mixFrame, CancellationToken token)
    {
        const int maxPaddingFrames = 16;
        var silence = windowClock is not null ? new byte[FrameBytes * maxPaddingFrames] : null;
        var frame = new byte[FrameBytes];
        var clock = Stopwatch.StartNew();
        long writtenFrames = 0;
        while (!token.IsCancellationRequested)
        {
            var elapsed = windowClock?.Invoke() ?? clock.ElapsedMilliseconds;
            if (silence is not null)
            {
                var missing = Math.Min(MissingPcmFrames(elapsed, writtenFrames), maxPaddingFrames);
                if (missing > 0)
                {
                    await output.WriteAsync(silence.AsMemory(0, (int)missing * FrameBytes), token).ConfigureAwait(false);
                    writtenFrames += missing;
                    continue;
                }
            }
            var next = writtenFrames + 1;
            var delay = next * TickMilliseconds - elapsed;
            // Keep the legacy pacing on capture paths not using the WGC wall clock.
            if (windowClock is null && delay < -4 * TickMilliseconds) next = elapsed / TickMilliseconds;
            if (delay > 1) await Task.Delay((int)delay, token).ConfigureAwait(false);
            mixFrame(frame);
            await output.WriteAsync(frame.AsMemory(), token).ConfigureAwait(false);
            writtenFrames = next;
        }
    }

    private sealed class PacedPipeWriter : IAsyncDisposable
    {
        private List<AudioSourceStream> _systemSources;
        private AudioSourceStream? _micSource;
        private readonly object _sourcesGate = new();
        private readonly NamedPipeServerStream _pipeServer;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;

        private readonly Func<long>? _windowClock;

        public PacedPipeWriter(string pipeName, List<AudioSourceStream> systemSources, AudioSourceStream? micSource, Func<long>? windowClock)
        {
            _windowClock = windowClock;
            _systemSources = systemSources;
            _micSource = micSource;
            _pipeServer = new NamedPipeServerStream(
                pipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            _pumpTask = Task.Factory.StartNew(PumpLoopAsync, TaskCreationOptions.LongRunning).Unwrap();
        }

        public void ReplaceSystemSources(List<AudioSourceStream> sources)
        {
            List<AudioSourceStream> previous;
            lock (_sourcesGate)
            {
                previous = _systemSources;
                _systemSources = sources;
            }
            foreach (var source in previous)
            {
                if (!sources.Contains(source)) source.Dispose();
            }
        }

        public void ReplaceMicrophone(AudioSourceStream? source)
        {
            AudioSourceStream? previous;
            lock (_sourcesGate)
            {
                previous = _micSource;
                _micSource = source;
            }
            previous?.Dispose();
        }

        private async Task PumpLoopAsync()
        {
            var token = _cts.Token;
            try
            {
                await _pipeServer.WaitForConnectionAsync(token);
            }
            catch
            {
                return;
            }

            var mixBuf = new float[SamplesPerFrame];
            var srcBuf = new float[SamplesPerFrame];

            try
            {
                await PumpPcmAsync(_pipeServer, _windowClock, MixFrame, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { } // FFmpeg closed the pipe.

            void MixFrame(byte[] pcmBytes)
            {
                Array.Clear(mixBuf);
                var maxRead = 0;

                lock (_sourcesGate)
                {
                    foreach (var source in _systemSources) Mix(source);
                    if (_micSource is not null) Mix(_micSource);
                }

                if (maxRead > 0)
                {
                    for (var i = 0; i < SamplesPerFrame; i++)
                    {
                        var clamped = Math.Clamp(mixBuf[i], -1.0f, 1.0f);
                        var sample16 = (short)(clamped * 32767f);
                        pcmBytes[i * 2] = (byte)(sample16 & 0xFF);
                        pcmBytes[i * 2 + 1] = (byte)((sample16 >> 8) & 0xFF);
                    }
                }
                else
                {
                    Array.Clear(pcmBytes);
                }

                void Mix(AudioSourceStream source)
                {
                    var read = source.ReadScaledSamples(srcBuf, SamplesPerFrame);
                    maxRead = Math.Max(maxRead, read);
                    for (var i = 0; i < read; i++) mixBuf[i] += srcBuf[i];
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            ReplaceSystemSources([]);
            ReplaceMicrophone(null);
            try { _pipeServer.Dispose(); } catch { }

            try
            {
                await _pumpTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore timeout on shutdown.
            }

            _cts.Dispose();
        }
    }
}
