using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OwlRec.App.Services;

// Out-of-context Windows foreground notification only. No code injection, keyboard monitors, or polling.
internal sealed class DesktopForegroundScope(Action changed) : IDisposable
{
    private const uint EventForeground = 3;
    private readonly WindowEvent _callback = (_, _, _, _, _, _, _) => changed();
    private IntPtr _subscription;

    internal bool TryStart()
    {
        if (_subscription == IntPtr.Zero)
            _subscription = SetWinEventHook(EventForeground, EventForeground, IntPtr.Zero, _callback, 0, 0, 0);
        return _subscription != IntPtr.Zero;
    }

    internal static bool IsEligible(string? activeGame, bool allowGame)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return true;
        if (!allowGame || pid == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return IsEligibleGame(process.ProcessName, activeGame);
        }
        catch { return false; }
    }

    internal static bool IsEligibleGame(string? executable, string? activeGame) =>
        string.Equals(executable, "TFTClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(executable, "League of Legends", StringComparison.OrdinalIgnoreCase) && activeGame == "tft");

    public void Dispose()
    {
        if (_subscription == IntPtr.Zero) return;
        UnhookWinEvent(_subscription);
        _subscription = IntPtr.Zero;
    }

    private delegate void WindowEvent(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int child, uint threadId, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr module, WindowEvent callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
