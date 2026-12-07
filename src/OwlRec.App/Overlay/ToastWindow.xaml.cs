using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MediaPoint = System.Windows.Point;

namespace OwlRec.App.Overlay;

public partial class ToastWindow : Window
{
    private const double BaseWidth = 436.0;
    private const double BaseHeight = 104.0;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly DispatcherTimer _hideTimer;
    private double _currentScale = 1.0;

    public ToastWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4500) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            fadeOut.Completed += (_, _) =>
            {
                if (!_hideTimer.IsEnabled) Hide();
            };
            BeginAnimation(OpacityProperty, fadeOut);
        };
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
        var clipRadius = Math.Max(4.0, Math.Round(13.0 * _currentScale));
        CardContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            clipRadius,
            clipRadius);
    }

    private void ApplyNativeScale(double scale)
    {
        _currentScale = scale;
        RootScaleGrid.LayoutTransform = System.Windows.Media.Transform.Identity;

        Width = Math.Round(BaseWidth * scale);
        Height = Math.Round(BaseHeight * scale);

        OuterMarginGrid.Margin = new Thickness(Math.Round(14.0 * scale));
        var cardRadius = Math.Max(5.0, Math.Round(14.0 * scale));
        ShadowBorder.CornerRadius = new CornerRadius(cardRadius);
        CardBorder.CornerRadius = new CornerRadius(cardRadius);
        CardBorder.BorderThickness = new Thickness(Math.Max(1.0, Math.Round(1.0 * scale)));

        ShadowEffect.BlurRadius = 22.0 * scale;
        ShadowEffect.ShadowDepth = 5.0 * scale;

        AccentGlowHalo.Width = Math.Max(4.0, Math.Round(10.0 * scale));
        AccentGlowHalo.Margin = new Thickness(
            Math.Max(1.0, Math.Round(1.0 * scale)),
            Math.Round(13.0 * scale),
            0,
            Math.Round(13.0 * scale));
        AccentGlowHalo.CornerRadius = new CornerRadius(Math.Max(2.0, Math.Round(5.0 * scale)));
        AccentGlowBlur.Radius = 13.0 * scale;

        AccentBarColumn.Width = new GridLength(Math.Max(2.0, Math.Round(4.0 * scale)));
        SpecularHairline.Height = Math.Max(1.0, Math.Round(1.0 * scale));

        InnerContentGrid.Margin = new Thickness(
            Math.Round(14.0 * scale),
            Math.Round(10.0 * scale),
            Math.Round(16.0 * scale),
            Math.Round(10.0 * scale));

        var logoDim = Math.Round(38.0 * scale);
        LogoImage.Width = logoDim;
        LogoImage.Height = logoDim;
        LogoImage.Margin = new Thickness(0, 0, Math.Round(13.0 * scale), 0);
        LogoShadow.BlurRadius = 14.0 * scale;

        HeaderRowPanel.Margin = new Thickness(0, 0, 0, Math.Round(3.0 * scale));
        BrandBadge.CornerRadius = new CornerRadius(Math.Max(2.0, Math.Round(4.0 * scale)));
        BrandBadge.Padding = new Thickness(
            Math.Round(6.0 * scale),
            Math.Round(1.5 * scale),
            Math.Round(6.0 * scale),
            Math.Round(1.5 * scale));
        BrandBadge.Margin = new Thickness(0, 0, Math.Round(8.0 * scale), 0);
        BrandBadge.BorderThickness = new Thickness(Math.Max(1.0, Math.Round(1.0 * scale)));

        BrandBadgeText.FontSize = 10.5 * scale;
        TitleText.FontSize = 14.5 * scale;
        SubtitleText.FontSize = 12.0 * scale;
    }

    public void ShowToast(string title, string subtitle, string accentKind, double topOffset = 0, int scalePercent = 100)
    {
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        SubtitleText.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;

        var hex = accentKind switch
        {
            "success" => "#4AC97E",
            "record" => "#F03A38",
            "bookmark" => "#FFD47D",
            "error" => "#F03A38",
            _ => "#818CF8"
        };

        var color = (MediaColor)MediaColorConverter.ConvertFromString(hex);
        var accentBrush = new SolidColorBrush(color);
        AccentBar.Background = accentBrush;
        AccentGlowHalo.Background = accentBrush;
        CardBorder.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(95, color.R, color.G, color.B));
        AccentWashOverlay.Background = new LinearGradientBrush(
            MediaColor.FromArgb(145, color.R, color.G, color.B),
            MediaColor.FromArgb(0, color.R, color.G, color.B),
            new MediaPoint(0, 0.5),
            new MediaPoint(0.7, 0.5));

        var workArea = SystemParameters.WorkArea;
        var clampedPct = Math.Clamp((int)(Math.Round(scalePercent / 25.0) * 25), 50, 300);
        var requestedScale = clampedPct / 100.0;
        var maxScaleX = Math.Max(0.5, (workArea.Width - 24) / BaseWidth);
        var maxScaleY = Math.Max(0.5, (workArea.Height - 24) / BaseHeight);
        var scale = Math.Min(requestedScale, Math.Min(maxScaleX, maxScaleY));

        ApplyNativeScale(scale);

        SetVerticalOffset(topOffset);

        _hideTimer.Stop();
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Show();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        _hideTimer.Start();
    }

    public void SetVerticalOffset(double topOffset)
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + 8, workArea.Right - Width - 16);
        Top = Math.Clamp(workArea.Top + 16 + Math.Max(0, topOffset), workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - Height - 8));
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
