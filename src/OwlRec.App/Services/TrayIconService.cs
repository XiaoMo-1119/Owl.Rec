using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using OwlRec.App.Overlay;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _idleIcon;
    private readonly Icon _recIcon;
    private readonly TrayMenuWindow _menuWindow;

    private string _language = "zh-TW";
    private string _lastStatusLabel = "Owl.Rec — 待命中";
    private RecorderState _lastState = RecorderState.Idle;
    private RecordingMode _lastRecordingMode = RecordingMode.Disabled;
    private bool _lastIsManualRecording;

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

        _notifyIcon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = _lastStatusLabel,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenRequested?.Invoke();
            }
            else if (e.Button == MouseButtons.Right)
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
            }
        };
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
        var isRec = status.State is RecorderState.Buffering or RecorderState.RecordingMatch;
        _notifyIcon.Icon = isRec ? _recIcon : _idleIcon;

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
        _notifyIcon.Text = label.Length > 63 ? label[..63] : label;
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
                    g.Clear(Color.Transparent);
                    g.DrawImage(src, 0, 0, 32, 32);

                    if (recordingDot)
                    {
                        using var ringBrush = new SolidBrush(Color.FromArgb(245, 9, 11, 18));
                        using var dotBrush = new SolidBrush(Color.FromArgb(240, 58, 56));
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _menuWindow.Close());
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _idleIcon.Dispose();
        _recIcon.Dispose();
    }
}
