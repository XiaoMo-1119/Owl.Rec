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

    private readonly List<IAsyncDisposable> _pipelines = [];
    private bool _timerPeriodAcquired;
    private bool _disposed;

    public string? SystemPipePath { get; private set; }
    public string? MicPipePath { get; private set; }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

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
            var sysSrc = AudioSourceStream.TryCreateLoopback(
                settings.SystemDeviceId,
                (float)settings.SystemVolume,
                settings.CaptureGameAudioOnly,
                targetProcessId);
            var micSrc = AudioSourceStream.TryCreateMicrophone(settings.MicrophoneDeviceId, (float)settings.MicrophoneVolume);

            if (sysSrc is not null && micSrc is not null)
            {
                var pipeName = $"owlrec_mix_{Guid.NewGuid():N}";
                var mixedPipe = new PacedPipeWriter(pipeName, [sysSrc, micSrc]);
                _pipelines.Add(mixedPipe);
                SystemPipePath = $@"\\.\pipe\{pipeName}";
                MicPipePath = null;
                return;
            }

            // Graceful fallback if only one of the two devices initialized cleanly
            if (sysSrc is not null)
            {
                var pipeName = $"owlrec_sys_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, [sysSrc]));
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
            var sysSrc = AudioSourceStream.TryCreateLoopback(
                settings.SystemDeviceId,
                (float)settings.SystemVolume,
                settings.CaptureGameAudioOnly,
                targetProcessId);
            if (sysSrc is not null)
            {
                var pipeName = $"owlrec_sys_{Guid.NewGuid():N}";
                _pipelines.Add(new PacedPipeWriter(pipeName, [sysSrc]));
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

    private sealed class AudioSourceStream : IDisposable
    {
        private readonly IWaveIn _capture;
        private readonly BufferedWaveProvider _buffer;
        private readonly ISampleProvider _resampled;
        private readonly float _volume;
        private readonly object _readGate = new();

        private AudioSourceStream(IWaveIn capture, float volume)
        {
            _capture = capture;
            _volume = Math.Clamp(volume, 0f, 2f);

            _buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(600),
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
                if (e.BytesRecorded <= 0) return;
                lock (_readGate)
                {
                    if (_buffer.BufferedDuration.TotalMilliseconds > 240)
                    {
                        _buffer.ClearBuffer();
                    }
                    _buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };

            _capture.StartRecording();
        }

        public static AudioSourceStream? TryCreateLoopback(
            string deviceId,
            float volume,
            bool gameAudioOnly = false,
            int? targetProcessId = null)
        {
            if (gameAudioOnly && targetProcessId is > 0)
            {
                var procLoopback = ProcessLoopbackCapture.TryCreate(targetProcessId.Value);
                if (procLoopback is not null)
                {
                    return new AudioSourceStream(procLoopback, volume);
                }
            }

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
                read = _resampled.Read(dest, 0, count);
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
