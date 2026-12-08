using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using OwlRec.App.Services;
using OwlRec.Core.Storage;

namespace OwlRec.App.Overlay;

public partial class TftAugmentReviewWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;

    private readonly AppPaths _paths;
    private readonly WebBridgeService _bridge;
    private string _clipId;
    private bool _attached;

    public TftAugmentReviewWindow(AppPaths paths, WebBridgeService bridge, string clipId, int zoomPercent)
    {
        InitializeComponent();
        _paths = paths;
        _bridge = bridge;
        _clipId = clipId;
        ZoomPercent = zoomPercent;

        Loaded += OnLoaded;
        StateChanged += (_, _) => ApplyDwmWindowStyle();
        Closed += OnClosed;
    }

    public int ZoomPercent { get; set; }

    public void SelectClip(string clipId)
    {
        _clipId = clipId;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Show();
        Activate();
        _bridge.PushEvent("tft-augments:selectClip", new { clipId });
    }

    public void BeginWindowDrag()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    public void ApplyZoom(int zoomPercent)
    {
        ZoomPercent = zoomPercent;
        if (WebView is not null)
        {
            WebView.ZoomFactor = Math.Clamp(zoomPercent, 75, 135) / 100.0;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDwmWindowStyle();
    }

    private void ApplyDwmWindowStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var corner = WindowState == WindowState.Maximized ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            var borderColor = 0x003A2C26;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch { }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(
                null,
                _paths.WebView2DataDir,
                MainWindow.CreateWebViewEnvironmentOptions());
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            WebView.CoreWebView2.Settings.IsPinchZoomEnabled = false;
            WebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
            ApplyZoom(ZoomPercent);
            _bridge.AttachSecondary(this, WebView.CoreWebView2);
            _attached = true;

            var query = $"?view=tft-augment-review&clipId={Uri.EscapeDataString(_clipId)}";
            var devUrl = Environment.GetEnvironmentVariable("OWLREC_DEV_URL");
            if (!string.IsNullOrWhiteSpace(devUrl))
            {
                var baseUri = devUrl.TrimEnd('/');
                WebView.CoreWebView2.Navigate($"{baseUri}/{query}");
            }
            else
            {
                var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
                if (Directory.Exists(wwwroot))
                {
                    WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        "app.owlrec.local",
                        wwwroot,
                        CoreWebView2HostResourceAccessKind.Allow);
                    WebView.CoreWebView2.Navigate($"https://app.owlrec.local/index.html{query}");
                }
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"無法開啟獨立回顧視窗：{ex.Message}",
                "Owl.Rec",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_attached && WebView.CoreWebView2 is { } core)
        {
            _bridge.DetachSecondary(core);
            _attached = false;
        }
        WebView?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
