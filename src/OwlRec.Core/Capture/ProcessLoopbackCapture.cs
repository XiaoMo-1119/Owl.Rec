using System.Runtime.InteropServices;
using NAudio.Wave;

namespace OwlRec.Core.Capture;

/// <summary>
/// Captures audio exclusively from a target game process tree using Windows 10 2004+ / Windows 11
/// WASAPI Process Loopback (VAD\Process_Loopback), isolating game audio from Discord, browsers, and OS alerts.
/// </summary>
public sealed class ProcessLoopbackCapture : IWaveIn
{
    private const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";
    private const int AudioClientActivationTypeProcessLoopback = 1;
    private const int ProcessLoopbackModeIncludeTargetProcessTree = 0;

    private const uint AudclntStreamFlagsLoopback = 0x00020000;
    private const uint AudclntStreamFlagsAutoConvertPcm = 0x80000000;
    private const uint AudclntStreamFlagsSrcDefaultQuality = 0x08000000;
    private const uint AudclntBufferFlagsSilent = 0x00000002;

    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    private readonly IAudioClient _audioClient;
    private readonly IAudioCaptureClient _captureClient;
    private readonly int _blockAlign;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _captureThread;
    private volatile bool _recording;
    private bool _disposed;

    public WaveFormat WaveFormat { get; set; }
    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    private ProcessLoopbackCapture(IAudioClient audioClient, IAudioCaptureClient captureClient, WaveFormat waveFormat)
    {
        _audioClient = audioClient;
        _captureClient = captureClient;
        WaveFormat = waveFormat;
        _blockAlign = waveFormat.BlockAlign;
    }

