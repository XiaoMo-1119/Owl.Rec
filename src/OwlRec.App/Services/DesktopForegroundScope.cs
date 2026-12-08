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

    internal static bool IsMainProcessForeground() => GetForegroundProcessId() == Environment.ProcessId;

    internal static bool IsPlannerGameForeground(string? activeGame, bool listening)
    {
        var pid = GetForegroundProcessId();
        if (!listening || pid == 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return IsPlannerShortcutScope(listening, ownProcess: false, process.ProcessName, activeGame);
        }
        catch { return false; }
    }

    private static uint GetForegroundProcessId()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    internal static bool IsPlannerShortcutScope(bool listening, bool ownProcess, string? executable, string? activeGame) =>
        listening && !ownProcess && IsEligibleGame(executable, activeGame);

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

// Keeps the active Settings popup alone: only exiting an actual TFT foreground scope
// requests recall dismissal; the optional plugin owns deciding if its window is a recall.
internal sealed class DesktopPlannerForegroundTransition
{
    private bool _wasTftForeground;

    internal bool Update(bool isTftForeground)
    {
        var needsDismissal = _wasTftForeground && !isTftForeground;
        _wasTftForeground = isTftForeground;
        return needsDismissal;
    }
}
