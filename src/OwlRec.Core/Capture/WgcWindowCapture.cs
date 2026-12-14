using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Security.Authorization.AppCapabilityAccess;
using WinRT;

namespace OwlRec.Core.Capture;

/// <summary>
/// Captures a specific game window via Windows.Graphics.Capture (WGC) and streams raw BGRA frames
/// into a Named Pipe consumed by FFmpeg when GameWindowWgc mode is selected.
/// </summary>
public sealed class WgcWindowCapture : IAsyncDisposable
{
    internal const string BorderlessUnavailable = "WGC_BORDERLESS_UNAVAILABLE";

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private static readonly Guid IidIGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidIGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidIDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    private readonly IntPtr _hwnd;
    private readonly int _fps;
    private readonly double _captureIntervalTicks;
    private readonly CancellationTokenSource _cts = new();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private readonly ID3D11Texture2D?[] _stagingTextures = new ID3D11Texture2D?[2];
    private int _stagingWriteIndex;
    private bool _stagingReadReady;
    private int _stagingPrevCopyW;
    private int _stagingPrevCopyH;
    // WGC reports the native window size, which need not be even. Only the FFmpeg
    // output and CPU staging buffers use even geometry.
    private Windows.Graphics.SizeInt32 _poolSize;
    private int _stagingWidth;
    private int _stagingHeight;
    private IDirect3DDevice? _winrtDevice;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private NamedPipeServerStream? _pipeServer;
    private Task? _pumpTask;

    private readonly object _frameGate = new();
    private byte[]? _frontFrame;
    private byte[]? _backFrame;
    private byte[]? _sendFrame;
    private long _frontVersion;
    private long _sentVersion;
    private long _outputStartedTicks;
    private double? _nextCaptureTicks;
    private int _width;
    private int _height;
    private volatile bool _disposed;

    public string PipePath { get; private set; } = string.Empty;
    public int Width => _width;
    public int Height => _height;
    public int Fps => _fps;

    // FFmpeg opens/probes the video input before opening either raw PCM pipe. Their
    // sample counts must include that interval, not start a separate clock on connection.
    internal long GetOutputElapsedMilliseconds()
    {
        var start = Volatile.Read(ref _outputStartedTicks);
        return start == 0 ? 0 : (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public event Action<string>? CaptureStopped;

    private WgcWindowCapture(IntPtr hwnd, int fps)
    {
        _hwnd = hwnd;
        _fps = Math.Clamp(fps, 15, 144);
        _captureIntervalTicks = Stopwatch.Frequency / (double)_fps;
    }

    internal static bool TryConsumeCaptureSlot(long nowTicks, double intervalTicks, ref double? nextCaptureTicks)
    {
        if (nextCaptureTicks is not { } next)
        {
            nextCaptureTicks = nowTicks + intervalTicks;
            return true;
        }

        // Keep the capture phase on the target clock. Measuring from the last accepted
        // callback aliases e.g. 144 Hz into 48 fps instead of 60 fps. A small early
        // allowance absorbs scheduling jitter without spending the same slot twice.
        var elapsed = (nowTicks - next) + intervalTicks / 8;
        if (elapsed < 0) return false;

        // Skip expired slots after a pause; do not try to capture a burst to catch up.
        nextCaptureTicks = next + (Math.Floor(elapsed / intervalTicks) + 1) * intervalTicks;
        return true;
    }

    internal static bool NeedsFramePoolResize(int poolWidth, int poolHeight, int frameWidth, int frameHeight)
        => frameWidth > 0 && frameHeight > 0 && (poolWidth != frameWidth || poolHeight != frameHeight);

    internal static async Task<bool> HasBorderlessAccessAsync(
        Func<Task<AppCapabilityAccessStatus>> request, Action<string> log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var access = await request().ConfigureAwait(false);
            if (access == AppCapabilityAccessStatus.Allowed) return true;
            log($"WGC borderless capture unavailable: {access}");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log($"WGC borderless access request failed: {ex.Message}");
        }
        return false;
    }

    internal static bool TryStartBorderlessSession(
        Action disableBorder, Func<bool> isBorderRequired, Action startCapture, Action<string> log)
    {
        try
        {
            disableBorder();
            if (isBorderRequired())
            {
                log("WGC capture border is still required by Windows.");
                return false;
            }
        }
        catch (Exception ex)
        {
            log($"WGC could not disable the capture border: {ex.Message}");
            return false;
        }

        startCapture();
        return true;
    }

    public static async Task<(WgcWindowCapture? Capture, string? Error)> TryStartAsync(
        IntPtr hwnd, int processId, int fps, Action<string> log, CancellationToken ct = default)
    {
        if (!GraphicsCaptureSession.IsSupported())
            return (null, "目前 Windows 環境不支援 Windows.Graphics.Capture。");

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) ||
            !ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
            return (null, BorderlessUnavailable);

        // A successful setter is not sufficient: Windows ignores it when consent was denied.
        if (!await HasBorderlessAccessAsync(
                () => GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask(ct),
                log, ct).ConfigureAwait(false))
            return (null, BorderlessUnavailable);

        // The game may have exited or recreated its window during the consent prompt.
        ct.ThrowIfCancellationRequested();
        if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != processId)
            return (null, "找不到目標遊戲視窗。");

