using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int IdSaveReplay = 9001;
    private const int IdToggleRec = 9002;
    private const int IdAddBookmark = 9003;

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;

    public event Action? SaveReplayPressed;
    public event Action? ToggleRecordingPressed;
    public event Action? AddBookmarkPressed;

    public GlobalHotkeyService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("無法建立 HwndSource。");
        _source.AddHook(WndProc);
    }

    public void ApplySettings(HotkeySettings settings)
    {
        UnregisterAll();
        TryRegister(IdSaveReplay, settings.SaveReplay);
        TryRegister(IdToggleRec, settings.ToggleRecording);
        TryRegister(IdAddBookmark, settings.AddBookmark);
    }

    private void TryRegister(int id, string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return;
        if (!TryParseHotkey(combo, out var mods, out var vk)) return;
        RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk);
    }

    private void UnregisterAll()
    {
        UnregisterHotKey(_hwnd, IdSaveReplay);
        UnregisterHotKey(_hwnd, IdToggleRec);
        UnregisterHotKey(_hwnd, IdAddBookmark);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case IdSaveReplay:
                    SaveReplayPressed?.Invoke();
                    handled = true;
                    break;
                case IdToggleRec:
                    ToggleRecordingPressed?.Invoke();
                    handled = true;
                    break;
                case IdAddBookmark:
                    AddBookmarkPressed?.Invoke();
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    public static bool TryParseHotkey(string combo, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        foreach (var part in parts[..^1])
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
            }
        }

        var keyToken = parts[^1];
        if (Enum.TryParse<Key>(keyToken, ignoreCase: true, out var key))
        {
            virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
            return virtualKey != 0;
        }

        return false;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
