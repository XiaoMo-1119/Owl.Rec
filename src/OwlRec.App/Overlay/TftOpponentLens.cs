using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using OwlRec.App.Services;

namespace OwlRec.App.Overlay;

// Render only small badges beside the game's existing candidate icons.
internal sealed class TftOpponentLens
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private bool _pinned;
    private int[] _previous = [];
    private Window? _overlay;
    private readonly Canvas _badges = new() { Width = 54, Height = TftCandidateMarkers.Height };
    private long _nextSample;
    private nint _game;
    private (int X, int Y, int Width, int Height) _bounds;

    internal TftOpponentLens() => _timer.Tick += (_, _) => Tick();

    internal void SetEnabled(bool enabled, bool pinned = false)
    {
        _pinned = pinned;
        _timer.IsEnabled = enabled;
        if (enabled) return;
        Hide();
        if (_overlay is not null)
        {
            ((Viewbox)_overlay.Content).Child = null;
            _overlay.Close();
            _overlay = null;
        }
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
            UpdateBadges();
            return;
        }
        Hide();
        if (!DesktopForegroundScope.IsPlannerGameForeground("tft", true) || GetForegroundWindow() != game) return;

        _game = game;
        _bounds = bounds;
        UpdateBadges();
    }

    private void UpdateBadges()
    {
        if (Environment.TickCount64 < _nextSample) return;
        _nextSample = Environment.TickCount64 + 180;
        var (x, y, w, h) = _bounds;
        int[] centers;
        if (GetForegroundWindow() != _game) { Hide(); return; }
        try
        {
            int Scale(int px) => (int)Math.Round(px * h / 1080d);
            using var strip = new Bitmap(Scale(18), Scale(660));
            using (var g = Graphics.FromImage(strip))
                g.CopyFromScreen(x + w - Scale(89), y + Scale(206), 0, 0, strip.Size);
            using var normalized = new Bitmap(strip, TftCandidateMarkers.Width, TftCandidateMarkers.Height);
            centers = TftCandidateMarkers.FindCenters((col, row) =>
            {
                var c = normalized.GetPixel(col, row);
                return c.R >= 145 && c.G >= 145 && c.B >= 125 && Math.Abs(c.R - c.G) < 45;
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException or ArgumentException)
        {
            Hide();
            return;
        }
        if (GetForegroundWindow() != _game) { Hide(); return; }
        var caption = TftCandidateMarkers.Caption(_previous, centers);
        _previous = centers;
        if (caption.Length == 0)
        {
            _overlay?.Hide();
            return;
        }
        if (_overlay?.IsVisible == true) return;

        _badges.Children.Clear();
        foreach (var center in centers)
        {
            var badge = new Border
            {
                Width = 54, Height = 19, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(232, 9, 23, 34)),
                Child = new TextBlock
                {
                    Text = caption, FontSize = 13, FontFamily = new FontFamily("Segoe UI"),
                    Foreground = new SolidColorBrush(Color.FromRgb(133, 239, 213)),
                    FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetTop(badge, center - 9);
            _badges.Children.Add(badge);
        }
        int Pixels(int reference) => (int)Math.Round(reference * h / 1080d);
        _overlay ??= CreateOverlay();
        var hwnd = new WindowInteropHelper(_overlay).EnsureHandle();
        // Below the player's name, ending 7px before the sampled strip at 1080p.
        // Never read our own text as evidence. Use physical pixels across monitors.
        if (!SetWindowPos(hwnd, -1, x + w - Pixels(150), y + Pixels(217),
                Pixels(54), Pixels(TftCandidateMarkers.Height), 0x10) || GetForegroundWindow() != _game)
        {
            Hide();
            return;
        }
        _overlay.Show();
    }

    private Window CreateOverlay()
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Focusable = false, IsHitTestVisible = false, AllowsTransparency = true,
            Width = _badges.Width, Height = _badges.Height, Background = Brushes.Transparent,
            Content = new Viewbox { Stretch = Stretch.Fill, Child = _badges }
        };
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            const int exStyle = -20, noActivate = 0x08000000, toolWindow = 0x80, transparent = 0x20;
            SetWindowLongW(hwnd, exStyle, GetWindowLongW(hwnd, exStyle) | noActivate | toolWindow | transparent);
        };
        return window;
    }

    private void Hide()
    {
        _previous = [];
        _nextSample = 0;
        _game = 0;
        if (_overlay?.IsVisible == true) _overlay.Hide();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] private static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
}
