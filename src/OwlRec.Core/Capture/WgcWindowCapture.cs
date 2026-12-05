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
using WinRT;

namespace OwlRec.Core.Capture;

/// <summary>
/// Captures a specific game window via Windows.Graphics.Capture (WGC) and streams raw BGRA frames
/// into a Named Pipe consumed by FFmpeg when the user enables GameWindowWgc mode.
/// </summary>
public sealed class WgcWindowCapture : IAsyncDisposable
{
    private readonly IntPtr _hwnd;
    private readonly int _fps;
    private readonly CancellationTokenSource _cts = new();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private ID3D11Texture2D? _stagingTexture;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private NamedPipeServerStream? _pipeServer;
    private Task? _pumpTask;

    private readonly object _frameGate = new();
    private byte[]? _latestFrame;
    private int _width;
    private int _height;
    private bool _disposed;

    public string PipePath { get; private set; } = string.Empty;
    public int Width => _width;
    public int Height => _height;

    public event Action<string>? CaptureStopped;

    private WgcWindowCapture(IntPtr hwnd, int fps)
    {
        _hwnd = hwnd;
        _fps = Math.Clamp(fps, 15, 60);
    }

    public static WgcWindowCapture? TryStart(IntPtr hwnd, int fps)
    {
        if (hwnd == IntPtr.Zero || !GraphicsCaptureSession.IsSupported())
        {
            return null;
        }

        var instance = new WgcWindowCapture(hwnd, fps);
        return instance.Initialize() ? instance : null;
    }

    private bool Initialize()
    {
        try
        {
            if (!GetClientRect(_hwnd, out var rect))
            {
                return false;
            }

            _width = Math.Max(2, (rect.Right - rect.Left) & ~1);
            _height = Math.Max(2, (rect.Bottom - rect.Top) & ~1);
            if (_width < 64 || _height < 64)
            {
                return false;
            }

            D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0],
                out _d3dDevice,
                out _,
                out _d3dContext);

            if (_d3dDevice is null || _d3dContext is null)
            {
                return false;
            }

            using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
            var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var winrtDevicePtr);
            if (hr != 0 || winrtDevicePtr == IntPtr.Zero)
            {
                return false;
            }

            var winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevicePtr);
            Marshal.Release(winrtDevicePtr);

            var item = CreateCaptureItemForWindow(_hwnd);
            if (item is null)
            {
                return false;
            }

            _width = Math.Max(2, item.Size.Width & ~1);
            _height = Math.Max(2, item.Size.Height & ~1);

            _stagingTexture = _d3dDevice.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            });

            var pipeName = $"owlrec_wgc_{Guid.NewGuid():N}";
            PipePath = $@"\\.\pipe\{pipeName}";
            _pipeServer = new NamedPipeServerStream(
                pipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            item.Closed += (_, _) => CaptureStopped?.Invoke("目標遊戲視窗已關閉");

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                new Windows.Graphics.SizeInt32(_width, _height));

            _framePool.FrameArrived += OnFrameArrived;
            _session = _framePool.CreateCaptureSession(item);

            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
            {
                try { typeof(GraphicsCaptureSession).GetProperty("IsBorderRequired")?.SetValue(_session, false); } catch { }
            }

            _session.StartCapture();
            _pumpTask = Task.Factory.StartNew(PumpLoopAsync, TaskCreationOptions.LongRunning).Unwrap();
            return true;
        }
        catch
        {
            DisposeSync();
            return false;
        }
    }

    private unsafe void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || _d3dDevice is null || _d3dContext is null || _stagingTexture is null)
        {
            return;
        }

        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame is null) return;

            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var iid = typeof(ID3D11Texture2D).GUID;
            var texPtr = access.GetInterface(ref iid);
            if (texPtr == IntPtr.Zero) return;

            using var srcTex = new ID3D11Texture2D(texPtr);
            var copyW = Math.Min(_width, (int)srcTex.Description.Width);
            var copyH = Math.Min(_height, (int)srcTex.Description.Height);

            _d3dContext.CopySubresourceRegion(
                _stagingTexture,
                0,
                0,
                0,
                0,
                srcTex,
                0,
                new Vortice.Mathematics.Box(0, 0, 0, copyW, copyH, 1));

            var mapped = _d3dContext.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var rowBytes = _width * 4;
                var frameBytes = new byte[rowBytes * _height];
                var srcBase = (byte*)mapped.DataPointer;

                for (var y = 0; y < _height; y++)
                {
                    Marshal.Copy((IntPtr)(srcBase + (long)y * mapped.RowPitch), frameBytes, y * rowBytes, rowBytes);
                }

                lock (_frameGate)
                {
                    _latestFrame = frameBytes;
                }
            }
            finally
            {
                _d3dContext.Unmap(_stagingTexture, 0);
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
            await _pipeServer.WaitForConnectionAsync(token);
        }
        catch
        {
            return;
        }

        var intervalMs = 1000.0 / _fps;
        var sw = Stopwatch.StartNew();
        long tick = 0;
        var blankFrame = new byte[_width * _height * 4];

        while (!token.IsCancellationRequested && _pipeServer.IsConnected)
        {
            tick++;
            var targetMs = (long)(tick * intervalMs);
            var waitMs = targetMs - sw.ElapsedMilliseconds;
            if (waitMs > 1)
            {
                try
                {
                    await Task.Delay((int)waitMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            byte[] frameToSend;
            lock (_frameGate)
            {
                frameToSend = _latestFrame ?? blankFrame;
            }

            try
            {
                await _pipeServer.WriteAsync(frameToSend, token);
            }
            catch
            {
                break;
            }
        }
    }

    private void DisposeSync()
    {
        _disposed = true;
        _cts.Cancel();
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        try { _stagingTexture?.Dispose(); } catch { }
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

    private static GraphicsCaptureItem? CreateCaptureItemForWindow(IntPtr hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
        var ptr = interop.CreateForWindow(hwnd, ref iid);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    [ComImport]
    [System.Runtime.InteropServices.Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    [ComImport]
    [System.Runtime.InteropServices.Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface(ref Guid iid);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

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
