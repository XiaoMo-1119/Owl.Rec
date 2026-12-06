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
    private const int IdModeChoice1 = 9101;
    private const int IdModeChoice2 = 9102;
    private const int IdModeChoice3 = 9103;
    private const int IdModeChoice4 = 9104;

    private const uint VK_1 = 0x31;
    private const uint VK_2 = 0x32;
    private const uint VK_3 = 0x33;
    private const uint VK_4 = 0x34;

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;

    public event Action? SaveReplayPressed;
    public event Action? ToggleRecordingPressed;
    public event Action<int>? ModePickerChoicePressed;

    public GlobalHotkeyService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("無法建立 HwndSource。");
        _source.AddHook(WndProc);
    }

    public void ApplySettings(HotkeySettings settings)
    {
        UnregisterPrimaryHotkeys();
        TryRegister(IdSaveReplay, settings.SaveReplay);
        TryRegister(IdToggleRec, settings.ToggleRecording);
    }

    public void RegisterModePickerHotkeys()
    {
        UnregisterModePickerHotkeys();
        Span<(int Id, uint Vk)> items =
        [
            (IdModeChoice1, VK_1),
            (IdModeChoice2, VK_2),
            (IdModeChoice3, VK_3),
            (IdModeChoice4, VK_4)
        ];

        foreach (var (id, vk) in items)
        {
            if (!RegisterHotKey(_hwnd, id, MOD_CONTROL | MOD_NOREPEAT, vk))
            {
                // Fallback if Ctrl+<digit> is already bound by user/another app.
                RegisterHotKey(_hwnd, id, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, vk);
            }
        }
    }

    public void UnregisterModePickerHotkeys()
    {
        UnregisterHotKey(_hwnd, IdModeChoice1);
        UnregisterHotKey(_hwnd, IdModeChoice2);
        UnregisterHotKey(_hwnd, IdModeChoice3);
        UnregisterHotKey(_hwnd, IdModeChoice4);
    }

    private void TryRegister(int id, string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return;
        if (!TryParseHotkey(combo, out var mods, out var vk)) return;
        RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk);
    }

    private void UnregisterPrimaryHotkeys()
    {
        UnregisterHotKey(_hwnd, IdSaveReplay);
        UnregisterHotKey(_hwnd, IdToggleRec);
    }

    private void UnregisterAll()
    {
        UnregisterPrimaryHotkeys();
        UnregisterModePickerHotkeys();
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
                case IdModeChoice1:
                case IdModeChoice2:
                case IdModeChoice3:
                case IdModeChoice4:
                    ModePickerChoicePressed?.Invoke(wParam.ToInt32() - 9100);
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