    public static ProcessLoopbackCapture? TryCreate(int processId)
    {
        if (processId <= 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return null;
        }

        try
        {
            return Task.Run(() => ActivateSync(processId)).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    private static ProcessLoopbackCapture? ActivateSync(int processId)
    {
        var activationParams = new AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = AudioClientActivationTypeProcessLoopback,
            TargetProcessId = (uint)processId,
            ProcessLoopbackMode = ProcessLoopbackModeIncludeTargetProcessTree
        };

        var paramSize = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
        var paramsPtr = Marshal.AllocHGlobal(paramSize);
        try
        {
            Marshal.StructureToPtr(activationParams, paramsPtr, false);

            var propVariant = new PROPVARIANT
            {
                vt = 0x0041, // VT_BLOB
                cbSize = (uint)paramSize,
                pBlobData = paramsPtr
            };

            var propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<PROPVARIANT>());
            try
            {
                Marshal.StructureToPtr(propVariant, propPtr, false);
                var handler = new CompletionHandler();
                var iid = IidIAudioClient;
                var hr = ActivateAudioInterfaceAsync(
                    VirtualAudioDeviceProcessLoopback,
                    ref iid,
                    propPtr,
                    handler,
                    out var asyncOp);

                if (hr < 0 || !handler.Wait(2500))
                {
                    if (asyncOp is not null) Marshal.ReleaseComObject(asyncOp);
                    return null;
                }

                if (asyncOp is not null) Marshal.ReleaseComObject(asyncOp);

                if (handler.ActivateResult < 0 || handler.ActivatedInterface is not IAudioClient audioClient)
                {
                    return null;
                }

                var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
                var wfx = new WAVEFORMATEX
                {
                    wFormatTag = 3, // WAVE_FORMAT_IEEE_FLOAT
                    nChannels = (ushort)format.Channels,
                    nSamplesPerSec = (uint)format.SampleRate,
                    nAvgBytesPerSec = (uint)format.AverageBytesPerSecond,
                    nBlockAlign = (ushort)format.BlockAlign,
                    wBitsPerSample = (ushort)format.BitsPerSample,
                    cbSize = 0
                };

                var wfxPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
                try
                {
                    Marshal.StructureToPtr(wfx, wfxPtr, false);
                    var streamFlags = AudclntStreamFlagsLoopback |
                                      AudclntStreamFlagsAutoConvertPcm |
                                      AudclntStreamFlagsSrcDefaultQuality;

                    const long hundredNsPerSec = 10_000_000;
                    var initHr = audioClient.Initialize(
                        0, // AUDCLNT_SHAREMODE_SHARED
                        streamFlags,
                        hundredNsPerSec / 10, // 100ms buffer
                        0,
                        wfxPtr,
                        IntPtr.Zero);

                    if (initHr < 0)
                    {
                        Marshal.ReleaseComObject(audioClient);
                        return null;
                    }

                    var captureIid = IidIAudioCaptureClient;
                    var srvHr = audioClient.GetService(ref captureIid, out var serviceObj);
                    if (srvHr < 0 || serviceObj is not IAudioCaptureClient captureClient)
                    {
                        Marshal.ReleaseComObject(audioClient);
                        return null;
                    }

                    return new ProcessLoopbackCapture(audioClient, captureClient, format);
                }
                finally
                {
                    Marshal.FreeHGlobal(wfxPtr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(propPtr);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(paramsPtr);
        }
    }

    public void StartRecording()
    {
        if (_disposed || _recording) return;
        _recording = true;
        _audioClient.Start();
        _captureThread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "OwlRec-ProcessLoopback"
        };
        _captureThread.Start();
    }

    public void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        _cts.Cancel();
        try { _audioClient.Stop(); } catch { }
    }

    private void CaptureLoop()
    {
        Exception? stopEx = null;
        var scratch = new byte[16384];

        try
        {
            while (_recording && !_cts.IsCancellationRequested)
            {
                var hr = _captureClient.GetNextPacketSize(out var packetFrames);
                if (hr < 0) break;

                if (packetFrames == 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                while (packetFrames > 0 && _recording && !_cts.IsCancellationRequested)
                {
                    hr = _captureClient.GetBuffer(out var dataPtr, out var framesAvailable, out var flags, out _, out _);
                    if (hr < 0) break;

                    var bytesNeeded = (int)framesAvailable * _blockAlign;
                    if (bytesNeeded > 0)
                    {
                        if (scratch.Length < bytesNeeded)
                        {
                            scratch = new byte[bytesNeeded];
                        }

                        if ((flags & AudclntBufferFlagsSilent) != 0 || dataPtr == IntPtr.Zero)
                        {
                            Array.Clear(scratch, 0, bytesNeeded);
                        }
                        else
                        {
                            Marshal.Copy(dataPtr, scratch, 0, bytesNeeded);
                        }

                        DataAvailable?.Invoke(this, new WaveInEventArgs(scratch, bytesNeeded));
                    }

                    _captureClient.ReleaseBuffer(framesAvailable);
                    hr = _captureClient.GetNextPacketSize(out packetFrames);
                    if (hr < 0) break;
                }
            }
        }
        catch (Exception ex)
        {
            stopEx = ex;
        }
        finally
        {
            _recording = false;
            RecordingStopped?.Invoke(this, new StoppedEventArgs(stopEx));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRecording();
        try { _captureThread?.Join(500); } catch { }
        _cts.Dispose();
        try { Marshal.ReleaseComObject(_captureClient); } catch { }
        try { Marshal.ReleaseComObject(_audioClient); } catch { }
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    internal struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
        private readonly uint _reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint cbSize;
        [FieldOffset(16)] public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport]
    [Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(
            out int activateResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            int shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint pNumBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long phnsLatency);

        [PreserveSig]
        int GetCurrentPadding(out uint pNumPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr ppData,
            out uint pNumFramesToRead,
            out uint pdwFlags,
            out ulong pu64DevicePosition,
            out ulong pu64QpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComVisible(true)]
    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly ManualResetEventSlim _done = new(false);
        public int ActivateResult { get; private set; } = -1;
        public object? ActivatedInterface { get; private set; }

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                activateOperation.GetActivateResult(out var hr, out var iface);
                ActivateResult = hr;
                ActivatedInterface = iface;
            }
            catch (Exception ex)
            {
                ActivateResult = Marshal.GetHRForException(ex);
            }
            finally
            {
                _done.Set();
            }
        }

        public bool Wait(int timeoutMs) => _done.Wait(timeoutMs);
    }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation? activationOperation);
}
