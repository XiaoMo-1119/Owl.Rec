using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using RectangleGeometry = System.Windows.Media.RectangleGeometry;

namespace OwlRec.App.Overlay;

public partial class MiniDashboardWindow : Window
{
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;

    private readonly DispatcherTimer _elapsedTimer;
    private DateTimeOffset _elapsedAnchorUtc = DateTimeOffset.UtcNow;
    private double _elapsedAnchorSeconds;
    private bool _hasPositionedForSession;
    private bool _pinnedTopmost;
    private string _language = "zh-TW";
    private string _lastHotkeySignature = string.Empty;

    public event Action? OpenMainRequested;
    public event Action? DismissRequested;
    public event Action<double, double>? PositionCommitted;

    public MiniDashboardWindow()
    {
        InitializeComponent();
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => RefreshElapsedText();
        Closed += (_, _) => _elapsedTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
    }

    private void OnCardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        CardContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            13,
            13);
    }

    internal void ResetSessionPosition()
    {
        _hasPositionedForSession = false;
    }

    internal void UpdateAndShow(
        RecorderStatusSnapshot status,
        AppSettings settings,
        DisplayMonitorBounds targetMonitor,
        IReadOnlyList<DisplayMonitorBounds> allMonitors)
    {
        _language = settings.Language switch
        {
            "zh-CN" => "zh-CN",
            "en" => "en",
            _ => "zh-TW"
        };

        ApplyLocalizedChrome();
        ApplyStatusContent(status, settings);

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var wasVisible = IsVisible;

        if (!_hasPositionedForSession && hwnd != IntPtr.Zero)
        {
            // Move hidden/repositioned HWND to target monitor first so WPF measures with its DPI.
            SetWindowPos(hwnd, IntPtr.Zero, targetMonitor.WorkLeft, targetMonitor.WorkTop, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            var content = (FrameworkElement)Content;
            content.Measure(new System.Windows.Size(Width, double.PositiveInfinity));
            var desiredHeightDip = Math.Max(180, content.DesiredSize.Height);

            if (SecondaryMonitorLayout.ComputeTopLeftPlacement(targetMonitor, Width, desiredHeightDip, marginDip: 16) is { } topLeftPos)
            {
                var saved = SecondaryMonitorLayout.ResolveSavedPlacement(
                    allMonitors,
                    settings.MiniDashboardLeft,
                    settings.MiniDashboardTop,
                    topLeftPos.Width,
                    topLeftPos.Height);

                var (x, y) = saved is { } s ? (s.X, s.Y) : (topLeftPos.X, topLeftPos.Y);
                SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                    SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }

            _hasPositionedForSession = true;
        }

        if (!wasVisible)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                Visibility = Visibility.Visible;
            }
            else
            {
                Show();
            }
        }

        if (!_elapsedTimer.IsEnabled)
        {
            _elapsedTimer.Start();
        }
    }

    public void HideDashboard()
    {
        _elapsedTimer.Stop();
        if (IsVisible)
        {
            Hide();
        }
        _hasPositionedForSession = false;
    }

    private void ApplyLocalizedChrome()
    {
        GameCaptionText.Text = _language switch
        {
            "zh-CN" => "当前游戏",
            "en" => "ACTIVE GAME",
            _ => "當前遊戲"
        };
        ElapsedCaptionText.Text = _language switch
        {
            "zh-CN" => "经过时间",
            "en" => "ELAPSED",
            _ => "經過時間"
        };
        HotkeysCaptionText.Text = _language switch
        {
            "zh-CN" => "快捷键提醒",
            "en" => "HOTKEYS",
            _ => "快捷鍵提醒"
        };
        PinBtn.ToolTip = _language switch
        {
            "zh-CN" => _pinnedTopmost ? "取消置顶" : "置顶于最前",
            "en" => _pinnedTopmost ? "Unpin from top" : "Pin on top",
            _ => _pinnedTopmost ? "取消最上層顯示" : "固定在最上層"
        };
        OpenMainBtn.ToolTip = _language switch
        {
            "zh-CN" => "打开 Owl.Rec 主窗口",
            "en" => "Open Owl.Rec main window",
            _ => "開啟 Owl.Rec 主視窗"
        };
        MinimizeBtn.ToolTip = _language switch
        {
            "zh-CN" => "最小化",
            "en" => "Minimize",
            _ => "最小化"
        };
        DismissBtn.ToolTip = _language switch
        {
            "zh-CN" => "本次录制隐藏面板",
            "en" => "Hide for this recording",
            _ => "本次錄影暫時隱藏"
        };
    }

    private void ApplyStatusContent(RecorderStatusSnapshot status, AppSettings settings)
    {
        var resLabel = settings.Resolution switch
        {
            VideoResolutionPreset.Native => _language switch
            {
                "zh-CN" => "原生",
                "en" => "Native",
                _ => "原生"
            },
            VideoResolutionPreset.P720 => "720p",
            VideoResolutionPreset.P1440 => "1440p",
            VideoResolutionPreset.P2160 => "2160p",
            _ => "1080p"
        };
        QualityBadgeText.Text = $"{resLabel} {settings.Fps}FPS";
        var gameName = !string.IsNullOrWhiteSpace(status.ActiveGameName)
            ? status.ActiveGameName
            : (_language switch
            {
                "zh-CN" => "屏幕录制",
                "en" => "Screen Recording",
                _ => "螢幕錄影"
            });
        GameNameText.Text = gameName;

        var (modeLabel, statusSubtitle, accentHex) = ResolveModePresentation(status);
        ModeBadgeText.Text = modeLabel;
        ModeCaptionText.Text = statusSubtitle;

        var accent = (Color)ColorConverter.ConvertFromString(accentHex);
        AccentBar.Background = new SolidColorBrush(accent);
        StatusDot.Fill = new SolidColorBrush(accent);
        LogoShadow.Color = accent;
        ModeBadgeText.Foreground = new SolidColorBrush(accent);
        ModeBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(34, accent.R, accent.G, accent.B));
        ModeBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B));
        CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
        BottomNeonHairline.Background = new SolidColorBrush(Color.FromArgb(153, accent.R, accent.G, accent.B));

        _elapsedAnchorUtc = DateTimeOffset.UtcNow;
        _elapsedAnchorSeconds = Math.Max(0, status.RecordingElapsedSeconds);
        RefreshElapsedText();

        RebuildHotkeysIfChanged(status, settings);
    }

    private (string ModeLabel, string Subtitle, string AccentHex) ResolveModePresentation(RecorderStatusSnapshot status)
    {
        if (status.IsManualRecording && status.RecordingMode == RecordingMode.FullMatch)
        {
            return _language switch
            {
                "zh-CN" => ("手动录制", "手动全程录制中", "#F03A38"),
                "en" => ("Manual Rec", "Manual recording active", "#F03A38"),
                _ => ("手動錄影", "手動全程錄影中", "#F03A38")
            };
        }

        return status.RecordingMode switch
        {
            RecordingMode.ReplayBufferAndHighlights => _language switch
            {
                "zh-CN" => ("精华模式", "自动事件侦测待命中", "#82DBF7"),
                "en" => ("Highlights", "Auto-event detection ready", "#82DBF7"),
                _ => ("精華模式", "自動事件偵測待命中", "#82DBF7")
            },
            RecordingMode.FullMatch => _language switch
            {
                "zh-CN" => ("仅限对局", "对局全程录制中", "#A6B0F2"),
                "en" => ("Match Only", "Full-match recording active", "#A6B0F2"),
                _ => ("僅限對局", "對局全程錄影中", "#A6B0F2")
            },
            RecordingMode.FullGame => _language switch
            {
                "zh-CN" => ("完整游戏", "整场游戏录制中", "#DECCFB"),
                "en" => ("Full Game", "Full-game recording active", "#DECCFB"),
                _ => ("完整遊戲", "整場遊戲錄影中", "#DECCFB")
            },
            _ => _language switch
            {
                "zh-CN" => ("待机录制", "回放缓冲运行中", "#FFD47D"),
                "en" => ("Standby", "Replay buffer running", "#FFD47D"),
                _ => ("待機錄影", "重播緩衝運行中", "#FFD47D")
            }
        };
    }

    private void RefreshElapsedText()
    {
        var elapsed = _elapsedAnchorSeconds + Math.Max(0, (DateTimeOffset.UtcNow - _elapsedAnchorUtc).TotalSeconds);
        ElapsedTimeText.Text = SecondaryMonitorLayout.FormatElapsed(elapsed);
    }

    private void RebuildHotkeysIfChanged(RecorderStatusSnapshot status, AppSettings settings)
    {
        var isFullOrManual = status.IsManualRecording ||
                             status.RecordingMode is RecordingMode.FullMatch or RecordingMode.FullGame;
        var saveCombo = string.IsNullOrWhiteSpace(settings.Hotkeys.SaveReplay) ? "F8" : settings.Hotkeys.SaveReplay;
        var toggleCombo = string.IsNullOrWhiteSpace(settings.Hotkeys.ToggleRecording) ? "Ctrl+F4" : settings.Hotkeys.ToggleRecording;
        var showTftPlanner = string.Equals(status.ActiveGameId, "tft", StringComparison.OrdinalIgnoreCase) &&
                             DesktopPlannerShortcut.TryParse(settings.TftDesktopPlannerShortcut, out _);
        var tftCombo = showTftPlanner ? DesktopPlannerShortcut.Normalize(settings.TftDesktopPlannerShortcut) : string.Empty;

        var sig = $"{_language}|{isFullOrManual}|{saveCombo}|{toggleCombo}|{tftCombo}";
        if (string.Equals(sig, _lastHotkeySignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastHotkeySignature = sig;

        HotkeysListPanel.Children.Clear();

        var saveAction = _language switch
        {
            "zh-CN" => isFullOrManual ? "添加时间轴书签" : "保存回放 / 添加书签",
            "en" => isFullOrManual ? "Add timeline bookmark" : "Save replay / bookmark",
            _ => isFullOrManual ? "新增時間軸書籤" : "儲存重播 / 新增書籤"
        };
        AddHotkeyRow(saveAction, saveCombo, "#FFD47D");

        var toggleAction = _language switch
        {
            "zh-CN" => status.IsManualRecording ? "停止手动录制" : "开始 / 停止手动录制",
            "en" => status.IsManualRecording ? "Stop manual recording" : "Start / stop recording",
            _ => status.IsManualRecording ? "停止手動錄影" : "開始 / 停止手動錄影"
        };
        AddHotkeyRow(toggleAction, toggleCombo, "#82DBF7");

        if (showTftPlanner)
        {
            var tftAction = _language switch
            {
                "zh-CN" => "云顶阵容助手",
                "en" => "TFT Comp Planner",
                _ => "戰棋陣容助手"
            };
            AddHotkeyRow(tftAction, tftCombo, "#DECCFB");
        }
    }

    private void AddHotkeyRow(string label, string shortcut, string keyHex)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var desc = new TextBlock
        {
            Text = label,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Microsoft JhengHei UI, Microsoft YaHei UI, Meiryo UI"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(210, 218, 234)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(desc, 0);

        var keyColor = (Color)ColorConverter.ConvertFromString(keyHex);
        var keyCap = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(26, keyColor.R, keyColor.G, keyColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(95, keyColor.R, keyColor.G, keyColor.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = shortcut,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(keyColor)
            }
        };
        Grid.SetColumn(keyCap, 1);

        row.Children.Add(desc);
        row.Children.Add(keyCap);
        HotkeysListPanel.Children.Add(row);
    }

    private void OnSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            var current = dep;
            while (current is not null)
            {
                if (current is System.Windows.Controls.Primitives.ButtonBase)
                {
                    return;
                }
                current = VisualTreeHelper.GetParent(current);
            }
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        if (GetWindowRect(hwnd, out var rect))
        {
            _hasPositionedForSession = true;
            PositionCommitted?.Invoke(rect.Left, rect.Top);
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _pinnedTopmost = !_pinnedTopmost;
        Topmost = _pinnedTopmost;
        PinBtn.Opacity = _pinnedTopmost ? 1.0 : 0.72;
        PinBtnText.Foreground = new SolidColorBrush(_pinnedTopmost
            ? Color.FromRgb(130, 219, 247)
            : Color.FromRgb(180, 190, 212));
        ApplyLocalizedChrome();
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e) => OpenMainRequested?.Invoke();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnDismissClick(object sender, RoutedEventArgs e) => DismissRequested?.Invoke();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
}
