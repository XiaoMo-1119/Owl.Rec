using System.Runtime.InteropServices;
using OwlRec.Core.Models;
using Vortice.DXGI;

namespace OwlRec.Core.Capture;

public sealed class MonitorLocator
{
    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int GWL_STYLE = -16;
    private const uint WS_CAPTION = 0x00C00000;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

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

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public long reserved0;
        public long reserved1;
        public long reserved2;
        public long reserved3;
        public long reserved4;
        public long reserved5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    private static Dictionary<string, string> GetMonitorFriendlyNamesByGdiDevice()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) == 0 &&
                pathCount > 0 &&
                modeCount > 0)
            {
                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) == 0)
                {
                    for (var i = 0; i < pathCount; i++)
                    {
                        var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                        {
                            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                            {
                                type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                                adapterId = paths[i].sourceInfo.adapterId,
                                id = paths[i].sourceInfo.id
                            }
                        };
                        if (DisplayConfigGetDeviceInfo(ref srcName) != 0 || string.IsNullOrWhiteSpace(srcName.viewGdiDeviceName))
                        {
                            continue;
                        }

                        var tgtName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                        {
                            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                            {
                                type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                                adapterId = paths[i].targetInfo.adapterId,
                                id = paths[i].targetInfo.id
                            }
                        };

                        var gdi = srcName.viewGdiDeviceName.TrimEnd('\0');
                        if (DisplayConfigGetDeviceInfo(ref tgtName) == 0)
                        {
                            var friendly = tgtName.monitorFriendlyDeviceName?.TrimEnd('\0').Trim();
                            if (!string.IsNullOrWhiteSpace(friendly) && !map.ContainsKey(gdi))
                            {
                                map[gdi] = friendly;
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return map;
    }

    private static string ResolveFriendlyModel(string gdiDevice, IReadOnlyDictionary<string, string> ccdNames)
    {
        if (ccdNames.TryGetValue(gdiDevice, out var ccdModel) && !string.IsNullOrWhiteSpace(ccdModel))
        {
            return ccdModel;
        }

        try
        {
            var monDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(gdiDevice, 0, ref monDev, 0) && !string.IsNullOrWhiteSpace(monDev.DeviceString))
            {
                var devStr = monDev.DeviceString.Trim();
                if (!devStr.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase))
                {
                    return devStr;
                }
            }
        }
        catch { }

        return gdiDevice;
    }

    public IReadOnlyList<MonitorInfo> EnumerateMonitors()
    {
        var ccdNames = GetMonitorFriendlyNamesByGdiDevice();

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
                            var gdiDevice = desc.DeviceName.TrimEnd('\0');
                            var modelName = ResolveFriendlyModel(gdiDevice, ccdNames);
                            var displayName = !string.IsNullOrWhiteSpace(modelName)
                                ? $"{modelName} ({width}x{height})"
                                : $"{gdiDevice} ({width}x{height})";

                            dxgiList.Add(new MonitorInfo(
                                globalIdx,
                                displayName,
                                width,
                                height,
                                isPrimary,
                                gdiDevice,
                                modelName));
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
                var gdiDevice = mi.szDevice.TrimEnd('\0');
                var modelName = ResolveFriendlyModel(gdiDevice, ccdNames);
                var displayName = !string.IsNullOrWhiteSpace(modelName)
                    ? $"{modelName} ({w}x{h})"
                    : $"{gdiDevice} ({w}x{h})";
                win32List.Add(new MonitorInfo(idx++, displayName, w, h, primary, gdiDevice, modelName));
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
            if (string.Equals(mon.DeviceName, targetDevice, StringComparison.OrdinalIgnoreCase) ||
                mon.Name.StartsWith(targetDevice, StringComparison.OrdinalIgnoreCase))
            {
                return mon.Index;
            }
        }

        return fallbackIndex;
    }

    public bool IsWindowFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;

        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        var style = GetWindowLong(hwnd, GWL_STYLE);
        if (IsZoomed(hwnd) && (style & WS_CAPTION) == WS_CAPTION)
        {
            return false;
        }

        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT winRect, Marshal.SizeOf<RECT>()) != 0)
        {
            if (!GetWindowRect(hwnd, out winRect)) return false;
        }

        var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;

        var monWidth = mi.rcMonitor.Right - mi.rcMonitor.Left;
        var monHeight = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
        var winWidth = winRect.Right - winRect.Left;
        var winHeight = winRect.Bottom - winRect.Top;

        return winWidth >= monWidth - 8 &&
               winHeight >= monHeight - 8 &&
               winRect.Left <= mi.rcMonitor.Left + 8 &&
               winRect.Top <= mi.rcMonitor.Top + 8;
    }
}
