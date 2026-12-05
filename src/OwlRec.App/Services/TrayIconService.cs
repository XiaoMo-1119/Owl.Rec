using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _idleIcon;
    private readonly Icon _recIcon;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _saveReplayItem;
    private readonly ToolStripMenuItem _toggleRecItem;
    private readonly ToolStripMenuItem _exitItem;
    private string _language = "zh-TW";

    public event Action? OpenRequested;
    public event Action? SaveReplayRequested;
    public event Action? ToggleRecordingRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _idleIcon = CreateOwlRecIcon(recordingDot: false);
        _recIcon = CreateOwlRecIcon(recordingDot: true);

        var menu = new ContextMenuStrip();
        _openItem = new ToolStripMenuItem("開啟 OWLREC");
        _openItem.Click += (_, _) => OpenRequested?.Invoke();

        _saveReplayItem = new ToolStripMenuItem("儲存即時重播");
        _saveReplayItem.Click += (_, _) => SaveReplayRequested?.Invoke();

        _toggleRecItem = new ToolStripMenuItem("開始手動錄影");
        _toggleRecItem.Click += (_, _) => ToggleRecordingRequested?.Invoke();

        _exitItem = new ToolStripMenuItem("結束 OWLREC");
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(_openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_saveReplayItem);
        menu.Items.Add(_toggleRecItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = "OWLREC — 待命中",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenRequested?.Invoke();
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

        _openItem.Text = _language switch
        {
            "zh-CN" => "打开 OWLREC",
            "en" => "Open OWLREC",
            _ => "開啟 OWLREC"
        };
        _exitItem.Text = _language switch
        {
            "zh-CN" => "退出 OWLREC",
            "en" => "Exit OWLREC",
            _ => "結束 OWLREC"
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
                RecorderState.Buffering => $"OWLREC — 缓冲中 ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"OWLREC — 录制中 ({status.ActiveGameName})",
                RecorderState.Error => "OWLREC — 异常",
                _ => "OWLREC — 待命中"
            },
            "en" => status.State switch
            {
                RecorderState.Buffering => $"OWLREC — Buffering ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"OWLREC — Recording ({status.ActiveGameName})",
                RecorderState.Error => "OWLREC — Error",
                _ => "OWLREC — Ready"
            },
            _ => status.State switch
            {
                RecorderState.Buffering => $"OWLREC — 緩衝中 ({status.ActiveGameName})",
                RecorderState.RecordingMatch => $"OWLREC — 錄影中 ({status.ActiveGameName})",
                RecorderState.Error => "OWLREC — 異常",
                _ => "OWLREC — 待命中"
            }
        };
        _notifyIcon.Text = label.Length > 63 ? label[..63] : label;
        _saveReplayItem.Text = _language switch
        {
            "zh-CN" => $"保存前 {replaySeconds} 秒回放",
            "en" => $"Save Last {replaySeconds}s Replay",
            _ => $"儲存前 {replaySeconds} 秒重播"
        };
        _toggleRecItem.Text = _language switch
        {
            "zh-CN" => status.IsManualRecording ? "停止手动录制" : "开始手动录制",
            "en" => status.IsManualRecording ? "Stop Recording" : "Start Recording",
            _ => status.IsManualRecording ? "停止手動錄影" : "開始手動錄影"
        };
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
                        using var ringBrush = new SolidBrush(Color.FromArgb(240, 9, 11, 18));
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
        catch
        {
            // Fall through to executable icon or geometric fallback.
        }

        if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
        {
            var assoc = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            if (assoc is not null)
            {
                return assoc;
            }
        }

        return SystemIcons.Application;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _idleIcon.Dispose();
        _recIcon.Dispose();
    }
}
