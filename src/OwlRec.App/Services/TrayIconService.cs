using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using OwlRec.App.Overlay;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed class TrayIconService : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_TRAYICON = WM_APP + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const int TrayIconId = 1;
    private static readonly uint WmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _messageWindow;
    private readonly Icon _idleIcon;
    private readonly Icon _recIcon;
    private readonly TrayMenuWindow _menuWindow;

    private string _language = "zh-TW";
    private string _lastStatusLabel = "Owl.Rec — 待命中";
    private string _lastTrayLabel = "Owl.Rec — 待命中";
    private bool _lastTrayIsRec;
    private RecorderState _lastState = RecorderState.Idle;
    private RecordingMode _lastRecordingMode = RecordingMode.Disabled;
    private bool _lastIsManualRecording;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? SaveReplayRequested;
    public event Action? ToggleRecordingRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _idleIcon = CreateOwlRecIcon(recordingDot: false);
        _recIcon = CreateOwlRecIcon(recordingDot: true);

        _menuWindow = new TrayMenuWindow();
        _menuWindow.OpenRequested += () => OpenRequested?.Invoke();
        _menuWindow.SettingsRequested += () => SettingsRequested?.Invoke();
        _menuWindow.SaveReplayRequested += () => SaveReplayRequested?.Invoke();
        _menuWindow.ToggleRecordingRequested += () => ToggleRecordingRequested?.Invoke();
        _menuWindow.ExitRequested += () => ExitRequested?.Invoke();

        // Use an invisible top-level HwndSource (not HWND_MESSAGE) so Explorer TaskbarCreated broadcasts arrive cleanly.
        var parameters = new HwndSourceParameters("OwlRecTrayMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000) // WS_POPUP
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
        AddOrUpdateNotifyIcon(NIM_ADD, _idleIcon, _lastStatusLabel);
    }

    public void SetLanguage(string lang)
    {
        _language = lang switch
        {
            "zh-CN" => "zh-CN",
            "en" => "en",
            _ => "zh-TW"
        };
    }

    public void UpdateStatus(RecorderStatusSnapshot status, int replaySeconds)
    {
        if (_disposed) return;
        var isRec = status.State is RecorderState.Buffering or RecorderState.RecordingMatch;

        var label = _language switch
        {
            "zh-CN" => status.State switch
            {
                RecorderState.Buffering => $"Owl.Rec — 重播待机中 ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"Owl.Rec — 录制中 ({status.ActiveGameName})",
                RecorderState.Error => "Owl.Rec — 异常",
                _ => "Owl.Rec — 待命中"
            },
            "en" => status.State switch
            {
                RecorderState.Buffering => $"Owl.Rec — Replay Standby ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"Owl.Rec — Recording ({status.ActiveGameName})",
                RecorderState.Error => "Owl.Rec — Error",
                _ => "Owl.Rec — Ready"
            },
            _ => status.State switch
            {
                RecorderState.Buffering => $"Owl.Rec — 重播待機中 ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"Owl.Rec — 錄影中 ({status.ActiveGameName})",
                RecorderState.Error => "Owl.Rec — 異常",
                _ => "Owl.Rec — 待命中"
            }
        };

        _lastStatusLabel = label;
        _lastState = status.State;
        _lastRecordingMode = status.RecordingMode;
        _lastIsManualRecording = status.IsManualRecording;
        if (isRec != _lastTrayIsRec || !string.Equals(label, _lastTrayLabel, StringComparison.Ordinal))
        {
            _lastTrayIsRec = isRec;
            _lastTrayLabel = label;
            AddOrUpdateNotifyIcon(NIM_MODIFY, isRec ? _recIcon : _idleIcon, label);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (WmTaskbarCreated != 0 && (uint)msg == WmTaskbarCreated && !_disposed)
        {
            var isRec = _lastState is RecorderState.Buffering or RecorderState.RecordingMatch;
            AddOrUpdateNotifyIcon(NIM_ADD, isRec ? _recIcon : _idleIcon, _lastStatusLabel);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON && wParam.ToInt32() == TrayIconId && !_disposed)
        {
            var mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WM_LBUTTONUP)
            {
                OpenRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _menuWindow.UpdateState(
                        _language,
                        _lastStatusLabel,
                        _lastState,
                        _lastRecordingMode,
                        _lastIsManualRecording);
                    _menuWindow.ShowAtCursor();
                });
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void AddOrUpdateNotifyIcon(uint message, Icon icon, string tip)
    {
        if (_disposed) return;
        if (!_messageWindow.Dispatcher.CheckAccess())
        {
            _messageWindow.Dispatcher.BeginInvoke(() => AddOrUpdateNotifyIcon(message, icon, tip));
            return;
        }
        if (_messageWindow.Handle == IntPtr.Zero) return;
        var safeTip = tip.Length > 127 ? tip[..127] : tip;
        var nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _messageWindow.Handle,
            uID = TrayIconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = icon.Handle,
            szTip = safeTip
        };
        Shell_NotifyIcon(message, ref nid);
    }

    private static Icon CreateOwlRecIcon(bool recordingDot)
    {
        try
        {
            var resourceInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/owlrec-logo.png"));
            if (resourceInfo?.Stream is not null)
            {
                using var stream = resourceInfo.Stream;
                using var src = new Bitmap(stream);
                using var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(System.Drawing.Color.Transparent);
                    g.DrawImage(src, 0, 0, 32, 32);

                    if (recordingDot)
                    {
                        using var ringBrush = new SolidBrush(System.Drawing.Color.FromArgb(245, 9, 11, 18));
                        using var dotBrush = new SolidBrush(System.Drawing.Color.FromArgb(240, 58, 56));
                        g.FillEllipse(ringBrush, 19, 19, 12, 12);
                        g.FillEllipse(dotBrush, 21, 21, 8, 8);
                    }
                }

                var hIcon = bmp.GetHicon();
                try
                {
                    using var tempIcon = Icon.FromHandle(hIcon);
                    return (Icon)tempIcon.Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
        catch { }

        if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
        {
            var assoc = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            if (assoc is not null) return assoc;
        }

        return SystemIcons.Application;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _messageWindow.Handle,
            uID = TrayIconId
        };
        if (_messageWindow.Handle != IntPtr.Zero)
        {
            Shell_NotifyIcon(NIM_DELETE, ref nid);
        }

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _menuWindow.Close());
        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
        _idleIcon.Dispose();
        _recIcon.Dispose();
    }
}