        var instance = new WgcWindowCapture(hwnd, fps);
        if (instance.Initialize(log, out var error))
        {
            return (instance, null);
        }

        instance.DisposeSync();
        instance._cts.Dispose();
        return (null, error);
    }

    /// <summary>
    /// Validates the hinted HWND or locates the largest visible top-level window owned by <paramref name="processId"/>.
    /// Avoids tiny launcher/hidden helper windows so WGC targets the active game canvas cleanly.
    /// </summary>
    public static IntPtr ResolveBestWindowHandle(int? processId, IntPtr hintHwnd)
    {
        if (processId is not > 0)
        {
            return IntPtr.Zero;
        }

        var targetPid = (uint)processId.Value;
        if (IsCapturableWindow(hintHwnd) && GetWindowThreadProcessId(hintHwnd, out var owner) != 0 &&
            owner == targetPid)
        {
            return hintHwnd;
        }
        IntPtr bestHwnd = IntPtr.Zero;
        long bestArea = 0;

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != targetPid || !IsCapturableWindow(hwnd))
            {
                return true;
            }

            if (GetClientRect(hwnd, out var rc))
            {
                var area = (long)Math.Max(0, rc.Right - rc.Left) * Math.Max(0, rc.Bottom - rc.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    bestHwnd = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);

        return bestHwnd;
    }

    private static bool IsCapturableWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return false;
        }

        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((exStyle & WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        if (!GetClientRect(hwnd, out var rect))
        {
            return false;
        }

        return (rect.Right - rect.Left) >= 200 && (rect.Bottom - rect.Top) >= 150;
    }

    private bool Initialize(Action<string> log, out string? error)
    {
        error = null;
        try
        {
            if (!GetClientRect(_hwnd, out var rect))
            {
                error = "無法讀取目標遊戲視窗區域。";
                return false;
            }

            var initialW = Math.Max(2, (rect.Right - rect.Left) & ~1);
            var initialH = Math.Max(2, (rect.Bottom - rect.Top) & ~1);
            if (initialW < 64 || initialH < 64)
            {
                error = $"目標視窗尺寸過小 ({initialW}x{initialH})，無法建立視窗擷取。";
                return false;
            }

            D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out _d3dDevice,
                out _,
                out _d3dContext);

            if (_d3dDevice is null || _d3dContext is null)
            {
                error = "無法建立 Direct3D11 硬體裝置供 WGC 使用。";
                return false;
            }

            using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
            var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var winrtDevicePtr);
            if (hr != 0 || winrtDevicePtr == IntPtr.Zero)
            {
                error = $"CreateDirect3D11DeviceFromDXGIDevice 失敗 (HRESULT=0x{hr:X8})。";
                return false;
            }

            try
            {
                _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevicePtr);
            }
            finally
            {
                Marshal.Release(winrtDevicePtr);
            }

            var item = CreateCaptureItemForWindow(_hwnd, out error);
            if (item is null)
            {
                return false;
            }

            _poolSize = item.Size;
            _width = Math.Max(2, _poolSize.Width & ~1);
            _height = Math.Max(2, _poolSize.Height & ~1);
            if (_width < 64 || _height < 64)
            {
                _width = initialW;
                _height = initialH;
                _poolSize = new Windows.Graphics.SizeInt32(initialW, initialH);
            }

            _stagingWidth = _width;
            _stagingHeight = _height;
            _stagingTextures[0] = CreateStagingTexture(_width, _height);
            _stagingTextures[1] = CreateStagingTexture(_width, _height);
            _stagingWriteIndex = 0;
            _stagingReadReady = false;

            var frameBytes = _width * _height * 4;
            _frontFrame = WgcVideoPipe.CreateFrame(_width, _height);
            _backFrame = WgcVideoPipe.CreateFrame(_width, _height);
            _sendFrame = WgcVideoPipe.CreateFrame(_width, _height);

            var pipeName = $"owlrec_wgc_{Guid.NewGuid():N}";
            PipePath = $@"\\.\pipe\{pipeName}";
            var pipeBufferBytes = Math.Clamp(frameBytes * 2, 2 * 1024 * 1024, 96 * 1024 * 1024);
            _pipeServer = new NamedPipeServerStream(
                pipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                inBufferSize: 0,
                outBufferSize: pipeBufferBytes);

            item.Closed += (_, _) => CaptureStopped?.Invoke("目標遊戲視窗已關閉");

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                3,
                _poolSize);

            _framePool.FrameArrived += OnFrameArrived;
            _session = _framePool.CreateCaptureSession(item);

            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
            {
                try { _session.IsCursorCaptureEnabled = true; } catch { }
            }

            if (!TryStartBorderlessSession(
                    () => _session.IsBorderRequired = false,
                    () => _session.IsBorderRequired,
                    _session.StartCapture,
                    log))
            {
                error = BorderlessUnavailable;
                return false;
            }

            _pumpTask = PumpLoopAsync();
            return true;
        }
        catch (Exception ex)
        {
            error ??= $"WGC 初始化異常：{ex.Message}";
            return false;
        }
    }

    private ID3D11Texture2D CreateStagingTexture(int width, int height) =>
        _d3dDevice!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });

    private unsafe void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || _d3dDevice is null || _d3dContext is null ||
            _stagingTextures[0] is null || _stagingTextures[1] is null)
        {
            return;
        }

        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null) return;

            var nowTicks = Stopwatch.GetTimestamp();
            if (!TryConsumeCaptureSlot(nowTicks, _captureIntervalTicks, ref _nextCaptureTicks)) return;

            var contentSize = frame.ContentSize;
            if (NeedsFramePoolResize(_poolSize.Width, _poolSize.Height, contentSize.Width, contentSize.Height))
            {
                var nextW = Math.Max(2, contentSize.Width & ~1);
                var nextH = Math.Max(2, contentSize.Height & ~1);
                if (_winrtDevice is null) return;
                sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, contentSize);
                if (nextW != _stagingWidth || nextH != _stagingHeight)
                {
                    var next0 = CreateStagingTexture(nextW, nextH);
                    ID3D11Texture2D next1;
                    try { next1 = CreateStagingTexture(nextW, nextH); }
                    catch { next0.Dispose(); throw; }
                    _stagingTextures[0]?.Dispose();
                    _stagingTextures[1]?.Dispose();
                    _stagingTextures[0] = next0;
                    _stagingTextures[1] = next1;
                    _stagingWidth = nextW;
                    _stagingHeight = nextH;
                }
                _poolSize = contentSize;
                _stagingWriteIndex = 0;
                _stagingReadReady = false;
                return; // The acquired frame still belongs to the old pool geometry.
            }

            using var srcTex = TryGetD3D11TextureFromSurface(frame.Surface);
            if (srcTex is null) return;

            var srcDesc = srcTex.Description;
            var copyW = Math.Min(_stagingWidth, (int)srcDesc.Width);
            var copyH = Math.Min(_stagingHeight, (int)srcDesc.Height);
            if (copyW <= 0 || copyH <= 0) return;

            var writeTex = _stagingTextures[_stagingWriteIndex];
            if (writeTex is null) return;

            _d3dContext.CopySubresourceRegion(
                writeTex,
                0,
                0,
                0,
                0,
                srcTex,
                0,
                new Vortice.Mathematics.Box(0, 0, 0, copyW, copyH, 1));

            // Map the previous frame's completed staging texture to avoid stalling the GPU pipeline.
            var readIdx = _stagingReadReady ? 1 - _stagingWriteIndex : _stagingWriteIndex;
            var readTex = _stagingTextures[readIdx];
            if (readTex is null) return;

            var mapW = _stagingReadReady ? _stagingPrevCopyW : copyW;
            var mapH = _stagingReadReady ? _stagingPrevCopyH : copyH;
            _stagingPrevCopyW = copyW;
            _stagingPrevCopyH = copyH;
            _stagingWriteIndex = 1 - _stagingWriteIndex;
            _stagingReadReady = true;

            var targetBuf = _backFrame;
            if (targetBuf is null) return;

            var mapped = _d3dContext.Map(readTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var pipeStride = _width * 4;
                var drawW = Math.Min(_width, mapW);
                var drawH = Math.Min(_height, mapH);
                var drawBytes = drawW * 4;

                if (drawW < _width || drawH < _height)
                {
                    targetBuf.AsSpan(WgcVideoPipe.PrefixSize).Clear();
                }

                var srcBase = (byte*)mapped.DataPointer;
                fixed (byte* dstBase = &targetBuf[WgcVideoPipe.PrefixSize])
                {
                    if (mapped.RowPitch == pipeStride && drawW == _width)
                    {
                        var totalBytes = (long)drawH * pipeStride;
                        Buffer.MemoryCopy(srcBase, dstBase, targetBuf.Length - WgcVideoPipe.PrefixSize, totalBytes);
                    }
                    else
                    {
                        for (var y = 0; y < drawH; y++)
                        {
                            Buffer.MemoryCopy(
                                srcBase + (long)y * mapped.RowPitch,
                                dstBase + (long)y * pipeStride,
                                pipeStride,
                                drawBytes);
                        }
                    }
                }
            }
            finally
            {
                _d3dContext.Unmap(readTex, 0);
            }

            lock (_frameGate)
            {
                _backFrame = _frontFrame;
                _frontFrame = targetBuf;
                _frontVersion++;
            }
        }
        catch
        {
            // Ignore transient frame copy glitches.
        }
    }

    private async Task PumpLoopAsync()
    {
        if (_pipeServer is null) return;
        var token = _cts.Token;

        try
        {
            await _pipeServer.WaitForConnectionAsync(token).ConfigureAwait(false);
            await _pipeServer.WriteAsync(WgcVideoPipe.Header(_width, _height, _fps), token).ConfigureAwait(false);
            Volatile.Write(ref _outputStartedTicks, Stopwatch.GetTimestamp());
        }
        catch
        {
            return;
        }

        var intervalTicks = Stopwatch.Frequency / (double)_fps;
        var sw = Stopwatch.StartNew();
        long tick = 0;
        long lastSentMs = -1;

        while (!token.IsCancellationRequested && _pipeServer.IsConnected)
        {
            var elapsedMs = GetOutputElapsedMilliseconds();
            byte[]? frameToSend = null;
            lock (_frameGate)
            {
                if (_frontFrame is not null && WgcVideoPipe.ShouldSend(
                        elapsedMs, lastSentMs, _frontVersion != _sentVersion))
                {
                    if (_frontVersion != _sentVersion)
                    {
                        (_sendFrame, _frontFrame) = (_frontFrame, _sendFrame);
                        _sentVersion = _frontVersion;
                    }
                    frameToSend = _sendFrame;
                }
            }

            if (frameToSend is not null)
            {
                try
                {
                    WgcVideoPipe.Stamp(frameToSend, elapsedMs);
                    await _pipeServer.WriteAsync(frameToSend.AsMemory(), token).ConfigureAwait(false);
                    lastSentMs = elapsedMs;
                }
                catch
                {
                    break;
                }
            }

            tick++;
            var targetTicks = (long)(tick * intervalTicks);
            var remainingTicks = targetTicks - sw.ElapsedTicks;
            if (remainingTicks > 0)
            {
                var remainingMs = (int)(remainingTicks * 1000 / Stopwatch.Frequency);
                if (remainingMs >= 2)
                {
                    try
                    {
                        await Task.Delay(remainingMs - 1, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                if (!token.IsCancellationRequested && sw.ElapsedTicks < targetTicks)
                {
                    Thread.Sleep(0);
                }
            }
            else if (-remainingTicks > intervalTicks * 3)
            {
                // Resync pace if blocked briefly so bursts do not flood downstream.
                tick = (long)(sw.ElapsedTicks / intervalTicks);
            }
        }
    }

    private void DisposeSync()
    {
        _disposed = true;
        _cts.Cancel();
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        try { _winrtDevice?.Dispose(); } catch { }
        try { _stagingTextures[0]?.Dispose(); _stagingTextures[0] = null; } catch { }
        try { _stagingTextures[1]?.Dispose(); _stagingTextures[1] = null; } catch { }
        try { _d3dContext?.Dispose(); } catch { }
        try { _d3dDevice?.Dispose(); } catch { }
        try { _pipeServer?.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        DisposeSync();
        if (_pumpTask is not null)
        {
            try { await _pumpTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _cts.Dispose();
    }

    private static unsafe GraphicsCaptureItem? CreateCaptureItemForWindow(IntPtr hwnd, out string? error)
    {
        error = null;
        IntPtr hString = IntPtr.Zero;
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr itemPtr = IntPtr.Zero;

        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            var hr = WindowsCreateString(className, (uint)className.Length, out hString);
            if (hr != 0 || hString == IntPtr.Zero)
            {
                error = $"WindowsCreateString 失敗 (HRESULT=0x{hr:X8})。";
                return null;
            }

            var iidInterop = IidIGraphicsCaptureItemInterop;
            hr = RoGetActivationFactory(hString, ref iidInterop, out factoryPtr);
            if (hr != 0 || factoryPtr == IntPtr.Zero)
            {
                error = $"RoGetActivationFactory(IGraphicsCaptureItemInterop) 失敗 (HRESULT=0x{hr:X8})。";
                return null;
            }

            // IGraphicsCaptureItemInterop inherits IUnknown (slots 0..2); CreateForWindow is vtable slot 3.
            var vtable = *(IntPtr**)factoryPtr;
            var createForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[3];
            var iidItem = IidIGraphicsCaptureItem;
            hr = createForWindow(factoryPtr, hwnd, &iidItem, &itemPtr);
            if (hr != 0 || itemPtr == IntPtr.Zero)
            {
                error = $"CreateForWindow 失敗 (HRESULT=0x{hr:X8})。";
                return null;
            }

            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            if (hString != IntPtr.Zero) WindowsDeleteString(hString);
        }
    }

    private static unsafe ID3D11Texture2D? TryGetD3D11TextureFromSurface(IDirect3DSurface surface)
    {
        var surfacePtr = ((IWinRTObject)surface).NativeObject.ThisPtr;
        if (surfacePtr == IntPtr.Zero) return null;

        var iidAccess = IidIDirect3DDxgiInterfaceAccess;
        var hr = Marshal.QueryInterface(surfacePtr, ref iidAccess, out var accessPtr);
        if (hr != 0 || accessPtr == IntPtr.Zero) return null;

        try
        {
            // IDirect3DDxgiInterfaceAccess::GetInterface is vtable slot 3.
            var vtable = *(IntPtr**)accessPtr;
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[3];
            var iidTex = typeof(ID3D11Texture2D).GUID;
            IntPtr texPtr = IntPtr.Zero;
            hr = getInterface(accessPtr, &iidTex, &texPtr);
            if (hr != 0 || texPtr == IntPtr.Zero) return null;
            return new ID3D11Texture2D(texPtr);
        }
        finally
        {
            Marshal.Release(accessPtr);
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
