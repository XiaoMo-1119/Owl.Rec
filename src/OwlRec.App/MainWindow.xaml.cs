using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OwlRec.App.Overlay;
using OwlRec.App.Services;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;

namespace OwlRec.App;

public partial class MainWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_SETICON = 0x0080;
    private const int ICON_SMALL = 0;
    private const int ICON_BIG = 1;
    private const int SM_CXICON = 11;
    private const int SM_CXSMICON = 49;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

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
    private readonly ToastWindow _automaticToastWindow;
    private readonly ModePickerWindow _modePickerWindow;
    private readonly MiniDashboardWindow _miniDashboardWindow;
    private readonly WebBridgeService _bridge;
    private WebView2? _webView;
    private TftAugmentReviewWindow? _tftAugmentReviewWindow;
    private GlobalHotkeyService? _hotkeys;
    private Type? _desktopPlannerType;
    private Action<Func<string?>?, Func<bool>, string?, bool>? _openDesktopPlanner;
    private Action<Func<string?>?, string?>? _openDesktopPlannerRecall;
    private Action<Func<string?>?, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>? _openPlacedDesktopPlannerRecall;
    private Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>? _openPlacedDesktopPlannerSettings;
    private Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>? _openLocalDesktopPlanner;
    private Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>? _registerDesktopPlanner;
    private Action<Func<bool>>? _warmDesktopPlannerCatalog;
    private Action? _refreshDesktopPlannerPlacement;
    private Action? _clearDesktopPlanner;
    private Action? _dismissDesktopPlannerRecall;
    private Action? _pauseDesktopPlannerPreparation;
    private Func<string?, string[]>? _describeDesktopPlanner;
    private bool _desktopPlannerShortcutRegistered;
    private bool _lensMatchActive;
    private readonly TftOpponentLens _opponentLens = new();
    private int _desktopPlannerPluginOperations;
    private DesktopForegroundScope? _desktopPlannerFocus;
    private readonly DesktopPlannerForegroundTransition _desktopPlannerForeground = new();
    private bool _desktopPlannerScopeListening;
    private bool _desktopPlannerShortcutConflict;
    private string? _lastCheckedPlannerShortcut;
    private System.Windows.Threading.DispatcherTimer? _desktopPlannerCaptureTimer;
    private string? _desktopPlannerLastGameId;
    private System.Drawing.Icon? _taskbarBigIcon;
    private System.Drawing.Icon? _taskbarSmallIcon;
    private HwndSource? _hwndSource;
    private bool _isExiting;
    private bool _isHiddenToTray;
    private bool _wasRecordingActive;
    private bool _wasGameRecording;
    private bool _miniDashboardDismissedForSession;
    private int _lastMiniDashboardMonitorIndex = -1;
    private RecorderStatusSnapshot? _lastStatusSnapshot;
    private bool _isWebViewInitializing;
    private int _webViewGeneration;
    private string? _pendingNavTab;
    private bool _isWebFullscreen;
    private WindowState _restoreStateBeforeFullscreen = WindowState.Normal;
    private Rect _restoreBoundsBeforeFullscreen = Rect.Empty;
    private int _lastAppliedZoomPercent = 100;
    private Task? _backendInitTask;
    private bool _hotkeysInitialized;
    private bool _windowBoundsReady;
    private bool _restoreMaximizedOnLoad;
    private readonly System.Windows.Threading.DispatcherTimer _windowBoundsSaveTimer;

    public MainWindow(AppPaths paths, bool startMinimized)
    {
        InitializeComponent();

        _paths = paths;
        _orchestrator = new OwlRecOrchestrator(_paths);
        _lastAppliedZoomPercent = _orchestrator.CurrentSettings.UiZoomPercent;
        _lastMiniDashboardMonitorIndex = _orchestrator.CurrentSettings.MiniDashboardMonitorIndex;
        _windowBoundsSaveTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _windowBoundsSaveTimer.Tick += (_, _) => PersistWindowBoundsNow();
        RestoreSavedWindowBounds(startMinimized);
        _iconExtractor = new GameIconExtractor(_paths);
        _updateService = new GitHubUpdateService(_paths);
        _mediaServer = new LocalMediaServer(_orchestrator.Repository, _orchestrator, _iconExtractor);
        _trayService = new TrayIconService();
        _soundService = new SoundFeedbackService();
        _toastWindow = new ToastWindow();
        _automaticToastWindow = new ToastWindow();
        _modePickerWindow = new ModePickerWindow();
        _miniDashboardWindow = new MiniDashboardWindow();
        _miniDashboardWindow.OpenMainRequested += () => Dispatcher.BeginInvoke(() => RestoreFromTray());
        _miniDashboardWindow.PositionCommitted += (leftPx, topPx) => _orchestrator.SaveMiniDashboardPosition(leftPx, topPx);
        _miniDashboardWindow.DismissRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _miniDashboardDismissedForSession = true;
            _miniDashboardWindow.HideDashboard();
        });
        _toastWindow.IsVisibleChanged += (_, _) => PositionToastWindows();
        _automaticToastWindow.IsVisibleChanged += (_, _) => PositionToastWindows();
        _modePickerWindow.IsVisibleChanged += (_, _) => PositionToastWindows();
        _modePickerWindow.SizeChanged += (_, _) => PositionToastWindows();
        _modePickerWindow.OptionClicked += _ =>
        {
            if (_orchestrator.CurrentSettings.EnableSoundFeedback)
            {
                _soundService.PlayInfo(_orchestrator.CurrentSettings.SoundFeedbackVolume * 0.55);
            }
        };
        _modePickerWindow.ConfirmClicked += ConfirmModePickerSelection;
        _bridge = new WebBridgeService(
            _orchestrator,
            _mediaServer,
            _iconExtractor,
            _updateService,
            this,
            ApplySettingsSideEffects,
            ExitApplication,
            vol => _soundService.PlaySaved(vol),
            scale => Dispatcher.BeginInvoke(() =>
            {
                var lang = _orchestrator.CurrentSettings.Language;
                var (title, subtitle) = lang switch
                {
                    "zh-CN" => ("通知缩放预览", $"当前 OSD 比例 {scale}% · 游戏内通知示例"),
                    "en" => ("OSD Scale Preview", $"Current OSD scale: {scale}% · In-game sample"),
                    _ => ("通知縮放預覽", $"目前 OSD 比例 {scale}% · 遊戲內通知範例")
                };
                ShowOverlayToast(_toastWindow, title, subtitle, "info", scale);
            }),
            OpenTftAugmentReviewWindow,
            HideToTray,
            () => _tftAugmentReviewWindow?.Close());

        _orchestrator.StatusChanged += OnStatusChanged;
        _orchestrator.TftPluginAvailabilityChanged += available => _ = Dispatcher.BeginInvoke(RefreshDesktopPlannerRegistration);
        Activated += (_, _) => RefreshDesktopPlannerRegistration();
        Deactivated += (_, _) =>
        {
            EndDesktopPlannerShortcutCapture();
            // Explicit Settings can display a recall when preparation is blocked, even with the hotkey Off.
            // Interactive pre-match windows are excluded by the optional plugin's dismiss contract.
            if (!_desktopPlannerShortcutRegistered) DismissDesktopPlannerRecall();
            RefreshDesktopPlannerRegistration();
        };
        _orchestrator.ToastRequested += OnToastRequested;
        _orchestrator.GameExecutableSeen += OnGameExecutableSeen;
        _orchestrator.ModePromptRequested += OnModePromptRequested;
        _orchestrator.ModePromptDismissed += OnModePromptDismissed;

        _trayService.OpenRequested += () => Dispatcher.BeginInvoke(() => RestoreFromTray());
        _trayService.SettingsRequested += () => Dispatcher.BeginInvoke(() => RestoreFromTray("settings-general"));
        _trayService.SaveReplayRequested += () =>
        {
            var snap = _orchestrator.GetStatusSnapshot();
            if (snap.State is RecorderState.Idle or RecorderState.Error)
                _ = _orchestrator.StartManualBufferAsync();
            else
                _ = _orchestrator.TriggerReplayOrBookmarkAsync();
        };
        _trayService.ToggleRecordingRequested += () =>
        {
            var snap = _orchestrator.GetStatusSnapshot();
            if (snap.State is RecorderState.Buffering or RecorderState.RecordingMatch && !snap.IsManualRecording)
                _ = _orchestrator.StopRecorderAsync();
            else
                _ = _orchestrator.ToggleManualRecordingAsync();
        };
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);

        if (startMinimized)
        {
            _isHiddenToTray = true;
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
            Hide();
            _bridge.SetPrimaryWindowActive(false);
            _ = Dispatcher.BeginInvoke(async () =>
            {
                EnsureHotkeysInitialized();
                await EnsureBackendInitializedAsync();
            });
        }

        StateChanged += OnWindowStateChanged;
        IsVisibleChanged += (_, _) => UpdateBridgeWindowVisibility();
        SizeChanged += OnWindowSizeChanged;
        Loaded += OnLoaded;
    }

    private void RestoreSavedWindowBounds(bool startMinimized)
    {
        var settings = _orchestrator.CurrentSettings;
        var workArea = SystemParameters.WorkArea;
        if (settings.WindowWidth is { } w && w > 0)
        {
            Width = Math.Clamp(w, MinWidth, Math.Max(MinWidth, workArea.Width));
        }
        if (settings.WindowHeight is { } h && h > 0)
        {
            Height = Math.Clamp(h, MinHeight, Math.Max(MinHeight, workArea.Height));
        }
        _restoreMaximizedOnLoad = !startMinimized && settings.WindowMaximized;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ScheduleWindowBoundsSave();
    }

    private void ScheduleWindowBoundsSave()
    {
        if (!_windowBoundsReady || _isWebFullscreen || _isExiting || WindowState == WindowState.Minimized) return;
        _windowBoundsSaveTimer.Stop();
        _windowBoundsSaveTimer.Start();
    }

    private void PersistWindowBoundsNow()
    {
        _windowBoundsSaveTimer.Stop();
        if (!_windowBoundsReady || _isWebFullscreen) return;

        var isMaximized = WindowState == WindowState.Maximized;
        var bounds = isMaximized
            ? RestoreBounds
            : new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);

        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            _orchestrator.SaveWindowBounds(bounds.Width, bounds.Height, isMaximized);
        }
        else if (Width >= MinWidth && Height >= MinHeight)
        {
            _orchestrator.SaveWindowBounds(Width, Height, isMaximized);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnsureHotkeysInitialized();
    }

    private void EnsureHotkeysInitialized()
    {
        if (_hotkeysInitialized) return;
        _hotkeysInitialized = true;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (hwnd == IntPtr.Zero)
        {
            _hotkeysInitialized = false;
            return;
        }

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WindowProcHook);

        WriteHotkeyDiagnostic($"Started PID={Environment.ProcessId}, version={WebBridgeService.GetAppVersion()}, executable={Environment.ProcessPath}");
        _hotkeys = new GlobalHotkeyService(hwnd, WriteHotkeyDiagnostic);
        _hotkeys.SaveReplayPressed += () => Dispatcher.BeginInvoke(() => _ = RunRecordingHotkeyAsync(saveReplay: true));
        _hotkeys.ToggleRecordingPressed += () => Dispatcher.BeginInvoke(() => _ = RunRecordingHotkeyAsync(saveReplay: false));
        _hotkeys.DesktopPlannerPressed += () => Dispatcher.BeginInvoke(() => OpenDesktopPlanner(toggle: true));
        _hotkeys.ModePickerChoicePressed += choice =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_modePickerWindow.SelectChoice(choice) && _orchestrator.CurrentSettings.EnableSoundFeedback)
                {
                    _soundService.PlayInfo(_orchestrator.CurrentSettings.SoundFeedbackVolume * 0.55);
                }
            });
        };
        _hotkeys.ModePickerConfirmPressed += () => Dispatcher.BeginInvoke(ConfirmModePickerSelection);
        _hotkeys.ApplySettings(_orchestrator.CurrentSettings.Hotkeys);
        RefreshDesktopPlannerRegistration();
        ApplyDwmWindowStyle();
        ApplyDpiTaskbarIcons(hwnd);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ApplyDpiTaskbarIcons(hwnd);
        }
    }

    private void ApplyDpiTaskbarIcons(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi < 96) dpi = 96;
            var bigSize = Math.Max(32, GetSystemMetricsForDpi(SM_CXICON, dpi));
            var smallSize = Math.Max(16, GetSystemMetricsForDpi(SM_CXSMICON, dpi));

            byte[]? icoBytes = null;
            try
            {
                var sri = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/owlrec.ico"));
                if (sri?.Stream is not null)
                {
                    using var ms = new MemoryStream();
                    sri.Stream.CopyTo(ms);
                    icoBytes = ms.ToArray();
                }
            }
            catch { }

            if (icoBytes is null)
            {
                var diskIco = Path.Combine(AppContext.BaseDirectory, "Assets", "owlrec.ico");
                if (File.Exists(diskIco))
                {
                    icoBytes = File.ReadAllBytes(diskIco);
                }
            }

            if (icoBytes is null) return;

            var prevBig = _taskbarBigIcon;
            var prevSmall = _taskbarSmallIcon;

            using var bigStream = new MemoryStream(icoBytes);
            using var smallStream = new MemoryStream(icoBytes);
            _taskbarBigIcon = new System.Drawing.Icon(bigStream, bigSize, bigSize);
            _taskbarSmallIcon = new System.Drawing.Icon(smallStream, smallSize, smallSize);

            SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_BIG, _taskbarBigIcon.Handle);
            SendMessage(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, _taskbarSmallIcon.Handle);

            prevBig?.Dispose();
            prevSmall?.Dispose();
        }
        catch { }
    }

    private async Task RunRecordingHotkeyAsync(bool saveReplay)
    {
        var command = saveReplay ? "Replay/bookmark" : "Toggle recording";
        try
        {
            await EnsureBackendInitializedAsync();
            var before = _orchestrator.GetStatusSnapshot();
            WriteHotkeyDiagnostic($"{command} started: game={before.ActiveGameId}, mode={before.RecordingMode}, state={before.State}, ffmpegReady={before.FfmpegReady}");
            if (saveReplay)
            {
                var replay = await _orchestrator.TriggerReplayOrBookmarkAsync();
                if (replay is not null) WriteHotkeyDiagnostic($"{command} saved clip {replay.Id}");
            }
            else
            {
                await _orchestrator.ToggleManualRecordingAsync();
            }
            var after = _orchestrator.GetStatusSnapshot();
            WriteHotkeyDiagnostic($"{command} completed: state={after.State}, manual={after.IsManualRecording}, error={after.LastError is not null}");
        }
        catch (Exception ex)
        {
            WriteHotkeyDiagnostic($"{command} failed: {ex.GetType().Name}");
            var message = _orchestrator.CurrentSettings.Language switch
            {
                "en" => "Could not start the recording service",
                "zh-CN" => "无法启动录制服务",
                _ => "無法啟動錄影服務"
            };
            OnToastRequested(new ToastNotificationEvent(message, ex.Message, "error"));
        }
    }

    private void WriteHotkeyDiagnostic(string message)
    {
        try
        {
            var path = Path.Combine(_paths.DataRoot, "hotkey-diagnostics.log");
            var entry = $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}";
            if (File.Exists(path) && new FileInfo(path).Length >= 128 * 1024)
                File.WriteAllText(path, entry);
            else
                File.AppendAllText(path, entry);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Desktop companions are optional local capabilities and use runtime-only ABI types.
    private bool BindDesktopPlanner()
    {
        if (_desktopPlannerPluginOperations != 0) return false;
        var type = _orchestrator.GetInstalledTftPluginAssembly()?.GetType("OwlRec.Plugin.TftAugments.TftSmitchPlannerExtension");
        if (type == _desktopPlannerType) return _openDesktopPlanner is not null;
        ClearDesktopPlanner();
        if (type is null) return false;
        try
        {
            var open = type.GetMethod("Open")?.CreateDelegate<Action<Func<string?>?, Func<bool>, string?, bool>>();
            var clear = type.GetMethod("Clear")?.CreateDelegate<Action>();
            var describe = type.GetMethod("Describe")?.CreateDelegate<Func<string?, string[]>>();
            if (open is null || clear is null || describe is null) return false;
            // Optional ABI for older helper packages. Never substitute Clear, which forgets the saved plan.
            var dismissRecall = type.GetMethod("DismissRecall", Type.EmptyTypes);
            if (dismissRecall is { IsStatic: true, ContainsGenericParameters: false } && dismissRecall.ReturnType == typeof(void))
                _dismissDesktopPlannerRecall = dismissRecall.CreateDelegate<Action>();
            var openRecall = type.GetMethod("OpenRecall", [typeof(Func<string>), typeof(string)]);
            if (openRecall is { IsStatic: true, ContainsGenericParameters: false } && openRecall.ReturnType == typeof(void))
                _openDesktopPlannerRecall = openRecall.CreateDelegate<Action<Func<string?>?, string?>>();
            var placedRecall = type.GetMethod("OpenRecallWithPlacement",
                [typeof(Func<string>), typeof(string), typeof(string), typeof(Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>)]);
            if (placedRecall is { IsStatic: true, ContainsGenericParameters: false } && placedRecall.ReturnType == typeof(void))
                _openPlacedDesktopPlannerRecall = placedRecall
                    .CreateDelegate<Action<Func<string?>?, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>>();
            var placedSettings = type.GetMethod("OpenSettingsWithPlacement",
                [typeof(Func<string>), typeof(Func<bool>), typeof(string), typeof(string), typeof(Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>)]);
            if (placedSettings is { IsStatic: true, ContainsGenericParameters: false } && placedSettings.ReturnType == typeof(void))
                _openPlacedDesktopPlannerSettings = placedSettings
                    .CreateDelegate<Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>>();
            Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>? BindPlacedPolicy(string name)
            {
                var method = type.GetMethod(name, [typeof(Func<string>), typeof(Func<bool>), typeof(string), typeof(string),
                    typeof(Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>)]);
                return method is { IsStatic: true, ContainsGenericParameters: false } && method.ReturnType == typeof(void)
                    ? method.CreateDelegate<Action<Func<string?>?, Func<bool>, string?, string, Func<IntPtr, Int32Rect, uint, (Int32Rect, Int32Rect)>>>() : null;
            }
            _openLocalDesktopPlanner = BindPlacedPolicy("OpenLiveWithPlacement");
            _registerDesktopPlanner = BindPlacedPolicy("RegisterForHotkeyWithPlacement");
            var warm = type.GetMethod("WarmStaticCatalog", [typeof(Func<bool>)]);
            if (warm is { IsStatic: true, ContainsGenericParameters: false } && warm.ReturnType == typeof(void))
                _warmDesktopPlannerCatalog = warm.CreateDelegate<Action<Func<bool>>>();
            var refreshPlacement = type.GetMethod("RefreshPlacement", Type.EmptyTypes) ??
                type.GetMethod("RefreshRecallPlacement", Type.EmptyTypes);
            if (refreshPlacement is { IsStatic: true, ContainsGenericParameters: false } && refreshPlacement.ReturnType == typeof(void))
                _refreshDesktopPlannerPlacement = refreshPlacement.CreateDelegate<Action>();
            var pause = type.GetMethod("PausePreparation", Type.EmptyTypes);
            if (pause is { IsStatic: true, ContainsGenericParameters: false } && pause.ReturnType == typeof(void))
                _pauseDesktopPlannerPreparation = pause.CreateDelegate<Action>();
            _desktopPlannerType = type;
            _openDesktopPlanner = open;
            _clearDesktopPlanner = clear;
            _describeDesktopPlanner = describe;
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    internal object? GetDesktopPlannerStatus()
    {
        if (_isExiting || !BindDesktopPlanner()) return null;
        var description = _describeDesktopPlanner?.Invoke(_orchestrator.CurrentSettings.Language);
        return description is { Length: 2 } ? new { label = description[0], hint = description[1], shortcutConflict = _desktopPlannerShortcutConflict,
            canRegisterPlan = _registerDesktopPlanner is not null && _openLocalDesktopPlanner is not null } : null;
    }

    private bool DesktopPlannerHasFocus() => DesktopForegroundScope.IsPlannerGameForeground(
        _orchestrator.GetStatusSnapshot().ActiveGameId, _desktopPlannerScopeListening);

    private void DesktopPlannerFocusChanged()
    {
        if (_isExiting || _desktopPlannerPluginOperations != 0) return;
        if (Dispatcher.CheckAccess()) RefreshDesktopPlannerRegistration();
        else _ = Dispatcher.InvokeAsync(RefreshDesktopPlannerRegistration, System.Windows.Threading.DispatcherPriority.Send);
    }

    private void RefreshOpponentLens()
    {
        if (_isExiting) return;
        var settings = _orchestrator.CurrentSettings;
        _lensMatchActive = _orchestrator.HasActiveTftMatch;
        var pinned = settings.TftOpponentLensPinned;
        _opponentLens.SetEnabled(_desktopPlannerPluginOperations == 0 &&
            settings.TftOpponentLensEnabled && settings.TftAugmentReviewEnabled &&
            _orchestrator.TftPluginFeaturesAvailable &&
            (pinned ? _lensMatchActive : _orchestrator.GetStatusSnapshot().ActiveGameId == "tft"), pinned);
    }

    internal void RefreshDesktopPlannerRegistration()
    {
        if (_isExiting) return;
        RefreshOpponentLens();
        if (_desktopPlannerCaptureTimer is not null)
        {
            if (!_orchestrator.TftPluginFeaturesAvailable) EndDesktopPlannerShortcutCapture();
            return;
        }
        var settings = _orchestrator.CurrentSettings;
        var shortcut = settings.TftDesktopPlannerShortcut;
        if (!string.Equals(_lastCheckedPlannerShortcut, shortcut, StringComparison.Ordinal))
        {
            _lastCheckedPlannerShortcut = shortcut;
            _desktopPlannerShortcutConflict = false;
        }
        if (!GlobalHotkeyService.IsDesktopPlannerShortcut(shortcut) || !BindDesktopPlanner())
        {
            StopDesktopPlannerShortcut();
            if (!_orchestrator.TftPluginFeaturesAvailable) ClearDesktopPlanner();
            return;
        }
        if (GlobalHotkeyService.ConflictsWithDesktopPlanner(shortcut, settings.Hotkeys, settings.TftRerollHotkey, settings.TftBuyXpHotkey))
        {
            _desktopPlannerShortcutConflict = true;
            StopDesktopPlannerShortcut();
            return;
        }
        _desktopPlannerFocus ??= new DesktopForegroundScope(DesktopPlannerFocusChanged);
        _desktopPlannerScopeListening = _desktopPlannerFocus.TryStart();
        var focused = DesktopPlannerHasFocus();
        _desktopPlannerShortcutRegistered = _hotkeys?.SetDesktopPlannerShortcut(focused ? shortcut : null) == true;
        UpdateDesktopPlannerForeground(focused);
        if (focused && _hotkeys is not null) _desktopPlannerShortcutConflict = !_desktopPlannerShortcutRegistered;
        if (!focused && _desktopPlannerScopeListening && _warmDesktopPlannerCatalog is { } warm && !_desktopPlannerShortcutConflict)
        {
            try { warm(CanWarmDesktopPlannerCatalog); }
            catch (Exception) { /* Optional static catalog has no effect on recording or startup. */ }
        }
    }

    private void UpdateDesktopPlannerForeground(bool isTftForeground)
    {
        if (isTftForeground)
        {
            try { _pauseDesktopPlannerPreparation?.Invoke(); }
            catch (Exception) { /* An optional companion cannot disrupt foreground registration. */ }
        }
        if (_desktopPlannerForeground.Update(isTftForeground)) DismissDesktopPlannerRecall();
    }

    private void DismissDesktopPlannerRecall()
    {
        try { _dismissDesktopPlannerRecall?.Invoke(); }
        catch (InvalidOperationException) { /* A WPF recall window may already be closing on focus loss. */ }
    }

    private void StopDesktopPlannerShortcut()
    {
        _hotkeys?.SetDesktopPlannerShortcut(null);
        _desktopPlannerShortcutRegistered = false;
        _desktopPlannerScopeListening = false;
        _desktopPlannerFocus?.Dispose();
        _desktopPlannerFocus = null;
        UpdateDesktopPlannerForeground(false);
    }

    internal bool SetDesktopPlannerShortcutCapture(bool begin)
    {
        if (!begin)
        {
            EndDesktopPlannerShortcutCapture();
            return true;
        }
        // Only relinquish hotkeys for an explicit edit in the foreground main window.
        if (_isExiting || !IsActive || !DesktopForegroundScope.IsMainProcessForeground() ||
            _hotkeys is not { ModePickerActive: false } || !BindDesktopPlanner()) return false;
        if (_desktopPlannerCaptureTimer is not null) return true;
        StopDesktopPlannerShortcut();
        _hotkeys.SetPrimaryCaptureSuspended(true, _orchestrator.CurrentSettings.Hotkeys);
        _desktopPlannerCaptureTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(22) };
        _desktopPlannerCaptureTimer.Tick += (_, _) => EndDesktopPlannerShortcutCapture();
        _desktopPlannerCaptureTimer.Start();
        return true;
    }

    private void EndDesktopPlannerShortcutCapture()
    {
        if (_desktopPlannerCaptureTimer is null) return;
        _desktopPlannerCaptureTimer.Stop();
        _desktopPlannerCaptureTimer = null;
        if (_isExiting) return;
        _hotkeys?.SetPrimaryCaptureSuspended(false, _orchestrator.CurrentSettings.Hotkeys);
        RefreshDesktopPlannerRegistration();
    }

    internal object ValidateDesktopPlannerShortcut(string? combo)
    {
        if (_isExiting || !IsActive || !DesktopForegroundScope.IsMainProcessForeground() ||
            _hotkeys is null || !BindDesktopPlanner()) return new { outcome = "unavailable" };
        if (!DesktopPlannerShortcut.TryParse(combo, out var binding)) return new { outcome = "invalid" };
        var settings = _orchestrator.CurrentSettings;
        if (GlobalHotkeyService.ConflictsWithDesktopPlanner(binding.Canonical, settings.Hotkeys, settings.TftRerollHotkey, settings.TftBuyXpHotkey))
            return new { outcome = "conflict" };
        if (!_hotkeys.CanRegisterDesktopPlannerShortcut(binding)) return new { outcome = "unavailable" };
        return new { outcome = "accepted", shortcut = binding.Canonical };
    }

    internal void BeginDesktopPluginOperation()
    {
        _desktopPlannerPluginOperations++;
        _opponentLens.SetEnabled(false);
        EndDesktopPlannerShortcutCapture();
        StopDesktopPlannerShortcut();
        ClearDesktopPlanner();
    }

    internal void EndDesktopPluginOperation()
    {
        _desktopPlannerPluginOperations--;
        RefreshDesktopPlannerRegistration();
    }

    private void ClearDesktopPlanner()
    {
        _clearDesktopPlanner?.Invoke();
        _clearDesktopPlanner = null;
        _dismissDesktopPlannerRecall = null;
        _pauseDesktopPlannerPreparation = null;
        _describeDesktopPlanner = null;
        _openDesktopPlanner = null;
        _openDesktopPlannerRecall = null;
        _openPlacedDesktopPlannerRecall = null;
        _openPlacedDesktopPlannerSettings = null;
        _openLocalDesktopPlanner = null;
        _registerDesktopPlanner = null;
        _warmDesktopPlannerCatalog = null;
        _refreshDesktopPlannerPlacement = null;
        _desktopPlannerType = null;
    }

    internal bool OpenDesktopPlanner(bool toggle = false, bool registerOnly = false)
    {
        if (_isExiting || (toggle && (!_desktopPlannerShortcutRegistered || !DesktopPlannerHasFocus())) ||
            (!toggle && (!IsActive || !DesktopForegroundScope.IsMainProcessForeground())) || !BindDesktopPlanner()) return false;
        try
        {
            if (toggle)
            {
                // Dispatch only the dedicated foreground Hotkey path. Opening receives a single
                // guarded read; the optional companion never invokes it when toggling closed.
                var readLive = DesktopCompanionPermission.CreateClipboardReader(CanReadTftClipboard,
                    () => ReadClipboardWhileAllowed(CanReadTftClipboard));
                if (readLive is null) return false;
                var settings = _orchestrator.CurrentSettings;
                if (_openLocalDesktopPlanner is { } local)
                    local.Invoke(readLive, CanReadTftClipboard, settings.Language, settings.TftPlannerPosition, GetRecorderOsdBounds);
                else if (_openPlacedDesktopPlannerRecall is { } placedRecall)
                    placedRecall.Invoke(readLive, settings.Language, settings.TftPlannerPosition, GetRecorderOsdBounds);
                else if (_openDesktopPlannerRecall is { } recall)
                    recall.Invoke(readLive, settings.Language);
                else // Older ABI remains strictly recall only.
                    _openDesktopPlanner?.Invoke(null, static () => false, settings.Language, true);
            }
            else
            {
                bool CanReadSettingsClipboard() => IsActive && DesktopForegroundScope.IsMainProcessForeground() &&
                    CanPrepareDesktopPlan();
                var read = DesktopCompanionPermission.CreateClipboardReader(CanReadSettingsClipboard,
                    () => ReadClipboardWhileAllowed(CanReadSettingsClipboard));
                var settings = _orchestrator.CurrentSettings;
                if (registerOnly)
                {
                    if (read is null || _registerDesktopPlanner is null || _openLocalDesktopPlanner is null) return false;
                    _registerDesktopPlanner.Invoke(read, CanPrepareDesktopPlan, settings.Language, settings.TftPlannerPosition, GetRecorderOsdBounds);
                }
                else if (_openPlacedDesktopPlannerSettings is { } placedSettings)
                    placedSettings.Invoke(read, CanPrepareDesktopPlan, settings.Language, settings.TftPlannerPosition, GetRecorderOsdBounds);
                else // Older Helper packages keep their previous Settings behavior.
                    _openDesktopPlanner?.Invoke(read, CanPrepareDesktopPlan, settings.Language, false);
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    private bool CanReadTftClipboard() => Dispatcher.CheckAccess() && !_isExiting &&
        _desktopPlannerPluginOperations == 0 && _desktopPlannerShortcutRegistered &&
        _desktopPlannerCaptureTimer is null && _hotkeys is { ModePickerActive: false } &&
        _orchestrator.TftPluginFeaturesAvailable && DesktopPlannerHasFocus();

    private bool CanWarmDesktopPlannerCatalog() => Dispatcher.CheckAccess() && !_isExiting && _desktopPlannerPluginOperations == 0 &&
        _desktopPlannerScopeListening && _orchestrator.TftPluginFeaturesAvailable &&
        GlobalHotkeyService.IsDesktopPlannerShortcut(_orchestrator.CurrentSettings.TftDesktopPlannerShortcut) &&
        CanPrepareDesktopPlan();

    private static string? ReadClipboardWhileAllowed(Func<bool> isAllowed)
    {
        var code = System.Windows.Clipboard.GetText(TextDataFormat.UnicodeText);
        // Treat a focus transition during OS clipboard access as a cancelled read.
        if (!isAllowed()) throw new OperationCanceledException();
        return code;
    }

    private bool CanPrepareDesktopPlan()
    {
        if (_isExiting || _orchestrator.GetStatusSnapshot().ActiveGameId is "tft" or "lol") return false;
        try
        {
            // Existence only. This also blocks loading and sessions with disabled recording, including legacy TFT in League.
            foreach (var name in new[] { "TFTClient-Win64-Shipping", "League of Legends" })
            {
                var instances = Process.GetProcessesByName(name);
                foreach (var process in instances) process.Dispose();
                if (instances.Length > 0) return false;
            }
            return true;
        }
        catch { return false; }
    }

    private void OpenTftAugmentReviewWindow(string clipId)
    {
        if (!_orchestrator.TftPluginFeaturesAvailable || string.IsNullOrWhiteSpace(clipId)) return;
        if (_tftAugmentReviewWindow is { } existing)
        {
            existing.SelectClip(clipId);
            return;
        }

        var win = new TftAugmentReviewWindow(
            _paths,
            _bridge,
            clipId,
            _orchestrator.CurrentSettings.UiZoomPercent);
        if (IsVisible) win.Owner = this;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_tftAugmentReviewWindow, win))
            {
                _tftAugmentReviewWindow = null;
            }
        };
        _tftAugmentReviewWindow = win;
        win.Show();
        win.Activate();
    }

    private void ConfirmModePickerSelection()
    {
        if (!_modePickerWindow.IsVisible) return;
        if (_modePickerWindow.SelectedChoice is int chosen)
        {
            _ = _orchestrator.ApplyPendingGameModeChoiceAsync(chosen);
        }
        else
        {
            if (_orchestrator.CurrentSettings.EnableSoundFeedback)
            {
                _soundService.PlayError(_orchestrator.CurrentSettings.SoundFeedbackVolume * 0.55);
            }
            _modePickerWindow.NudgeSelectionRequired();
        }
    }

    private async Task EnsureBackendInitializedAsync()
    {
        if (_backendInitTask is not null)
        {
            await _backendInitTask;
            return;
        }

        _backendInitTask = InitializeBackendCoreAsync();
        try
        {
            await _backendInitTask;
        }
        catch
        {
            _backendInitTask = null;
            throw;
        }
    }

    private async Task InitializeBackendCoreAsync()
    {
        _mediaServer.Start();
        await _orchestrator.InitializeAsync();
        _bridge.CapturePreviousInstalledVersion(_orchestrator.CurrentSettings.LastAutoScannedVersion);
        ApplySettingsSideEffects();
        _ = AutoScanGameLibrariesIfNeededAsync();
        _ = AutoCheckForUpdatesAsync();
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

    private void UpdateBridgeWindowVisibility()
    {
        _bridge.SetPrimaryWindowActive(IsVisible && WindowState != WindowState.Minimized);
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootBorder.Padding = new Thickness(0);
        RootBorder.BorderThickness = new Thickness(0);
        ApplyDwmWindowStyle();
        UpdateBridgeWindowVisibility();
        ScheduleWindowBoundsSave();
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

    internal bool TryCenterWindow()
    {
        if (_isWebFullscreen || WindowState == WindowState.Minimized) return false;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !TryGetMonitorWorkRectPx(hwnd, out var work)) return false;

        // Capture the user's current monitor before restore can move the HWND to its old monitor.
        var targetDpi = GetDpiForWindow(hwnd);
        if (targetDpi == 0) return false;
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        if (!GetWindowRect(hwnd, out var current)) return false;
        var frame = WindowCenterGeometry.Center(work.Left, work.Top, work.Right, work.Bottom,
            current.Right - current.Left, current.Bottom - current.Top, GetDpiForWindow(hwnd), targetDpi);
        if (frame is not { } placement) return false;

        var minimumWidth = MinWidth;
        var minimumHeight = MinHeight;
        // A very small work area must be able to fit the exterior window even at high UI zoom.
        MinWidth = Math.Min(MinWidth, placement.Width * 96.0 / targetDpi);
        MinHeight = Math.Min(MinHeight, placement.Height * 96.0 / targetDpi);
        if (!SetWindowPos(hwnd, IntPtr.Zero, placement.X, placement.Y, placement.Width, placement.Height, SWP_NOZORDER | SWP_NOACTIVATE))
        {
            MinWidth = minimumWidth;
            MinHeight = minimumHeight;
            return false;
        }

        ScheduleWindowBoundsSave();
        return true;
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
            Dispatcher.BeginInvoke(() => RestoreFromTray());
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

    internal static CoreWebView2EnvironmentOptions CreateWebViewEnvironmentOptions() =>
        new("--disable-extensions --disable-component-update --disable-features=msSmartScreenProtection,Translate,OptimizationHints,msEdgeOnRamp");

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureHotkeysInitialized();
            await EnsureBackendInitializedAsync();
            if (!_isHiddenToTray)
            {
                await EnsureWebViewMountedAsync();
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Owl.Rec 初始化失敗：{ex.Message}\n請確認系統已安裝 Microsoft Edge WebView2 Runtime。",
                "Owl.Rec",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task EnsureWebViewMountedAsync()
    {
        if (_isExiting || _isHiddenToTray) return;

        if (_webView?.CoreWebView2 is { } existingCore)
        {
            try { existingCore.IsMuted = false; } catch { }
            ApplyZoomFactor(_orchestrator.CurrentSettings.UiZoomPercent, resizeWindow: false);
            if (_pendingNavTab is { } pending)
            {
                _pendingNavTab = null;
                _bridge.PushEvent("nav:openTab", new { tab = pending });
            }
            return;
        }

        if (_isWebViewInitializing) return;
        _isWebViewInitializing = true;
        var gen = ++_webViewGeneration;
        WebView2? webView = null;

        try
        {
            await EnsureBackendInitializedAsync();
            if (_isExiting || _isHiddenToTray || gen != _webViewGeneration) return;

            webView = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x08, 0x0B, 0x13)
            };
            _webView = webView;
            RootBorder.Child = webView;

            var env = await CoreWebView2Environment.CreateAsync(
                null,
                _paths.WebView2DataDir,
                CreateWebViewEnvironmentOptions());
            await webView.EnsureCoreWebView2Async(env);

            if (_isExiting || _isHiddenToTray || gen != _webViewGeneration)
            {
                if (ReferenceEquals(RootBorder.Child, webView)) RootBorder.Child = null;
                if (ReferenceEquals(_webView, webView)) _webView = null;
                try { webView.Dispose(); } catch { }
                return;
            }

            webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            webView.CoreWebView2.Settings.IsPinchZoomEnabled = false;
            webView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
            webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
            webView.CoreWebView2.ContainsFullScreenElementChanged += OnWebViewFullScreenChanged;
            webView.CoreWebView2.NavigationCompleted += OnWebViewNavigationCompleted;
            ApplyZoomFactor(_orchestrator.CurrentSettings.UiZoomPercent, resizeWindow: false);
            if (_restoreMaximizedOnLoad)
            {
                _restoreMaximizedOnLoad = false;
                WindowState = WindowState.Maximized;
            }
            _windowBoundsReady = true;
            var servesLocalUi = _bridge.Attach(webView.CoreWebView2);

            var devUrl = Environment.GetEnvironmentVariable("OWLREC_DEV_URL");
            if (!string.IsNullOrWhiteSpace(devUrl))
            {
                webView.CoreWebView2.Navigate(devUrl);
            }
            else
            {
                var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
                if (Directory.Exists(wwwroot))
                {
                    // An older runtime without the request-source filter can still
                    // show the base bundle; the optional assets are not on disk here.
                    if (!servesLocalUi)
                        webView.CoreWebView2.SetVirtualHostNameToFolderMapping("app.owlrec.local", wwwroot, CoreWebView2HostResourceAccessKind.Deny);
                    webView.CoreWebView2.Navigate("https://app.owlrec.local/index.html");
                }
                else
                {
                    webView.NavigateToString(
                        "<html><body style='background:#0A0B0E;color:#F4F5F7;font-family:sans-serif;padding:40px'><h2>Owl.Rec 前端尚未建置</h2><p>請先執行 scripts/build-release.ps1 或 scripts/dev.ps1。</p></body></html>");
                }
            }
        }
        catch (Exception ex)
        {
            if (webView is not null && ReferenceEquals(_webView, webView))
            {
                if (ReferenceEquals(RootBorder.Child, webView)) RootBorder.Child = null;
                _webView = null;
                try { webView.Dispose(); } catch { }
            }
            System.Windows.MessageBox.Show(
                $"Owl.Rec 初始化失敗：{ex.Message}\n請確認系統已安裝 Microsoft Edge WebView2 Runtime。",
                "Owl.Rec",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isWebViewInitializing = false;
        }
    }

    private void OnWebViewNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess || _pendingNavTab is not { } pending) return;
        _pendingNavTab = null;
        _bridge.PushEvent("nav:openTab", new { tab = pending });
    }

    private void OnWebViewFullScreenChanged(object? sender, object e)
    {
        if (_webView?.CoreWebView2 is null) return;
        var enterFullscreen = _webView.CoreWebView2.ContainsFullScreenElement;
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

    private void ApplyZoomFactor(int zoomPercent, bool resizeWindow = false)
    {
        if (_webView?.CoreWebView2 is null) return;
        var clamped = Math.Clamp((int)(Math.Round(zoomPercent / 25.0) * 25), 50, 300);
        var scale = clamped / 100.0;

        var workDip = GetCurrentMonitorWorkAreaDip();
        var newMinW = Math.Min(workDip.Width - 16, Math.Max(520, Math.Round(960 * scale)));
        var newMinH = Math.Min(workDip.Height - 16, Math.Max(360, Math.Round(600 * scale)));

        if (resizeWindow &&
            clamped != _lastAppliedZoomPercent &&
            WindowState == WindowState.Normal &&
            !_isWebFullscreen)
        {
            var targetWDip = Math.Clamp(Math.Round(1360 * scale), newMinW, Math.Max(newMinW, workDip.Width - 24));
            var targetHDip = Math.Clamp(Math.Round(860 * scale), newMinH, Math.Max(newMinH, workDip.Height - 24));

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero &&
                GetWindowRect(hwnd, out var wr) &&
                TryGetMonitorWorkRectPx(hwnd, out var rcWork))
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                var dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                var dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                // Capture exact current window center in physical pixels BEFORE touching MinWidth/MinHeight or ZoomFactor.
                var cxPx = (wr.Left + wr.Right) / 2.0;
                var cyPx = (wr.Top + wr.Bottom) / 2.0;

                var marginXPx = (int)Math.Round(8 * dpiX);
                var marginYPx = (int)Math.Round(8 * dpiY);
                var maxWPx = Math.Max(1, (rcWork.Right - rcWork.Left) - marginXPx * 2);
                var maxHPx = Math.Max(1, (rcWork.Bottom - rcWork.Top) - marginYPx * 2);
                var targetWPx = Math.Clamp((int)Math.Round(targetWDip * dpiX), 1, maxWPx);
                var targetHPx = Math.Clamp((int)Math.Round(targetHDip * dpiY), 1, maxHPx);

                var targetLeftPx = Math.Clamp(
                    (int)Math.Round(cxPx - targetWPx / 2.0),
                    rcWork.Left + marginXPx,
                    Math.Max(rcWork.Left + marginXPx, rcWork.Right - targetWPx - marginXPx));
                var targetTopPx = Math.Clamp(
                    (int)Math.Round(cyPx - targetHPx / 2.0),
                    rcWork.Top + marginYPx,
                    Math.Max(rcWork.Top + marginYPx, rcWork.Bottom - targetHPx - marginYPx));

                // Relax MinWidth/MinHeight before shrinking so WM_GETMINMAXINFO never rejects SetWindowPos.
                MinWidth = Math.Min(MinWidth, targetWDip);
                MinHeight = Math.Min(MinHeight, targetHDip);

                SetWindowPos(hwnd, IntPtr.Zero, targetLeftPx, targetTopPx, targetWPx, targetHPx, SWP_NOZORDER | SWP_NOACTIVATE);
                _webView.ZoomFactor = scale;
                MinWidth = newMinW;
                MinHeight = newMinH;
            }
            else
            {
                var curW = ActualWidth > 0 ? ActualWidth : Width;
                var curH = ActualHeight > 0 ? ActualHeight : Height;
                var centerX = Left + curW / 2.0;
                var centerY = Top + curH / 2.0;

                MinWidth = Math.Min(MinWidth, targetWDip);
                MinHeight = Math.Min(MinHeight, targetHDip);
                _webView.ZoomFactor = scale;

                Left = Math.Clamp(centerX - targetWDip / 2.0, workDip.Left + 8, Math.Max(workDip.Left + 8, workDip.Right - targetWDip - 8));
                Top = Math.Clamp(centerY - targetHDip / 2.0, workDip.Top + 8, Math.Max(workDip.Top + 8, workDip.Bottom - targetHDip - 8));
                Width = targetWDip;
                Height = targetHDip;

                MinWidth = newMinW;
                MinHeight = newMinH;
            }

            ScheduleWindowBoundsSave();
        }
        else
        {
            _webView.ZoomFactor = scale;
            MinWidth = newMinW;
            MinHeight = newMinH;
        }

        _lastAppliedZoomPercent = clamped;
    }

    private static bool TryGetMonitorWorkRectPx(IntPtr hwnd, out RECT rcWork)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi))
        {
            rcWork = mi.rcWork;
            return true;
        }

        rcWork = default;
        return false;
    }

    private Rect GetCurrentMonitorWorkAreaDip()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi))
            {
                var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice
                        ?? System.Windows.Media.Matrix.Identity;
                var tl = m.Transform(new System.Windows.Point(mi.rcWork.Left, mi.rcWork.Top));
                var br = m.Transform(new System.Windows.Point(mi.rcWork.Right, mi.rcWork.Bottom));
                return new Rect(tl, br);
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    private async Task AutoScanGameLibrariesIfNeededAsync()
    {
        try
        {
            var currentVer = WebBridgeService.GetAppVersion();
            var curSettings = _orchestrator.CurrentSettings;

            if (!string.Equals(curSettings.LastAutoScannedVersion, currentVer, StringComparison.OrdinalIgnoreCase))
            {
                var discovered = await Task.Run(() =>
                    GameLibraryScanner.ScanInstalledGames("All", null, curSettings.GameProfiles));

                var toAdd = discovered
                    .Where(g => !g.AlreadyAdded)
                    .Select(GameLibraryScanner.CreateProfileFromDiscovery)
                    .ToList();

                var saved = await _orchestrator.MergeAutoScannedProfilesAsync(currentVer, toAdd);
                _bridge.PushEvent("settings:updated", saved);
            }

            await Task.Run(() =>
            {
                _iconExtractor.PrimeProfiles(_orchestrator.CurrentSettings.GameProfiles);
                _bridge.PushEvent("game-icons:updated", new { all = true });
            });
        }
        catch
        {
            // Keep startup resilient if drive/registry probing encounters restricted folders.
        }
    }

    private void ApplySettingsSideEffects()
    {
        var settings = _orchestrator.CurrentSettings;
        // Release a now-colliding planner chord before registering changed recording shortcuts.
        _hotkeys?.SetDesktopPlannerShortcut(null);
        _hotkeys?.ApplySettings(settings.Hotkeys);
        RefreshDesktopPlannerRegistration();
        StartupManager.MigrateStartupKeysIfPresent(_orchestrator.CurrentSettings.StartMinimizedToTray);
        StartupManager.SetStartWithWindows(settings.StartWithWindows, settings.StartMinimizedToTray);
        _trayService.SetLanguage(settings.Language);
        ApplyZoomFactor(settings.UiZoomPercent, resizeWindow: true);
        if (settings.MiniDashboardMonitorIndex != _lastMiniDashboardMonitorIndex)
        {
            _lastMiniDashboardMonitorIndex = settings.MiniDashboardMonitorIndex;
            _miniDashboardWindow.ResetSessionPosition();
        }
        UpdateMiniDashboard(_lastStatusSnapshot);
    }

    private void OnStatusChanged(RecorderStatusSnapshot status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _lastStatusSnapshot = status;
            var isRecording = status.State is RecorderState.Buffering or RecorderState.RecordingMatch;
            var isGameSession = isRecording &&
                                !string.IsNullOrWhiteSpace(status.ActiveGameId) &&
                                !string.Equals(status.ActiveGameId, "manual", StringComparison.OrdinalIgnoreCase);
            if (isGameSession)
            {
                _wasGameRecording = true;
            }

            if (isRecording && !_wasRecordingActive)
            {
                _miniDashboardDismissedForSession = false;
                if (_orchestrator.CurrentSettings.AutoHideToTrayOnRecording && !_isHiddenToTray && !_isExiting)
                {
                    HideToTray();
                }
            }
            else if (!isRecording && _wasRecordingActive)
            {
                _miniDashboardDismissedForSession = false;
                var endedGameSession = _wasGameRecording;
                _wasGameRecording = false;
                if (endedGameSession && _orchestrator.CurrentSettings.AutoRestoreMainOnGameEnd && _isHiddenToTray && !_isExiting)
                {
                    RestoreFromTray();
                }
            }
            _wasRecordingActive = isRecording;

            _trayService.UpdateStatus(status, _orchestrator.CurrentSettings.ReplayBufferSeconds);
            UpdateMiniDashboard(status);
            if (_orchestrator.CurrentSettings.TftOpponentLensPinned && _lensMatchActive != _orchestrator.HasActiveTftMatch)
                RefreshOpponentLens();
            if (_desktopPlannerLastGameId != status.ActiveGameId)
            {
                _desktopPlannerLastGameId = status.ActiveGameId;
                if (_desktopPlannerFocus is not null || _orchestrator.CurrentSettings.TftOpponentLensEnabled)
                    RefreshDesktopPlannerRegistration();
            }
        });
    }

    private void UpdateMiniDashboard(RecorderStatusSnapshot? status)
    {
        if (_isExiting)
        {
            _miniDashboardWindow.HideDashboard();
            return;
        }

        var settings = _orchestrator.CurrentSettings;
        var isRecording = status?.State is RecorderState.Buffering or RecorderState.RecordingMatch;
        if (!settings.EnableMiniDashboard || !_isHiddenToTray || !isRecording || _miniDashboardDismissedForSession || status is null)
        {
            _miniDashboardWindow.HideDashboard();
            return;
        }

        var monitors = SecondaryMonitorLayout.EnumerateActiveMonitors();
        var gameMonitorHandle = SecondaryMonitorLayout.GetMonitorHandleForWindow(_orchestrator.ActiveGameWindowHandle);
        int? capturedMonitorIdx = settings.CaptureSource == CaptureSourceMode.SpecificMonitorDxgi
            ? settings.MonitorIndex
            : null;
        var target = SecondaryMonitorLayout.SelectDashboardMonitor(
            monitors,
            settings.MiniDashboardMonitorIndex,
            gameMonitorHandle,
            capturedMonitorIdx);

        if (SecondaryMonitorLayout.ShouldShowMiniDashboard(
                settings.EnableMiniDashboard,
                _isHiddenToTray,
                isRecording,
                _miniDashboardDismissedForSession,
                target.HasValue) &&
            target is { } targetMonitor)
        {
            _miniDashboardWindow.UpdateAndShow(status, settings, targetMonitor, monitors);
        }
        else
        {
            _miniDashboardWindow.HideDashboard();
        }
    }

    private void OnToastRequested(ToastNotificationEvent toast)
    {
        var settings = _orchestrator.CurrentSettings;
        if (settings.EnableSoundFeedback)
        {
            var vol = settings.SoundFeedbackVolume;
            if (toast.AccentKind == "error") _soundService.PlayError(vol);
            else if (toast.AccentKind == "bookmark") _soundService.PlayBookmark(vol);
            else if (toast.AccentKind == "success") _soundService.PlaySaved(vol);
            else if (toast.AccentKind is "record" or "info") _soundService.PlayInfo(vol);
        }

        var category = toast.Category != ToastCategory.Manual
            ? toast.Category
            : (toast.IsAutoEvent ? ToastCategory.AutoEvent : ToastCategory.Manual);

        var showToast = category switch
        {
            ToastCategory.Detection => settings.EnableDetectionToast,
            ToastCategory.AutoEvent => settings.EnableAutoEventToast,
            _ => settings.EnableManualToastOverlay
        };

        if (showToast)
        {
            var notifyScale = settings.NotificationScalePercent;
            var window = category == ToastCategory.Manual ? _toastWindow : _automaticToastWindow;
            Dispatcher.BeginInvoke(() => ShowOverlayToast(window, toast.Title, toast.Subtitle, toast.AccentKind, notifyScale));
        }
    }

    private void ShowOverlayToast(ToastWindow window, string title, string subtitle, string accent, int scale)
    {
        window.ShowToast(title, subtitle, accent, GetToastOffset(window), scale);
        PositionToastWindows();
    }

    private double GetToastOffset(ToastWindow window)
    {
        var offset = _modePickerWindow.IsVisible ? _modePickerWindow.ActualHeight + 8 : 0;
        return window == _automaticToastWindow && _toastWindow.IsVisible ? offset + _toastWindow.Height : offset;
    }

    private void PositionToastWindows()
    {
        if (_toastWindow.IsVisible) _toastWindow.SetVerticalOffset(GetToastOffset(_toastWindow));
        if (_automaticToastWindow.IsVisible) _automaticToastWindow.SetVerticalOffset(GetToastOffset(_automaticToastWindow));
        try { _refreshDesktopPlannerPlacement?.Invoke(); }
        catch (Exception) { /* An optional companion must not disrupt the recorder OSD. */ }
    }

    private (Int32Rect Reserved, Int32Rect Visible) GetRecorderOsdBounds(IntPtr monitor, Int32Rect work, uint dpi)
    {
        var visible = RecorderOsdGeometry.Union(GetVisibleBounds(_toastWindow), GetVisibleBounds(_automaticToastWindow));
        visible = RecorderOsdGeometry.Union(visible, GetVisibleBounds(_modePickerWindow));

        // The recorder OSD uses SystemParameters.WorkArea (the primary monitor).
        // Do not reserve a phantom lane for the same OSD on TFT's secondary monitor.
        var primary = MonitorFromPoint(default, MONITOR_DEFAULTTONEAREST);
        var settings = _orchestrator.CurrentSettings;
        var lanes = (settings.EnableManualToastOverlay ? 1 : 0) +
            (settings.EnableAutoEventToast || settings.EnableDetectionToast ? 1 : 0);
        var reserved = RecorderOsdGeometry.ToastReservation(work, dpi, settings.NotificationScalePercent, lanes, monitor == primary);
        return (RecorderOsdGeometry.Union(reserved, visible), visible);

        Int32Rect GetVisibleBounds(Window window)
        {
            if (!window.IsVisible) return default;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var bounds) ||
                bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return default;
            return RecorderOsdGeometry.Intersect(work,
                new Int32Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
        }
    }

    private void OnModePromptRequested(GameModePromptEvent prompt)
    {
        Dispatcher.BeginInvoke(() =>
        {
            EnsureHotkeysInitialized();
            var supportsFullGame = GameProfile.SupportsFullGameRecording(prompt.GameId);
            var supportsHighlights = GameProfile.SupportsHighlightsRecording(prompt.GameId);
            _hotkeys?.RegisterModePickerHotkeys(supportsFullGame, supportsHighlights);
            _modePickerWindow.ShowPrompt(
                prompt.GameName,
                prompt.SupportsAutoEvents && supportsHighlights,
                prompt.SupportsMatchBoundaries,
                _orchestrator.CurrentSettings.Language,
                supportsFullGame,
                allowManualReplayBuffer: !supportsFullGame,
                hideHighlights: false);
        });
    }

    private void OnModePromptDismissed()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _hotkeys?.UnregisterModePickerHotkeys();
            _modePickerWindow.HidePrompt();
        });
    }

    public void RestoreFromTray() => RestoreFromTray(null);

    public void RestoreFromTray(string? navTab)
    {
        _webViewGeneration++;
        _isHiddenToTray = false;
        if (navTab is not null)
        {
            _pendingNavTab = navTab;
        }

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

        if (_webView is { } wv && wv.CoreWebView2 is { } core)
        {
            wv.Visibility = Visibility.Visible;
            try { core.Resume(); } catch { }
            try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
            try { core.IsMuted = false; } catch { }
            _bridge.SetPrimarySuspended(false);
            UpdateBridgeWindowVisibility();
            UpdateMiniDashboard(_lastStatusSnapshot);
            ApplyZoomFactor(_orchestrator.CurrentSettings.UiZoomPercent, resizeWindow: false);
            if (_pendingNavTab is { } pending)
            {
                _pendingNavTab = null;
                _bridge.PushEvent("nav:openTab", new { tab = pending });
            }
        }
        else
        {
            _bridge.SetPrimarySuspended(false);
            UpdateBridgeWindowVisibility();
            UpdateMiniDashboard(_lastStatusSnapshot);
            _ = EnsureWebViewMountedAsync();
        }
    }

    public void HideToTray()
    {
        var gen = ++_webViewGeneration;
        _isHiddenToTray = true;
        if (_isWebFullscreen)
        {
            _isWebFullscreen = false;
            Topmost = false;
        }
        PersistWindowBoundsNow();

        if (_webView?.CoreWebView2 is { } core)
        {
            _bridge.PushEvent("window:hidden", null);
            try { _ = core.ExecuteScriptAsync("document.querySelectorAll('video,audio').forEach(m=>{try{m.pause();}catch{}});"); } catch { }
            try { core.IsMuted = true; } catch { }
        }

        Hide();
        ShowInTaskbar = false;
        UpdateBridgeWindowVisibility();
        UpdateMiniDashboard(_lastStatusSnapshot);

        if (_orchestrator.CurrentSettings.ReleaseWebViewOnTray)
        {
            ReleaseWebView();
        }
        else
        {
            _ = SuspendWebViewInTrayAsync(gen);
        }
    }

    private async Task SuspendWebViewInTrayAsync(int gen)
    {
        try
        {
            await Task.Delay(150);
        }
        catch
        {
            return;
        }

        if (_isExiting || !_isHiddenToTray || gen != _webViewGeneration) return;

        if (_webView is { } wv && wv.CoreWebView2 is { } core)
        {
            _bridge.SetPrimarySuspended(true);
            wv.Visibility = Visibility.Hidden;
            try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
            try { await core.TrySuspendAsync(); } catch { }

            if (_isExiting || !_isHiddenToTray || gen != _webViewGeneration)
            {
                wv.Visibility = Visibility.Visible;
                try { core.Resume(); } catch { }
                try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
                try { core.IsMuted = false; } catch { }
                _bridge.SetPrimarySuspended(false);
                return;
            }
        }

        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
            using var proc = Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }
    }

    private void ReleaseWebView()
    {
        _webViewGeneration++;
        _bridge.SetPrimarySuspended(false);
        _bridge.DetachPrimary();
        if (_webView is { } wv)
        {
            if (wv.CoreWebView2 is { } core)
            {
                try { core.ContainsFullScreenElementChanged -= OnWebViewFullScreenChanged; } catch { }
                try { core.NavigationCompleted -= OnWebViewNavigationCompleted; } catch { }
            }
            if (ReferenceEquals(RootBorder.Child, wv))
            {
                RootBorder.Child = null;
            }
            try { wv.Dispose(); } catch { }
            _webView = null;
        }

        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
            using var proc = Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting)
        {
            PersistWindowBoundsNow();
            e.Cancel = true;
            switch (_orchestrator.CurrentSettings.CloseBehavior)
            {
                case CloseWindowBehavior.ExitApp:
                    ExitApplication();
                    break;
                case CloseWindowBehavior.HideToTray:
                    HideToTray();
                    break;
                default:
                    RestoreFromTray();
                    if (_webView?.CoreWebView2 is not null)
                    {
                        _bridge.PushEvent("window:closeRequested", null);
                    }
                    break;
            }
            return;
        }
        base.OnClosing(e);
    }

    internal string RequestTftHelperRestart()
    {
        if (_isExiting || _desktopPlannerPluginOperations != 0) return "busy";
        return _orchestrator.RequestTftHelperRestart(() =>
        {
            if (System.Windows.Application.Current is not App app || !app.TryQueueRestart()) return false;
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, (Action)ExitApplication);
            return true;
        });
    }

    private async void ExitApplication()
    {
        if (_isExiting) return;
        PersistWindowBoundsNow();
        _isExiting = true;
        _opponentLens.SetEnabled(false);
        EndDesktopPlannerShortcutCapture();
        _hwndSource?.RemoveHook(WindowProcHook);
        StopDesktopPlannerShortcut();
        _hotkeys?.Dispose();
        ClearDesktopPlanner();
        _trayService.Dispose();
        _taskbarBigIcon?.Dispose();
        _taskbarBigIcon = null;
        _taskbarSmallIcon?.Dispose();
        _taskbarSmallIcon = null;
        _toastWindow.Close();
        _automaticToastWindow.Close();
        _modePickerWindow.Close();
        _miniDashboardWindow.Close();
        _tftAugmentReviewWindow?.Close();
        ReleaseWebView();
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
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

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
