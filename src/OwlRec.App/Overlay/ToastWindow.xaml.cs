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

        Height = Math.Round(RecorderOsdGeometry.ToastHeight * scale);

        OuterMarginGrid.Margin = new Thickness(Math.Round(9.0 * scale));
        var cardRadius = Math.Max(5.0, Math.Round(14.0 * scale));
        ShadowBorder.CornerRadius = new CornerRadius(cardRadius);
        CardBorder.CornerRadius = new CornerRadius(cardRadius);
        CardBorder.BorderThickness = new Thickness(Math.Max(1.0, Math.Round(1.0 * scale)));

        ShadowEffect.BlurRadius = 15.0 * scale;
        ShadowEffect.ShadowDepth = 3.0 * scale;

        AccentGlowHalo.Width = Math.Max(4.0, Math.Round(10.0 * scale));
        AccentGlowHalo.Margin = new Thickness(
            Math.Max(1.0, Math.Round(1.0 * scale)),
            Math.Round(9.0 * scale),
            0,
            Math.Round(9.0 * scale));
        AccentGlowHalo.CornerRadius = new CornerRadius(Math.Max(2.0, Math.Round(5.0 * scale)));
        AccentGlowBlur.Radius = 9.0 * scale;

        AccentBarColumn.Width = new GridLength(Math.Max(2.0, Math.Round(4.0 * scale)));
        SpecularHairline.Height = Math.Max(1.0, Math.Round(1.0 * scale));

        var horizontalPadding = Math.Round(10.0 * scale);
        var verticalPadding = Math.Round(6.0 * scale);
        InnerContentGrid.Margin = new Thickness(horizontalPadding, verticalPadding, horizontalPadding, verticalPadding);

        var logoDim = Math.Round(38.0 * scale);
        LogoImage.Width = logoDim;
        LogoImage.Height = logoDim;
        LogoImage.Margin = new Thickness(0, 0, Math.Round(9.0 * scale), 0);
        LogoShadow.BlurRadius = 10.0 * scale;

        SubtitleText.Margin = new Thickness(0, Math.Round(2.0 * scale), 0, 0);
        TitleText.FontSize = 14.5 * scale;
        SubtitleText.FontSize = 12.0 * scale;

        // Reserve the maximum in the planner, but use only as much width as the content needs.
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        TitleText.Measure(unconstrained);
        SubtitleText.Measure(unconstrained);
        var chromeWidth = OuterMarginGrid.Margin.Left + OuterMarginGrid.Margin.Right +
            CardBorder.BorderThickness.Left + CardBorder.BorderThickness.Right + AccentBarColumn.Width.Value +
            InnerContentGrid.Margin.Left + InnerContentGrid.Margin.Right + LogoImage.Width + LogoImage.Margin.Right;
        var desired = Math.Max(TitleText.DesiredSize.Width, SubtitleText.DesiredSize.Width);
        Width = Math.Clamp(Math.Ceiling(chromeWidth + desired + 4 * scale),
            Math.Round(RecorderOsdGeometry.ToastMinWidth * scale), Math.Round(RecorderOsdGeometry.ToastWidth * scale));
    }

    // FFmpeg and other errors can contain multiple diagnostic lines. The
    // overlay shows the first reason; the source message remains unchanged.
    private static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var lineEnd = trimmed.IndexOfAny(['\r', '\n']);
        return lineEnd < 0 ? trimmed : trimmed[..lineEnd].TrimEnd() + "\u2026";
    }

    public void ShowToast(string title, string subtitle, string accentKind, double topOffset = 0, int scalePercent = 100)
    {
        TitleText.Text = FirstLine(title);
        SubtitleText.Text = FirstLine(subtitle);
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
        ApplyNativeScale(RecorderOsdGeometry.ResolveToastScale(workArea.Width, workArea.Height, scalePercent));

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
        Left = Math.Max(workArea.Left + 8, workArea.Right - Width - RecorderOsdGeometry.RightDip);
        Top = Math.Clamp(workArea.Top + RecorderOsdGeometry.TopDip + Math.Max(0, topOffset), workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - Height - 8));
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
