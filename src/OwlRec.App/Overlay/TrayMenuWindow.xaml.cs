using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace OwlRec.App.Overlay;

public partial class TrayMenuWindow : Window
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint MoveWindowOnly = 0x0001 | 0x0004 | 0x0010; // NOSIZE | NOZORDER | NOACTIVATE

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? SaveReplayRequested;
    public event Action? ToggleRecordingRequested;
    public event Action? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => SafeHide();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) SafeHide();
        };
    }

    public void UpdateState(
        string language,
        string statusLabel,
        OwlRec.Core.Models.RecorderState state,
        OwlRec.Core.Models.RecordingMode recordingMode,
        bool isManualRecording)
    {
        var isRecording = state is OwlRec.Core.Models.RecorderState.Buffering or OwlRec.Core.Models.RecorderState.RecordingMatch;
        var isFullMatchOrScreen = isManualRecording || (state == OwlRec.Core.Models.RecorderState.RecordingMatch &&
            recordingMode is OwlRec.Core.Models.RecordingMode.FullMatch or OwlRec.Core.Models.RecordingMode.FullGame);
        StatusText.Text = statusLabel;
        StatusDot.Fill = new SolidColorBrush(
            state == OwlRec.Core.Models.RecorderState.RecordingMatch
                ? System.Windows.Media.Color.FromRgb(240, 58, 56)
                : state == OwlRec.Core.Models.RecorderState.Buffering
                ? System.Windows.Media.Color.FromRgb(74, 201, 126)
                : System.Windows.Media.Color.FromRgb(104, 107, 110));

        OpenText.Text = language switch
        {
            "zh-CN" => "打开 Owl.Rec",
            "en" => "Open Owl.Rec",
            _ => "開啟 Owl.Rec"
        };
        SettingsText.Text = language switch
        {
            "zh-CN" => "设置",
            "en" => "Settings",
            _ => "設定"
        };
        SaveReplayText.Text = language switch
        {
            "zh-CN" => !isRecording
                ? "启动待机录制"
                : isFullMatchOrScreen ? "新增时间轴书签" : "保存精彩回放",
            "en" => !isRecording
                ? "Start Standby Recording"
                : isFullMatchOrScreen ? "Add Bookmark" : "Save Replay",
            _ => !isRecording
                ? "啟動待機錄影"
                : isFullMatchOrScreen ? "新增時間軸書籤" : "儲存精彩重播"
        };
        ToggleRecText.Text = language switch
        {
            "zh-CN" => isManualRecording ? "停止屏幕录制" : isRecording ? "停止当前录制" : "开始屏幕录制",
            "en" => isManualRecording ? "Stop Screen Recording" : isRecording ? "Stop Recording" : "Start Screen Recording",
            _ => isManualRecording ? "停止螢幕錄影" : isRecording ? "停止目前錄影" : "開始螢幕錄影"
        };
        ExitText.Text = language switch
        {
            "zh-CN" => "结束 Owl.Rec",
            "en" => "Exit Owl.Rec",
            _ => "結束 Owl.Rec"
        };
    }

    public void ShowAtCursor()
    {
        if (!GetCursorPos(out var pt)) return;

        var monitor = MonitorFromPoint(pt, MonitorDefaultToNearest);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var work = info.Work;
        // Move the hidden HWND first so WPF uses the cursor monitor's DPI for measurement.
        SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, 0, 0, MoveWindowOnly);
        var fromDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var cursor = fromDevice.Transform(new System.Windows.Point(pt.X - work.Left, pt.Y - work.Top));
        var workSize = fromDevice.Transform(new Vector(work.Right - work.Left, work.Bottom - work.Top));

        var content = (FrameworkElement)Content;
        content.Measure(new System.Windows.Size(Width, double.PositiveInfinity));
        var menuHeight = content.DesiredSize.Height;
        var left = Math.Clamp(cursor.X - Width + 24, 6, Math.Max(6, workSize.X - Width - 6));
        var maxTop = Math.Max(6, workSize.Y - menuHeight - 6);
        var top = cursor.Y - menuHeight - 4;
        if (top < 6)
        {
            top = cursor.Y + 6;
        }
        top = Math.Clamp(top, 6, maxTop);

        var toDevice = fromDevice;
        toDevice.Invert();
        var position = toDevice.Transform(new System.Windows.Point(left, top));
        SetWindowPos(hwnd, IntPtr.Zero, work.Left + (int)Math.Round(position.X), work.Top + (int)Math.Round(position.Y), 0, 0, MoveWindowOnly);
        Show();
        Activate();
        Focus();
    }

    private void SafeHide()
    {
        if (IsVisible) Hide();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        SafeHide();
        OpenRequested?.Invoke();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        SafeHide();
        SettingsRequested?.Invoke();
    }

    private void OnSaveReplayClick(object sender, RoutedEventArgs e)
    {
        SafeHide();
        SaveReplayRequested?.Invoke();
    }

    private void OnToggleRecClick(object sender, RoutedEventArgs e)
    {
        SafeHide();
        ToggleRecordingRequested?.Invoke();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        SafeHide();
        ExitRequested?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
