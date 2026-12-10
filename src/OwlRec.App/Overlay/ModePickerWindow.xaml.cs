using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace OwlRec.App.Overlay;

public partial class ModePickerWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private bool _supportsAutoEvents;
    private bool _supportsMatchBoundaries;
    private bool _supportsFullGame;
    private string _language = "zh-TW";
    private int? _selectedChoice;
    private int? _hoveredChoice;
    private bool _hoverConfirm;
    private HwndSource? _hwndSource;

    public int? SelectedChoice => _selectedChoice;

    public event Action<int>? OptionClicked;
    public event Action? ConfirmClicked;

    public ModePickerWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProcHook);
    }

    protected override void OnClosed(EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProcHook);
        _hwndSource = null;
        base.OnClosed(e);
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)MA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    private void OnCardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        CardContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            13,
            13);
    }

    public void ShowPrompt(string gameName, bool supportsAutoEvents, bool supportsMatchBoundaries, string language, bool supportsFullGame = true, bool allowManualReplayBuffer = false, bool hideHighlights = false)
    {
        _supportsAutoEvents = !hideHighlights && (supportsAutoEvents || allowManualReplayBuffer);
        Opt1Border.Visibility = hideHighlights ? Visibility.Collapsed : Visibility.Visible;
        _supportsMatchBoundaries = supportsMatchBoundaries;
        _supportsFullGame = supportsFullGame;
        _language = language;
        _selectedChoice = null;

        GameTitleText.Text = gameName;
        PromptHintText.Text = language switch
        {
            "zh-CN" => "点击选项或按 Ctrl+1~5，再按 Ctrl+Enter 确认",
            "en" => "Click a mode or press Ctrl+1–5, then confirm with Ctrl+Enter",
            _ => "點選模式或按 Ctrl+1～5，再按 Ctrl+Enter 確認"
        };

        if (hideHighlights)
        {
            PromptHintText.Text = language switch
            {
                "zh-CN" => "点击模式，或按 Ctrl+2～5，再用 Ctrl+Enter 确认",
                "en" => "Click a mode or press Ctrl+2–5, then confirm with Ctrl+Enter",
                _ => "點選模式或按 Ctrl+2～5，再按 Ctrl+Enter 確認"
            };
        }


        Opt1Text.Text = language switch
        {
            "zh-CN" => "精华模式",
            "en" => "Highlights Mode",
            _ => "精華模式"
        };
        var unsupportedText = language switch
        {
            "zh-CN" => "暂不支持",
            "en" => "Unsupported",
            _ => "暫不支援"
        };
        Opt1UnsupportedText.Text = unsupportedText;
        Opt2UnsupportedText.Text = language switch
        {
            "zh-CN" => "无对局边界",
            "en" => "No match detect",
            _ => "無對局偵測"
        };
        Opt2Text.Text = language switch
        {
            "zh-CN" => "仅限对局",
            "en" => "Match Only",
            _ => "僅限對局"
        };
        Opt3Text.Text = language switch
        {
            "zh-CN" => "完整游戏",
            "en" => "Full Game",
            _ => "完整遊戲"
        };
        Opt3UnsupportedText.Text = language switch
        {
            "zh-CN" => "云顶之弈不支持",
            "en" => "Not supported in TFT",
            _ => "戰棋不支援"
        };
        Opt4Text.Text = language switch
        {
            "zh-CN" => "仅手动录制",
            "en" => "Manual Only",
            _ => "僅手動錄影"
        };
        Opt5Text.Text = language switch
        {
            "zh-CN" => "停用",
            "en" => "Disabled",
            _ => "停用"
        };

        var selectedLabel = language switch
        {
            "zh-CN" => "✓ 已选择",
            "en" => "✓ Selected",
            _ => "✓ 已選擇"
        };
        Opt1SelectedText.Text = selectedLabel;
        Opt2SelectedText.Text = selectedLabel;
        Opt3SelectedText.Text = selectedLabel;
        Opt4SelectedText.Text = selectedLabel;
        Opt5SelectedText.Text = selectedLabel;

        _hoveredChoice = null;
        _hoverConfirm = false;
        Opt1Border.Opacity = _supportsAutoEvents ? 1.0 : 0.42;
        Opt1Border.Cursor = _supportsAutoEvents ? Cursors.Hand : Cursors.Arrow;
        Opt1UnsupportedBadge.Visibility = _supportsAutoEvents ? Visibility.Collapsed : Visibility.Visible;

        Opt2Border.Opacity = _supportsMatchBoundaries ? 1.0 : 0.42;
        Opt2Border.Cursor = _supportsMatchBoundaries ? Cursors.Hand : Cursors.Arrow;
        Opt2UnsupportedBadge.Visibility = _supportsMatchBoundaries ? Visibility.Collapsed : Visibility.Visible;

        Opt3Border.Opacity = _supportsFullGame ? 1.0 : 0.58;
        Opt3Border.Cursor = _supportsFullGame ? Cursors.Hand : Cursors.Arrow;
        Opt3UnsupportedBadge.Visibility = _supportsFullGame ? Visibility.Collapsed : Visibility.Visible;

        RefreshSelectionVisuals();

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

    public bool SelectChoice(int choice)
    {
        if (!IsVisible) return false;
        if (choice is < 1 or > 5) return false;
        if (choice == 1 && !_supportsAutoEvents) return false;
        if (choice == 2 && !_supportsMatchBoundaries) return false;
        if (choice == 3 && !_supportsFullGame) return false;

        _selectedChoice = choice;
        RefreshSelectionVisuals();
        UpdateLayout();
        return true;
    }

    public void NudgeSelectionRequired()
    {
        if (!IsVisible) return;
        ConfirmBarBorder.BorderBrush = CreateBrush(0xE0, 0xFF, 0xD4, 0x7D);
        ConfirmBarBorder.Background = CreateBrush(0x28, 0xFF, 0xD4, 0x7D);
        ConfirmActionText.Foreground = CreateBrush(0xFF, 0xFE, 0xF3, 0xC7);
        ConfirmActionText.Text = _language switch
        {
            "zh-CN" => "请先按 Ctrl+1~5 或鼠标点击选择一个模式，再确认！",
            "en" => "Press Ctrl+1~5 or click a mode first before confirming!",
            _ => "請先按 Ctrl+1~5 或滑鼠點擊選擇模式後再確認！"
        };
    }

    private void OnOptionClick(object sender, MouseButtonEventArgs e)
    {
        if (!IsVisible) return;
        if (sender is FrameworkElement fe && int.TryParse(fe.Tag?.ToString(), out var choice))
        {
            e.Handled = true;
            if (SelectChoice(choice))
            {
                OptionClicked?.Invoke(choice);
            }
        }
    }

    private void OnOptionMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!IsVisible) return;
        if (sender is FrameworkElement fe && int.TryParse(fe.Tag?.ToString(), out var choice))
        {
            if (choice == 1 && !_supportsAutoEvents) return;
            if (choice == 2 && !_supportsMatchBoundaries) return;
            if (choice == 3 && !_supportsFullGame) return;
            _hoveredChoice = choice;
            RefreshSelectionVisuals();
        }
    }

    private void OnOptionMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && int.TryParse(fe.Tag?.ToString(), out var choice))
        {
            if (_hoveredChoice == choice)
            {
                _hoveredChoice = null;
                RefreshSelectionVisuals();
            }
        }
    }

    private void OnConfirmClick(object sender, MouseButtonEventArgs e)
    {
        if (!IsVisible) return;
        e.Handled = true;
        ConfirmClicked?.Invoke();
    }

    private void OnConfirmMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!IsVisible) return;
        _hoverConfirm = true;
        RefreshSelectionVisuals();
    }

    private void OnConfirmMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_hoverConfirm)
        {
            _hoverConfirm = false;
            RefreshSelectionVisuals();
        }
    }

    public void HidePrompt()
    {
        _selectedChoice = null;
        if (!IsVisible) return;
        var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => Hide();
        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void RefreshSelectionVisuals()
    {
        ApplyOptionVisual(
            Opt1Border,
            Opt1SelectedBadge,
            _selectedChoice == 1,
            _hoveredChoice == 1 && _supportsAutoEvents,
            activeBg: CreateBrush(0x36, 0xA6, 0xB0, 0xF2),
            activeBorder: CreateBrush(0xFF, 0xA6, 0xB0, 0xF2),
            hoverBg: CreateBrush(0x20, 0xA6, 0xB0, 0xF2),
            hoverBorder: CreateBrush(0x70, 0xA6, 0xB0, 0xF2),
            defaultBg: CreateBrush(0x14, 0xFF, 0xFF, 0xFF),
            defaultBorder: CreateBrush(0x24, 0xFF, 0xFF, 0xFF));

        ApplyOptionVisual(
            Opt2Border,
            Opt2SelectedBadge,
            _selectedChoice == 2,
            _hoveredChoice == 2 && _supportsMatchBoundaries,
            activeBg: CreateBrush(0x30, 0x82, 0xDB, 0xF7),
            activeBorder: CreateBrush(0xFF, 0x82, 0xDB, 0xF7),
            hoverBg: CreateBrush(0x20, 0x82, 0xDB, 0xF7),
            hoverBorder: CreateBrush(0x70, 0x82, 0xDB, 0xF7),
            defaultBg: CreateBrush(0x14, 0xFF, 0xFF, 0xFF),
            defaultBorder: CreateBrush(0x24, 0xFF, 0xFF, 0xFF));

        ApplyOptionVisual(
            Opt3Border,
            Opt3SelectedBadge,
            _selectedChoice == 3,
            _hoveredChoice == 3 && _supportsFullGame,
            activeBg: CreateBrush(0x2E, 0x4A, 0xC9, 0x7E),
            activeBorder: CreateBrush(0xFF, 0x4A, 0xC9, 0x7E),
            hoverBg: CreateBrush(0x1E, 0x4A, 0xC9, 0x7E),
            hoverBorder: CreateBrush(0x68, 0x4A, 0xC9, 0x7E),
            defaultBg: CreateBrush(0x14, 0xFF, 0xFF, 0xFF),
            defaultBorder: CreateBrush(0x24, 0xFF, 0xFF, 0xFF));

        ApplyOptionVisual(
            Opt4Border,
            Opt4SelectedBadge,
            _selectedChoice == 4,
            _hoveredChoice == 4,
            activeBg: CreateBrush(0x2E, 0xFF, 0xD4, 0x7D),
            activeBorder: CreateBrush(0xFF, 0xFF, 0xD4, 0x7D),
            hoverBg: CreateBrush(0x1E, 0xFF, 0xD4, 0x7D),
            hoverBorder: CreateBrush(0x68, 0xFF, 0xD4, 0x7D),
            defaultBg: CreateBrush(0x14, 0xFF, 0xFF, 0xFF),
            defaultBorder: CreateBrush(0x24, 0xFF, 0xFF, 0xFF));

        ApplyOptionVisual(
            Opt5Border,
            Opt5SelectedBadge,
            _selectedChoice == 5,
            _hoveredChoice == 5,
            activeBg: CreateBrush(0x2C, 0x94, 0xA3, 0xB8),
            activeBorder: CreateBrush(0xFF, 0xCB, 0xD5, 0xE1),
            hoverBg: CreateBrush(0x1C, 0x94, 0xA3, 0xB8),
            hoverBorder: CreateBrush(0x60, 0xCB, 0xD5, 0xE1),
            defaultBg: CreateBrush(0x10, 0xFF, 0xFF, 0xFF),
            defaultBorder: CreateBrush(0x1C, 0xFF, 0xFF, 0xFF));

        if (_selectedChoice is int chosen)
        {
            var chosenName = chosen switch
            {
                1 => Opt1Text.Text,
                2 => Opt2Text.Text,
                3 => Opt3Text.Text,
                4 => Opt4Text.Text,
                _ => Opt5Text.Text
            };

            ConfirmBarBorder.Background = _hoverConfirm ? CreateBrush(0x42, 0x4A, 0xC9, 0x7E) : CreateBrush(0x2E, 0x4A, 0xC9, 0x7E);
            ConfirmBarBorder.BorderBrush = _hoverConfirm ? CreateBrush(0xFF, 0x4A, 0xC9, 0x7E) : CreateBrush(0xE6, 0x4A, 0xC9, 0x7E);
            ConfirmKeyBadge.Background = CreateBrush(0x40, 0x4A, 0xC9, 0x7E);
            ConfirmKeyBadge.BorderBrush = CreateBrush(0xFF, 0x4A, 0xC9, 0x7E);
            ConfirmKeyText.Foreground = CreateBrush(0xFF, 0xEC, 0xFD, 0xF5);
            ConfirmActionText.Foreground = CreateBrush(0xFF, 0xEC, 0xFD, 0xF5);
            ConfirmActionText.Text = _language switch
            {
                "zh-CN" => $"确认并启用「{chosenName}」（点击或 Ctrl+Enter）",
                "en" => $"Confirm \"{chosenName}\" (Click or Ctrl+Enter)",
                _ => $"確認並套用「{chosenName}」（點擊或 Ctrl+Enter）"
            };
        }
        else
        {
            ConfirmBarBorder.Background = _hoverConfirm ? CreateBrush(0x1C, 0xFF, 0xFF, 0xFF) : CreateBrush(0x12, 0xFF, 0xFF, 0xFF);
            ConfirmBarBorder.BorderBrush = _hoverConfirm ? CreateBrush(0x40, 0xFF, 0xFF, 0xFF) : CreateBrush(0x26, 0xFF, 0xFF, 0xFF);
            ConfirmKeyBadge.Background = CreateBrush(0x20, 0xFF, 0xFF, 0xFF);
            ConfirmKeyBadge.BorderBrush = CreateBrush(0x40, 0xFF, 0xFF, 0xFF);
            ConfirmKeyText.Foreground = CreateBrush(0xFF, 0x94, 0xA3, 0xB8);
            ConfirmActionText.Foreground = CreateBrush(0xFF, 0x94, 0xA3, 0xB8);
            ConfirmActionText.Text = _language switch
            {
                "zh-CN" => "请先按 Ctrl+1~5 或点击选择录制模式",
                "en" => "Press Ctrl+1~5 or click a mode first",
                _ => "請先按 Ctrl+1~5 或滑鼠點擊選擇錄影模式"
            };
        }
    }

    private static void ApplyOptionVisual(
        Border card,
        Border badge,
        bool isSelected,
        bool isHovered,
        Brush activeBg,
        Brush activeBorder,
        Brush hoverBg,
        Brush hoverBorder,
        Brush defaultBg,
        Brush defaultBorder)
    {
        card.Background = isSelected ? activeBg : isHovered ? hoverBg : defaultBg;
        card.BorderBrush = isSelected ? activeBorder : isHovered ? hoverBorder : defaultBorder;
        card.BorderThickness = isSelected ? new Thickness(1.6) : new Thickness(1);
        badge.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
    }

    private static SolidColorBrush CreateBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
