using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace OwlRec.App.Overlay;

public partial class TrayMenuWindow : Window
{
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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            // Enable Win11 Acrylic blurred backdrop where available
            var backdrop = 3; // DWMSBT_TRANSIENTWINDOW
            DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int));
        }
        catch { }
    }

    public void UpdateState(
        string language,
        string statusLabel,
        bool isRecording,
        bool isManualRecording,
        int replaySeconds)
    {
        StatusText.Text = statusLabel;
        StatusDot.Fill = new SolidColorBrush(
            isRecording
                ? System.Windows.Media.Color.FromRgb(240, 58, 56)
                : System.Windows.Media.Color.FromRgb(104, 107, 110));

        OpenText.Text = language switch
        {
            "zh-CN" => "打开 OWLREC",
            "en" => "Open OWLREC",
            _ => "開啟 OWLREC"
        };
        SettingsText.Text = language switch
        {
            "zh-CN" => "设置",
            "en" => "Settings",
            _ => "設定"
        };
        SaveReplayText.Text = language switch
        {
            "zh-CN" => $"保存前 {replaySeconds} 秒回放",
            "en" => $"Save Last {replaySeconds}s Replay",
            _ => $"儲存前 {replaySeconds} 秒重播"
        };
        ToggleRecText.Text = language switch
        {
            "zh-CN" => isManualRecording ? "停止手动录制" : "开始手动录制",
            "en" => isManualRecording ? "Stop Recording" : "Start Manual Recording",
            _ => isManualRecording ? "停止目前錄影" : "開始手動錄影"
        };
        ExitText.Text = language switch
        {
            "zh-CN" => "结束 OWLREC",
            "en" => "Exit OWLREC",
            _ => "結束 OWLREC"
        };
    }

    public void ShowAtCursor()
    {
        UpdateLayout();
        if (!GetCursorPos(out var pt)) return;

        var src = PresentationSource.FromVisual(this);
        var scaleX = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        var scaleY = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        var cursorX = pt.X * scaleX;
        var cursorY = pt.Y * scaleY;

        var menuW = ActualWidth > 0 ? ActualWidth : Width;
        var menuH = ActualHeight > 0 ? ActualHeight : 235;
        var work = SystemParameters.WorkArea;

        var left = Math.Clamp(cursorX - menuW + 24, work.Left + 6, work.Right - menuW - 6);
        var top = cursorY - menuH - 4;
        if (top < work.Top + 6)
        {
            top = Math.Min(cursorY + 6, work.Bottom - menuH - 6);
        }

        Left = left;
        Top = top;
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

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
