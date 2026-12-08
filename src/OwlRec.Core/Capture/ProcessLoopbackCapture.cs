using System.Runtime.InteropServices;
using NAudio.Wave;

namespace OwlRec.Core.Capture;

/// <summary>
/// Captures audio exclusively from a target process tree using Windows build 20348 or later
/// WASAPI Process Loopback (VAD\Process_Loopback), isolating game audio from Discord, browsers, and OS alerts.
/// </summary>
public sealed class ProcessLoopbackCapture : IWaveIn
{
    private const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";
    private const int AudioClientActivationTypeProcessLoopback = 1;
    private const int ProcessLoopbackModeIncludeTargetProcessTree = 0;

    private const uint AudclntStreamFlagsLoopback = 0x00020000;
    private const uint AudclntStreamFlagsEventCallback = 0x00040000;
    private const uint AudclntStreamFlagsAutoConvertPcm = 0x80000000;
    private const uint AudclntBufferFlagsSilent = 0x00000002;

    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    private readonly IAudioClient _audioClient;
    private readonly IAudioCaptureClient _captureClient;
    private readonly AutoResetEvent _packetReady;
    private readonly int _blockAlign;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _captureThread;
    private volatile bool _recording;
    private bool _disposed;

    public WaveFormat WaveFormat { get; set; }
    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    private ProcessLoopbackCapture(
        IAudioClient audioClient, IAudioCaptureClient captureClient, AutoResetEvent packetReady, WaveFormat waveFormat)
    {
        _audioClient = audioClient;
        _captureClient = captureClient;
        _packetReady = packetReady;
        WaveFormat = waveFormat;
        _blockAlign = waveFormat.BlockAlign;
    }

    public static ProcessLoopbackCapture? TryCreate(int processId, Action<string>? trace = null)
    {
        if (processId <= 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
        {
            return null;
        }

        try
        {
            return Task.Run(() => ActivateSync(processId)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            trace?.Invoke($"Process audio activation failed for PID {processId}: 0x{ex.HResult:X8}");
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
        var propPtr = IntPtr.Zero;
        IActivateAudioInterfaceAsyncOperation? asyncOp = null;
        var awaitingLateCompletion = false;

        try
        {
            Marshal.StructureToPtr(activationParams, paramsPtr, false);
            propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<PROPVARIANT>());
            Marshal.StructureToPtr(new PROPVARIANT
            {
                vt = 0x0041, // VT_BLOB
                cbSize = (uint)paramSize,
                pBlobData = paramsPtr
            }, propPtr, false);

            var handler = new CompletionHandler();
            var iid = IidIAudioClient;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(
                VirtualAudioDeviceProcessLoopback, ref iid, propPtr, handler, out asyncOp));

            (int Result, object? Interface) activated;
            try
            {
                activated = handler.Result.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                // The API can still complete after our timeout. Keep the activation arguments
                // and release any late client when Windows calls the completion handler.
                awaitingLateCompletion = true;
                _ = handler.Result.ContinueWith(task =>
                {
                    try
                    {
                        if (task.Result.Interface is { } lateClient) Marshal.ReleaseComObject(lateClient);
                    }
                    finally
                    {
                        ReleaseActivationResources();
                    }
                }, TaskScheduler.Default);
                throw;
            }

            if (activated.Result >= 0 && activated.Interface is IAudioClient audioClient)
                return InitializeClient(audioClient);
            if (activated.Interface is not null) Marshal.ReleaseComObject(activated.Interface);
            Marshal.ThrowExceptionForHR(activated.Result);
            return null;
        }
        finally
        {
            if (!awaitingLateCompletion) ReleaseActivationResources();
        }

        void ReleaseActivationResources()
        {
            if (asyncOp is not null) Marshal.ReleaseComObject(asyncOp);
            Marshal.FreeHGlobal(propPtr);
            Marshal.FreeHGlobal(paramsPtr);
        }
    }

    private static ProcessLoopbackCapture InitializeClient(IAudioClient audioClient)
    {
        // The virtual loopback endpoint does not expose a mix format. Use the PCM format
        // from Microsoft's ApplicationLoopback sample and resample in the mixer.
        var format = new WaveFormat(44100, 16, 2);
        var nativeFormat = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = (ushort)format.Channels,
            nSamplesPerSec = (uint)format.SampleRate,
            nAvgBytesPerSec = (uint)format.AverageBytesPerSecond,
            nBlockAlign = (ushort)format.BlockAlign,
            wBitsPerSample = (ushort)format.BitsPerSample,
        };
        var packetReady = new AutoResetEvent(false);
        try
        {
            const uint flags = AudclntStreamFlagsLoopback | AudclntStreamFlagsEventCallback | AudclntStreamFlagsAutoConvertPcm;
            Marshal.ThrowExceptionForHR(audioClient.Initialize(0, flags, 0, 0, ref nativeFormat, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(audioClient.SetEventHandle(packetReady.SafeWaitHandle.DangerousGetHandle()));
            var iid = IidIAudioCaptureClient;
            Marshal.ThrowExceptionForHR(audioClient.GetService(ref iid, out var service));
            return new ProcessLoopbackCapture(audioClient, (IAudioCaptureClient)service, packetReady, format);
        }
        catch
        {
            packetReady.Dispose();
            Marshal.ReleaseComObject(audioClient);
            throw;
        }
    }

    public void StartRecording()
    {
        if (_disposed || _recording) return;
        Marshal.ThrowExceptionForHR(_audioClient.Start());
        _recording = true;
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
            WaitHandle[] signals = [_packetReady, _cts.Token.WaitHandle];
            while (_recording && !_cts.IsCancellationRequested)
            {
                if (WaitHandle.WaitAny(signals) != 0) break;
                while (_recording && !_cts.IsCancellationRequested)
                {
                    Marshal.ThrowExceptionForHR(_captureClient.GetNextPacketSize(out var packetFrames));
                    if (packetFrames == 0) break;
                    var hr = _captureClient.GetBuffer(out var dataPtr, out var framesAvailable, out var flags, out _, out _);
                    Marshal.ThrowExceptionForHR(hr);
                    if (hr != 0) break;
                    var bytesNeeded = checked((int)framesAvailable * _blockAlign);
                    try
                    {
                        if (bytesNeeded == 0) continue;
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
                    finally
                    {
                        Marshal.ThrowExceptionForHR(_captureClient.ReleaseBuffer(framesAvailable));
                    }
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
        if (_captureThread is { } thread && thread != Thread.CurrentThread) thread.Join();
        _packetReady.Dispose();
        _cts.Dispose();
        try { Marshal.ReleaseComObject(_captureClient); } catch { }
        try { Marshal.ReleaseComObject(_audioClient); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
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
            ref WAVEFORMATEX pFormat,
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
        private readonly TaskCompletionSource<(int HResult, object? Interface)> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<(int HResult, object? Interface)> Result => _completion.Task;

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                activateOperation.GetActivateResult(out var hr, out var iface);
                _completion.TrySetResult((hr, iface));
            }
            catch (Exception ex)
            {
                _completion.TrySetResult((Marshal.GetHRForException(ex), null));
            }
        }
    }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation? activationOperation);
}
