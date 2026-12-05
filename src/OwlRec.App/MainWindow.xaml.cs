using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using OwlRec.App.Overlay;
using OwlRec.App.Services;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;

namespace OwlRec.App;

public partial class MainWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;

    internal static readonly uint WmShowOwlRec = RegisterWindowMessage("OWLREC_SHOW_WINDOW");

    private readonly AppPaths _paths;
    private readonly OwlRecOrchestrator _orchestrator;
    private readonly GameIconExtractor _iconExtractor;
    private readonly GitHubUpdateService _updateService;
    private readonly LocalMediaServer _mediaServer;
    private readonly TrayIconService _trayService;
    private readonly SoundFeedbackService _soundService;
    private readonly ToastWindow _toastWindow;
    private readonly WebBridgeService _bridge;
    private GlobalHotkeyService? _hotkeys;
    private HwndSource? _hwndSource;
    private bool _isExiting;
    private bool _isWebFullscreen;
    private WindowState _restoreStateBeforeFullscreen = WindowState.Normal;
    private Rect _restoreBoundsBeforeFullscreen = Rect.Empty;

    public MainWindow(AppPaths paths, bool startMinimized)
    {
        InitializeComponent();

        _paths = paths;
        _orchestrator = new OwlRecOrchestrator(_paths);
        _iconExtractor = new GameIconExtractor(_paths);
        _updateService = new GitHubUpdateService(_paths);
        _mediaServer = new LocalMediaServer(_orchestrator.Repository, _orchestrator, _iconExtractor);
        _trayService = new TrayIconService();
        _soundService = new SoundFeedbackService();
        _toastWindow = new ToastWindow();
        _bridge = new WebBridgeService(
            _orchestrator,
            _mediaServer,
            _iconExtractor,
            _updateService,
            this,
            ApplySettingsSideEffects,
            ExitApplication);

        _orchestrator.StatusChanged += OnStatusChanged;
        _orchestrator.ToastRequested += OnToastRequested;
        _orchestrator.GameExecutableSeen += OnGameExecutableSeen;

        _trayService.OpenRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _trayService.SettingsRequested += () => Dispatcher.BeginInvoke(() =>
        {
            RestoreFromTray();
            _bridge.PushEvent("nav:openTab", new { tab = "settings-general" });
        });
        _trayService.SaveReplayRequested += () => _ = _orchestrator.SaveInstantReplayAsync();
        _trayService.ToggleRecordingRequested += () => _ = _orchestrator.ToggleManualRecordingAsync();
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);

        if (startMinimized)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
            Hide();
        }

        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WindowProcHook);

        _hotkeys = new GlobalHotkeyService(hwnd);
        _hotkeys.SaveReplayPressed += () => _ = _orchestrator.SaveInstantReplayAsync();
        _hotkeys.ToggleRecordingPressed += () => _ = _orchestrator.ToggleManualRecordingAsync();
        _hotkeys.AddBookmarkPressed += () => _orchestrator.AddManualBookmark();
        _hotkeys.ApplySettings(_orchestrator.CurrentSettings.Hotkeys);
        ApplyDwmWindowStyle();
    }

    private void ApplyDwmWindowStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var corner = (WindowState == WindowState.Maximized || _isWebFullscreen)
                ? DWMWCP_DONOTROUND
                : DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Subtle dark-indigo 1px border instead of thick black border (0x00BBGGRR)
            var borderColor = 0x003A2C26;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch { }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootBorder.Padding = new Thickness(0);
        RootBorder.BorderThickness = new Thickness(0);
        ApplyDwmWindowStyle();
    }

    public void BeginWindowDrag()
    {
        if (_isWebFullscreen) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    public void BeginWindowResize(int hitTestEdge)
    {
        if (_isWebFullscreen || WindowState == WindowState.Maximized) return;
        if (hitTestEdge < 10 || hitTestEdge > 17) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)hitTestEdge, IntPtr.Zero);
    }

    private IntPtr WindowProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            HandleGetMinMaxInfo(hwnd, lParam);
            handled = false;
        }
        else if (WmShowOwlRec != 0 && (uint)msg == WmShowOwlRec)
        {
            Dispatcher.BeginInvoke(RestoreFromTray);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void HandleGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref mi))
            {
                var work = mi.rcWork;
                var full = mi.rcMonitor;
                mmi.ptMaxPosition.X = Math.Abs(work.Left - full.Left);
                mmi.ptMaxPosition.Y = Math.Abs(work.Top - full.Top);
                mmi.ptMaxSize.X = Math.Abs(work.Right - work.Left);
                mmi.ptMaxSize.Y = Math.Abs(work.Bottom - work.Top);
            }
        }
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _mediaServer.Start();
            await _orchestrator.InitializeAsync();
            ApplySettingsSideEffects();
            _ = Task.Run(() =>
            {
                _iconExtractor.PrimeProfiles(_orchestrator.CurrentSettings.GameProfiles);
                _bridge.PushEvent("game-icons:updated", new { all = true });
            });
            _ = AutoCheckForUpdatesAsync();

            var env = await CoreWebView2Environment.CreateAsync(null, _paths.WebView2DataDir);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            WebView.CoreWebView2.Settings.IsPinchZoomEnabled = false;
            WebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
            WebView.CoreWebView2.ContainsFullScreenElementChanged += OnWebViewFullScreenChanged;
            ApplyZoomFactor(_orchestrator.CurrentSettings.UiZoomPercent);
            _bridge.Attach(WebView.CoreWebView2);

            var devUrl = Environment.GetEnvironmentVariable("OWLREC_DEV_URL");
            if (!string.IsNullOrWhiteSpace(devUrl))
            {
                WebView.CoreWebView2.Navigate(devUrl);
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
                    WebView.CoreWebView2.Navigate("https://app.owlrec.local/index.html");
                }
                else
                {
                    WebView.NavigateToString(
                        "<html><body style='background:#0A0B0E;color:#F4F5F7;font-family:sans-serif;padding:40px'><h2>OWLREC 前端尚未建置</h2><p>請先執行 scripts/build-release.ps1 或 scripts/dev.ps1。</p></body></html>");
                }
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"OWLREC 初始化失敗：{ex.Message}\n請確認系統已安裝 Microsoft Edge WebView2 Runtime。",
                "OWLREC",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OnWebViewFullScreenChanged(object? sender, object e)
    {
        if (WebView.CoreWebView2 is null) return;
        var enterFullscreen = WebView.CoreWebView2.ContainsFullScreenElement;
        if (enterFullscreen == _isWebFullscreen) return;

        Dispatcher.BeginInvoke(() =>
        {
            if (enterFullscreen)
            {
                _restoreStateBeforeFullscreen = WindowState;
                _restoreBoundsBeforeFullscreen = new Rect(Left, Top, Width, Height);
                _isWebFullscreen = true;

                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                }

                var hwnd = new WindowInteropHelper(this).Handle;
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi))
                {
                    var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice
                            ?? System.Windows.Media.Matrix.Identity;
                    var tl = m.Transform(new System.Windows.Point(mi.rcMonitor.Left, mi.rcMonitor.Top));
                    var br = m.Transform(new System.Windows.Point(mi.rcMonitor.Right, mi.rcMonitor.Bottom));
                    Left = tl.X;
                    Top = tl.Y;
                    Width = br.X - tl.X;
                    Height = br.Y - tl.Y;
                }

                Topmost = true;
                ApplyDwmWindowStyle();
            }
            else
            {
                _isWebFullscreen = false;
                Topmost = false;

                if (!_restoreBoundsBeforeFullscreen.IsEmpty)
                {
                    Left = _restoreBoundsBeforeFullscreen.Left;
                    Top = _restoreBoundsBeforeFullscreen.Top;
                    Width = _restoreBoundsBeforeFullscreen.Width;
                    Height = _restoreBoundsBeforeFullscreen.Height;
                }

                WindowState = _restoreStateBeforeFullscreen;
                ApplyDwmWindowStyle();
            }
        });
    }

    private void OnGameExecutableSeen(string gameId, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        _ = Task.Run(() =>
        {
            if (_iconExtractor.EnsureIconForGame(gameId, exePath, null, forceRefresh: true) is not null)
            {
                _bridge.PushEvent("game-icons:updated", new { gameId });
            }
        });
    }

    private async Task AutoCheckForUpdatesAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            if (_isExiting || !_orchestrator.CurrentSettings.AutoCheckUpdates) return;
            var res = await _updateService.CheckForUpdatesAsync(
                WebBridgeService.GetAppVersion(),
                _orchestrator.CurrentSettings.GitHubRepo);
            if (res.HasUpdate)
            {
                _bridge.PushEvent("update:available", res);
            }
        }
        catch
        {
            // Ignore background update check errors.
        }
    }

    private void ApplyZoomFactor(int zoomPercent)
    {
        if (WebView.CoreWebView2 is null) return;
        var clamped = Math.Clamp(zoomPercent, 100, 300);
        WebView.ZoomFactor = clamped / 100.0;
    }

    private void ApplySettingsSideEffects()
    {
        var settings = _orchestrator.CurrentSettings;
        _hotkeys?.ApplySettings(settings.Hotkeys);
        StartupManager.SetStartWithWindows(settings.StartWithWindows, settings.StartMinimizedToTray);
        _trayService.SetLanguage(settings.Language);
        ApplyZoomFactor(settings.UiZoomPercent);
    }

    private void OnStatusChanged(RecorderStatusSnapshot status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _trayService.UpdateStatus(status, _orchestrator.CurrentSettings.ReplayBufferSeconds);
        });
    }

    private void OnToastRequested(ToastNotificationEvent toast)
    {
        var settings = _orchestrator.CurrentSettings;
        if (settings.EnableSoundFeedback)
        {
            if (toast.AccentKind == "error") _soundService.PlayError();
            else if (toast.AccentKind == "bookmark") _soundService.PlayBookmark();
            else if (toast.AccentKind is "success" or "record") _soundService.PlaySaved();
        }

        if (settings.EnableToastOverlay)
        {
            Dispatcher.BeginInvoke(() =>
            {
                _toastWindow.ShowToast(toast.Title, toast.Subtitle, toast.AccentKind);
            });
        }
    }

    public void RestoreFromTray()
    {
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Topmost = true;
        Topmost = false;
        Activate();
        Focus();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting)
        {
            e.Cancel = true;
            switch (_orchestrator.CurrentSettings.CloseBehavior)
            {
                case CloseWindowBehavior.ExitApp:
                    ExitApplication();
                    break;
                case CloseWindowBehavior.HideToTray:
                    Hide();
                    break;
                default:
                    RestoreFromTray();
                    _bridge.PushEvent("window:closeRequested", null);
                    break;
            }
            return;
        }
        base.OnClosing(e);
    }

    private async void ExitApplication()
    {
        _isExiting = true;
        _hwndSource?.RemoveHook(WindowProcHook);
        _hotkeys?.Dispose();
        _trayService.Dispose();
        _toastWindow.Close();
        await _mediaServer.DisposeAsync();
        await _orchestrator.DisposeAsync();
        System.Windows.Application.Current.Shutdown();
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
