using System.Runtime.InteropServices;
using OwlRec.Core.Models;
using Vortice.DXGI;

namespace OwlRec.Core.Capture;

public sealed class MonitorLocator
{
    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    public IReadOnlyList<MonitorInfo> EnumerateMonitors()
    {
        // Prefer DXGI output order so indices match FFmpeg's ddagrab=output_idx={idx}.
        try
        {
            var dxgiList = new List<MonitorInfo>();
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            var globalIdx = 0;

            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    {
                        using (output)
                        {
                            var desc = output.Description;
                            var bounds = desc.DesktopCoordinates;
                            var width = bounds.Right - bounds.Left;
                            var height = bounds.Bottom - bounds.Top;
                            var isPrimary = bounds.Left == 0 && bounds.Top == 0;
                            dxgiList.Add(new MonitorInfo(
                                globalIdx,
                                $"{desc.DeviceName.TrimEnd('\0')} ({width}x{height})",
                                width,
                                height,
                                isPrimary));
                            globalIdx++;
                        }
                    }
                }
            }

            if (dxgiList.Count > 0)
            {
                return dxgiList;
            }
        }
        catch
        {
            // Fall back to Win32 EnumDisplayMonitors if DXGI is unavailable.
        }

        var win32List = new List<MonitorInfo>();
        var idx = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                var w = mi.rcMonitor.Right - mi.rcMonitor.Left;
                var h = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                var primary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                win32List.Add(new MonitorInfo(idx++, $"{mi.szDevice.TrimEnd('\0')} ({w}x{h})", w, h, primary));
            }
            return true;
        }, IntPtr.Zero);

        return win32List;
    }

    public int ResolveMonitorIndexForWindow(IntPtr hwnd, int fallbackIndex = 0)
    {
        if (hwnd == IntPtr.Zero)
        {
            hwnd = GetForegroundWindow();
        }

        if (hwnd == IntPtr.Zero)
        {
            return fallbackIndex;
        }

        var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi))
        {
            return fallbackIndex;
        }

        var targetDevice = mi.szDevice.TrimEnd('\0');
        var monitors = EnumerateMonitors();
        foreach (var mon in monitors)
        {
            if (mon.Name.StartsWith(targetDevice, StringComparison.OrdinalIgnoreCase))
            {
                return mon.Index;
            }
        }

        return fallbackIndex;
    }

    public bool IsWindowFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(hwnd, out var winRect)) return false;

        var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;

        var monWidth = mi.rcMonitor.Right - mi.rcMonitor.Left;
        var monHeight = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
        var winWidth = winRect.Right - winRect.Left;
        var winHeight = winRect.Bottom - winRect.Top;

        return winWidth >= monWidth * 0.95 && winHeight >= monHeight * 0.95;
    }
}
