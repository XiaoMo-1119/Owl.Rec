using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OwlRec.App.Overlay;

public partial class ModePickerWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    public ModePickerWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private void OnCardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        CardContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            13,
            13);
    }

    public void ShowPrompt(string gameName, bool supportsAutoEvents, string language)
    {
        GameTitleText.Text = gameName;
        PromptHintText.Text = language switch
        {
            "zh-CN" => "首次检测到此游戏，请按快捷键选择录制模式（选择前不会自动消失）",
            "en" => "First time detecting this game — press a shortcut below to choose its recording mode",
            _ => "首次偵測到此遊戲，請按快捷鍵選擇錄影模式（選擇前不會自動消失）"
        };

        Opt1Text.Text = language switch
        {
            "zh-CN" => "重播 + 事件精华",
            "en" => "Replay + Auto Highlights",
            _ => "重播 + 事件精華"
        };
        Opt1UnsupportedText.Text = language switch
        {
            "zh-CN" => "暂不支持",
            "en" => "Unsupported",
            _ => "暫不支援"
        };
        Opt2Text.Text = language switch
        {
            "zh-CN" => "整场对局录制",
            "en" => "Full Match Recording",
            _ => "整場對局錄影"
        };
        Opt3Text.Text = language switch
        {
            "zh-CN" => "仅手动录制",
            "en" => "Manual Only",
            _ => "僅手動錄影"
        };
        Opt4Text.Text = language switch
        {
            "zh-CN" => "停用",
            "en" => "Disabled",
            _ => "停用"
        };

        Opt1Border.Opacity = supportsAutoEvents ? 1.0 : 0.42;
        Opt1UnsupportedBadge.Visibility = supportsAutoEvents ? Visibility.Collapsed : Visibility.Visible;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 16;

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Show();
        UpdateLayout();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    public void HidePrompt()
    {
        if (!IsVisible) return;
        var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => Hide();
        BeginAnimation(OpacityProperty, fadeOut);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
