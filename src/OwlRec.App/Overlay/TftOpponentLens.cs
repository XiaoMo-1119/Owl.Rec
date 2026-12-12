using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using OwlRec.App.Services;

namespace OwlRec.App.Overlay;

// Mirror only the game's own roster. DWM keeps pixels in the compositor.
internal sealed class TftOpponentLens
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private bool _pinned;
    private int _previousCount;
    private long _nextSample;
    private nint _window, _thumbnail, _game;
    private (int X, int Y, int Width, int Height) _bounds;

    internal TftOpponentLens() => _timer.Tick += (_, _) => Tick();

    internal void SetEnabled(bool enabled, bool pinned = false)
    {
        _pinned = pinned;
        _timer.IsEnabled = enabled;
        if (!enabled) Hide();
    }

    private void Tick()
    {
        var game = GetForegroundWindow();
        Point origin = default;
        if (game == 0 || (!_pinned && (GetAsyncKeyState(0x12) >= 0 || GetAsyncKeyState(0x4D) >= 0 ||
            GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x10) < 0)) ||
            !GetClientRect(game, out var rect) || !ClientToScreen(game, ref origin) ||
            rect.Bottom < 480 || rect.Right < rect.Bottom)
        {
            Hide();
            return;
        }
        var bounds = (origin.X, origin.Y, rect.Right, rect.Bottom);
        if (_game == game && _bounds == bounds)
        {
            UpdateCaption();
            return;
        }
        Hide();
        if (!DesktopForegroundScope.IsPlannerGameForeground("tft", true) || GetForegroundWindow() != game) return;

        // WS_EX_NOACTIVATE | TOOLWINDOW | LAYERED | TRANSPARENT. Ignore mouse input.
        const uint styles = 0x08000000 | 0x80 | 0x80000 | 0x20;
        const uint popup = 0x80000000;
        var h = rect.Bottom;
        var w = rect.Right;
        var width = h * 375 / 1000;
        var height = h * 850 / 1000;
        var header = Math.Max(26, h / 30);
        _window = CreateWindowExW(styles, "STATIC", "", popup | 1, origin.X + h / 40,
            origin.Y + (h - height) / 2 - header, width, height + header, 0, 0, 0, 0);
        if (_window == 0 || !SetLayeredWindowAttributes(_window, 0, 255, 2) ||
            DwmRegisterThumbnail(_window, game, out _thumbnail) != 0)
        {
            Hide();
            return;
        }
        var properties = new ThumbnailProperties
        {
            Flags = 0x1F, Destination = new Rect { Top = header, Right = width, Bottom = height + header },
            Source = new Rect { Left = w - h * 300 / 1080, Top = h * 150 / 1080, Right = w, Bottom = h * 830 / 1080 },
            Opacity = 255, Visible = 1, ClientOnly = 1
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref properties) != 0 || GetForegroundWindow() != game ||
            !SetWindowPos(_window, -1, 0, 0, 0, 0, 0x53)) // topmost, show without focus, no move/resize
        {
            Hide();
            return;
        }
        _game = game;
        _bounds = bounds;
        UpdateCaption();
    }

    private void UpdateCaption()
    {
        if (Environment.TickCount64 < _nextSample) return;
        _nextSample = Environment.TickCount64 + 300;
        var (x, y, w, h) = _bounds;
        int count = 0;
        if (GetForegroundWindow() != _game) { Hide(); return; }
        try
        {
            int Scale(int px) => (int)Math.Round(px * h / 1080d);
            using var strip = new Bitmap(Scale(18), Scale(660));
            using (var g = Graphics.FromImage(strip))
                g.CopyFromScreen(x + w - Scale(89), y + Scale(206), 0, 0, strip.Size);
            using var normalized = new Bitmap(strip, TftCandidateMarkers.Width, TftCandidateMarkers.Height);
            count = TftCandidateMarkers.Count((col, row) =>
            {
                var c = normalized.GetPixel(col, row);
                return c.R >= 145 && c.G >= 145 && c.B >= 125 && Math.Abs(c.R - c.G) < 45;
            });
        }
        catch (System.ComponentModel.Win32Exception) { /* Keep the mirror without a count. */ }
        catch (ExternalException) { }
        if (GetForegroundWindow() != _game) { Hide(); return; }
        SetWindowTextW(_window, TftCandidateMarkers.Caption(_previousCount, count));
        _previousCount = count;
    }

    private void Hide()
    {
        _previousCount = 0;
        _nextSample = 0;
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        if (_window != 0) DestroyWindow(_window);
        _thumbnail = _window = _game = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public Rect Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte opacity, uint flags);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("dwmapi")] private static extern int DwmRegisterThumbnail(nint dest, nint source, out nint thumbnail);
    [DllImport("dwmapi")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
    [DllImport("dwmapi")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
