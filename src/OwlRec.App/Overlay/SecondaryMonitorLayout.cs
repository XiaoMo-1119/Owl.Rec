using System.Runtime.InteropServices;

namespace OwlRec.App.Overlay;

internal readonly record struct DisplayMonitorBounds(
    IntPtr Handle,
    int Left,
    int Top,
    int Right,
    int Bottom,
    int WorkLeft,
    int WorkTop,
    int WorkRight,
    int WorkBottom,
    bool IsPrimary,
    uint Dpi);

internal static class SecondaryMonitorLayout
{
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    internal static DisplayMonitorBounds? SelectDashboardMonitor(
        IReadOnlyList<DisplayMonitorBounds> monitors,
        int preferredMonitorIndex,
        IntPtr activeGameMonitorHandle,
        int? capturedMonitorIndex = null)
    {
        if (monitors is null || monitors.Count == 0)
        {
            return null;
        }

        if (preferredMonitorIndex >= 0 && preferredMonitorIndex < monitors.Count)
        {
            return monitors[preferredMonitorIndex];
        }

        if (monitors.Count >= 2)
        {
            return SelectSecondaryMonitor(monitors, activeGameMonitorHandle, capturedMonitorIndex) ?? monitors[0];
        }

        return monitors[0];
    }

    internal static DisplayMonitorBounds? SelectSecondaryMonitor(
        IReadOnlyList<DisplayMonitorBounds> monitors,
        IntPtr activeGameMonitorHandle,
        int? capturedMonitorIndex = null)
    {
        if (monitors is null || monitors.Count < 2)
        {
            return null;
        }

        IntPtr? excludedHandle = null;

        if (activeGameMonitorHandle != IntPtr.Zero)
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].Handle == activeGameMonitorHandle)
                {
                    excludedHandle = monitors[i].Handle;
                    break;
                }
            }
        }

        if (!excludedHandle.HasValue &&
            capturedMonitorIndex is { } idx &&
            idx >= 0 &&
            idx < monitors.Count)
        {
            excludedHandle = monitors[idx].Handle;
        }

        if (!excludedHandle.HasValue)
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].IsPrimary)
                {
                    excludedHandle = monitors[i].Handle;
                    break;
                }
            }
        }

        if (!excludedHandle.HasValue)
        {
            excludedHandle = monitors[0].Handle;
        }

        DisplayMonitorBounds? firstOther = null;
        for (var i = 0; i < monitors.Count; i++)
        {
            var candidate = monitors[i];
            if (candidate.Handle == excludedHandle.Value)
            {
                continue;
            }

            firstOther ??= candidate;
            if (!candidate.IsPrimary)
            {
                return candidate;
            }
        }

        return firstOther;
    }

    internal static (int X, int Y, int Width, int Height)? ComputeCenteredPlacement(
        DisplayMonitorBounds monitor,
        double widthDip,
        double heightDip)
    {
        var workW = (long)monitor.WorkRight - monitor.WorkLeft;
        var workH = (long)monitor.WorkBottom - monitor.WorkTop;
        if (workW <= 0 || workW > int.MaxValue ||
            workH <= 0 || workH > int.MaxValue ||
            !double.IsFinite(widthDip) || widthDip <= 0 ||
            !double.IsFinite(heightDip) || heightDip <= 0)
        {
            return null;
        }

        var dpi = monitor.Dpi > 0 ? monitor.Dpi : 96u;
        var scale = dpi / 96.0;
        var pxW = (int)Math.Clamp(Math.Round(widthDip * scale, MidpointRounding.AwayFromZero), 1, workW);
        var pxH = (int)Math.Clamp(Math.Round(heightDip * scale, MidpointRounding.AwayFromZero), 1, workH);
        var x = monitor.WorkLeft + (int)(workW - pxW) / 2;
        var y = monitor.WorkTop + (int)(workH - pxH) / 2;
        return (x, y, pxW, pxH);
    }

    internal static (int X, int Y, int Width, int Height)? ComputeTopLeftPlacement(
        DisplayMonitorBounds monitor,
        double widthDip,
        double heightDip,
        double marginDip = 16)
    {
        var workW = (long)monitor.WorkRight - monitor.WorkLeft;
        var workH = (long)monitor.WorkBottom - monitor.WorkTop;
        if (workW <= 0 || workW > int.MaxValue ||
            workH <= 0 || workH > int.MaxValue ||
            !double.IsFinite(widthDip) || widthDip <= 0 ||
            !double.IsFinite(heightDip) || heightDip <= 0 ||
            !double.IsFinite(marginDip))
        {
            return null;
        }

        var dpi = monitor.Dpi > 0 ? monitor.Dpi : 96u;
        var scale = dpi / 96.0;
        var pxW = (int)Math.Clamp(Math.Round(widthDip * scale, MidpointRounding.AwayFromZero), 1, workW);
        var pxH = (int)Math.Clamp(Math.Round(heightDip * scale, MidpointRounding.AwayFromZero), 1, workH);
        var marginPx = (int)Math.Max(0, Math.Round(marginDip * scale, MidpointRounding.AwayFromZero));
        var maxX = Math.Max(monitor.WorkLeft, monitor.WorkRight - pxW);
        var maxY = Math.Max(monitor.WorkTop, monitor.WorkBottom - pxH);
        var x = Math.Clamp(monitor.WorkLeft + marginPx, monitor.WorkLeft, maxX);
        var y = Math.Clamp(monitor.WorkTop + marginPx, monitor.WorkTop, maxY);
        return (x, y, pxW, pxH);
    }

    internal static (int X, int Y)? ResolveSavedPlacement(
        IReadOnlyList<DisplayMonitorBounds> monitors,
        double? savedLeftPx,
        double? savedTopPx,
        int widthPx,
        int heightPx)
    {
        if (monitors is null || monitors.Count == 0 ||
            savedLeftPx is not { } rawX || !double.IsFinite(rawX) ||
            savedTopPx is not { } rawY || !double.IsFinite(rawY) ||
            widthPx <= 0 || heightPx <= 0)
        {
            return null;
        }

        var xInt = (int)Math.Round(rawX);
        var yInt = (int)Math.Round(rawY);
        var centerX = xInt + widthPx / 2;
        var centerY = yInt + heightPx / 2;

        DisplayMonitorBounds? owner = null;
        for (var i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            if (centerX >= m.Left && centerX < m.Right && centerY >= m.Top && centerY < m.Bottom)
            {
                owner = m;
                break;
            }
        }

        if (owner is null)
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                if (xInt >= m.Left && xInt < m.Right && yInt >= m.Top && yInt < m.Bottom)
                {
                    owner = m;
                    break;
                }
            }
        }

        if (owner is not { } target)
        {
            return null;
        }

        var maxX = Math.Max(target.WorkLeft, target.WorkRight - widthPx);
        var maxY = Math.Max(target.WorkTop, target.WorkBottom - heightPx);
        var clampedX = Math.Clamp(xInt, target.WorkLeft, maxX);
        var clampedY = Math.Clamp(yInt, target.WorkTop, maxY);
        return (clampedX, clampedY);
    }

    internal static bool ShouldShowMiniDashboard(
        bool miniDashboardEnabled,
        bool isHiddenToTray,
        bool isRecordingActive,
        bool dismissedForSession,
        bool hasTargetMonitor) =>
        miniDashboardEnabled && isHiddenToTray && isRecordingActive && !dismissedForSession && hasTargetMonitor;

    internal static string FormatElapsed(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return "00:00:00";
        }

        var totalSeconds = (long)Math.Floor(seconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var secs = totalSeconds % 60;
        return $"{hours:00}:{minutes:00}:{secs:00}";
    }

    internal static IntPtr GetMonitorHandleForWindow(IntPtr hwnd) =>
        hwnd == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

    internal static IReadOnlyList<DisplayMonitorBounds> EnumerateActiveMonitors()
    {
        var result = new List<DisplayMonitorBounds>();

        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(hMonitor, ref info))
                {
                    return true;
                }

                uint dpi = 96;
                try
                {
                    if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX >= 48)
                    {
                        dpi = dpiX;
                    }
                }
                catch { }

                result.Add(new DisplayMonitorBounds(
                    hMonitor,
                    info.rcMonitor.Left,
                    info.rcMonitor.Top,
                    info.rcMonitor.Right,
                    info.rcMonitor.Bottom,
                    info.rcWork.Left,
                    info.rcWork.Top,
                    info.rcWork.Right,
                    info.rcWork.Bottom,
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    dpi));
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return result;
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

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
