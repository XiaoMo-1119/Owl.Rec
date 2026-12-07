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
public sealed class WasapiAudioPipeMixer : IAsyncDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerSample = 2;
    private const int TickMilliseconds = 20;
    private const int SamplesPerFrame = SampleRate * Channels * TickMilliseconds / 1000; // 1920 floats
    private const int FrameBytes = SamplesPerFrame * BytesPerSample; // 3840 bytes

    private static readonly string[] DiscordProcessNames = ["Discord", "DiscordPTB", "DiscordCanary"];

    private readonly List<IAsyncDisposable> _pipelines = [];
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
            try { defaultCaptureId = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID; } catch { }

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
    {
        if (!_timerPeriodAcquired)
        {
            timeBeginPeriod(1);
            _timerPeriodAcquired = true;
        }

        if (settings.TrackMode == AudioTrackMode.SingleMixed &&
            settings.CaptureSystemAudio &&
            settings.CaptureMicrophone)
        {
            var sysSources = TryCreateSystemAudioSources(settings, targetProcessId);
            var micSrc = AudioSourceStream.TryCreateMicrophone(settings.MicrophoneDeviceId, (float)settings.MicrophoneVolume);

            if (sysSources.Count > 0 && micSrc is not null)
            {
                var pipeName = $"owlrec_mix_{Guid.NewGuid():N}";
                var mixedSources = new List<AudioSourceStream>(sysSources.Count + 1);
                mixedSources.AddRange(sysSources);
                mixedSources.Add(micSrc);
                var mixedPipe = new PacedPipeWriter(pipeName, mixedSources);
                _pipelines.Add(mixedPipe);
                SystemPipePath = $@"\\.\pipe\{pipeName}";
                MicPipePath = null;
                return;
            }

            // Graceful fallback if only one side initialized cleanly
            if (sysSources.Count > 0)
            {
                var pipeName = $"owlrec_sys_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, sysSources));
                SystemPipePath = $@"\\.\pipe\{pipeName}";
                MicPipePath = null;
                return;
            }

            if (micSrc is not null)
            {
                var pipeName = $"owlrec_mic_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, [micSrc]));
                SystemPipePath = null;
                MicPipePath = $@"\\.\pipe\{pipeName}";
                return;
            }

            return;
        }

        if (settings.CaptureSystemAudio)
        {
            var sysSources = TryCreateSystemAudioSources(settings, targetProcessId);
            if (sysSources.Count > 0)
            {
                var pipeName = $"owlrec_sys_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, sysSources));
                SystemPipePath = $@"\\.\pipe\{pipeName}";
            }
        }

        if (settings.CaptureMicrophone)
        {
            var micSrc = AudioSourceStream.TryCreateMicrophone(settings.MicrophoneDeviceId, (float)settings.MicrophoneVolume);
            if (micSrc is not null)
            {
                var pipeName = $"owlrec_mic_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, [micSrc]));
                MicPipePath = $@"\\.\pipe\{pipeName}";
            }
        }
    }

    private static List<AudioSourceStream> TryCreateSystemAudioSources(AudioSettings settings, int? targetProcessId)
    {
        var volume = (float)settings.SystemVolume;
        var isolateGame = settings.CaptureGameAudioOnly || settings.CaptureGameAndDiscordAudio;

        if (isolateGame && targetProcessId is > 0)
        {
            var gameLoopback = ProcessLoopbackCapture.TryCreate(targetProcessId.Value);
            if (gameLoopback is not null)
            {
                var sources = new List<AudioSourceStream>
                {
                    AudioSourceStream.FromCapture(gameLoopback, volume)
                };

                if (settings.CaptureGameAndDiscordAudio)
                {
                    foreach (var discordPid in ResolveRootProcessIdsByNames(DiscordProcessNames))
                    {
                        if (discordPid == targetProcessId.Value) continue;
                        var discordLoopback = ProcessLoopbackCapture.TryCreate(discordPid);
                        if (discordLoopback is not null)
                        {
                            sources.Add(AudioSourceStream.FromCapture(discordLoopback, volume));
                        }
                    }
                }

                return sources;
            }
        }

        var fallback = AudioSourceStream.TryCreateDeviceLoopback(settings.SystemDeviceId, volume);
        return fallback is not null ? [fallback] : [];
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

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

        private AudioSourceStream(IWaveIn capture, float volume)
        {
            _capture = capture;
            _volume = Math.Clamp(volume, 0f, 2f);

            var format = capture.WaveFormat;
            _prebufferBytes = format.ConvertLatencyToByteSize(80);
            var maxBufferBytes = format.ConvertLatencyToByteSize(240);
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

        public static AudioSourceStream? TryCreateMicrophone(string deviceId, float volume)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = !string.IsNullOrWhiteSpace(deviceId)
                    ? TryGetDevice(enumerator, deviceId) ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                    : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);

                return new AudioSourceStream(new WasapiCapture(device), volume);
            }
            catch
            {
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

    private sealed class PacedPipeWriter : IAsyncDisposable
    {
        private readonly List<AudioSourceStream> _sources;
        private readonly NamedPipeServerStream _pipeServer;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;

        public PacedPipeWriter(string pipeName, List<AudioSourceStream> sources)
        {
            _sources = sources;
            _pipeServer = new NamedPipeServerStream(
                pipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            _pumpTask = Task.Factory.StartNew(PumpLoopAsync, TaskCreationOptions.LongRunning).Unwrap();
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
            var pcmBytes = new byte[FrameBytes];

            var sw = Stopwatch.StartNew();
            long tickIndex = 0;

            while (!token.IsCancellationRequested && _pipeServer.IsConnected)
            {
                tickIndex++;
                var targetMs = tickIndex * TickMilliseconds;
                var delayMs = targetMs - sw.ElapsedMilliseconds;
                if (delayMs > 1)
                {
                    try
                    {
                        await Task.Delay((int)delayMs, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                Array.Clear(mixBuf);
                var maxRead = 0;

                foreach (var src in _sources)
                {
                    var read = src.ReadScaledSamples(srcBuf, SamplesPerFrame);
                    if (read > maxRead) maxRead = read;
                    for (var i = 0; i < read; i++)
                    {
                        mixBuf[i] += srcBuf[i];
                    }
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

                try
                {
                    await _pipeServer.WriteAsync(pcmBytes, token);
                }
                catch
                {
                    break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            foreach (var src in _sources)
            {
                src.Dispose();
            }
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
