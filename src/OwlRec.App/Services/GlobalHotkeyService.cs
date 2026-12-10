using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OwlRec.Core.Models;

namespace OwlRec.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int IdSaveReplay = 9001;
    private const int IdToggleRec = 9002;
    private const int IdDesktopPlanner = 9003;
    private const int IdDesktopPlannerProbe = 9004;
    private const int IdModeChoice1 = 9101;
    private const int IdModeChoice2 = 9102;
    private const int IdModeChoice3 = 9103;
    private const int IdModeChoice4 = 9104;
    private const int IdModeChoice5 = 9105;
    private const int IdModeNum1 = 9111;
    private const int IdModeNum2 = 9112;
    private const int IdModeNum3 = 9113;
    private const int IdModeNum4 = 9114;
    private const int IdModeNum5 = 9115;
    private const int IdModeConfirm = 9120;

    private const int VK_RETURN = 0x0D;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_1 = 0x31;
    private const int VK_2 = 0x32;
    private const int VK_3 = 0x33;
    private const int VK_4 = 0x34;
    private const int VK_5 = 0x35;
    private const int VK_NUMPAD1 = 0x61;
    private const int VK_NUMPAD2 = 0x62;
    private const int VK_NUMPAD3 = 0x63;
    private const int VK_NUMPAD4 = 0x64;
    private const int VK_NUMPAD5 = 0x65;

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly Action<string>? _trace;
    private readonly Func<int, bool> _isPrimaryKeyDown;
    private readonly System.Threading.Timer _primaryPollTimer;
    private readonly object _primaryGate = new();
    private readonly Dictionary<int, Shortcut> _primaryShortcuts = [];
    private (string? Replay, string? Record)? _appliedShortcuts;
    private bool _primaryCaptureSuspended;
    private readonly DispatcherTimer _modePickerPollTimer;
    private readonly bool[] _prevChoiceDown = new bool[6];
    private readonly long[] _lastChoiceTick = new long[6];
    private bool _prevConfirmDown;
    private long _lastConfirmTick;
    private bool _modePickerActive;
    private bool _modePickerSupportsHighlights = true;
    private bool _modePickerSupportsFullGame = true;
    private string? _registeredDesktopPlanner;

    private sealed class Shortcut(uint modifiers, int key, bool down)
    {
        public uint Modifiers { get; } = modifiers;
        public int Key { get; } = key;
        public bool WasDown { get; set; } = down;
        public bool DispatchedWhileDown { get; set; } = down;
        public long LastDispatchTick { get; set; } = -1000;
    }

    public event Action? SaveReplayPressed;
    public event Action? ToggleRecordingPressed;
    public event Action? DesktopPlannerPressed;
    public event Action<int>? ModePickerChoicePressed;
    public event Action? ModePickerConfirmPressed;
    internal bool ModePickerActive => _modePickerActive;

    public GlobalHotkeyService(IntPtr hwnd, Action<string>? trace = null)
        : this(hwnd, trace, IsVkDown)
    {
    }

    internal GlobalHotkeyService(IntPtr hwnd, Action<string>? trace, Func<int, bool> isPrimaryKeyDown)
    {
        _hwnd = hwnd;
        _trace = trace;
        _isPrimaryKeyDown = isPrimaryKeyDown;
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("無法建立 HwndSource。");
        _source.AddHook(WndProc);

        _primaryPollTimer = new System.Threading.Timer(_ => OnPrimaryPollTick());

        _modePickerPollTimer = new DispatcherTimer(DispatcherPriority.Input, _source.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(12)
        };
        _modePickerPollTimer.Tick += OnModePickerPollTick;
    }

    public void ApplySettings(HotkeySettings settings)
    {
        if (_primaryCaptureSuspended) return;
        var shortcuts = (settings.SaveReplay, settings.ToggleRecording);
        if (_appliedShortcuts == shortcuts) return;
        lock (_primaryGate)
        {
            _appliedShortcuts = shortcuts;
            UnregisterPrimaryHotkeys();
            TryRegister(IdSaveReplay, settings.SaveReplay);
            TryRegister(IdToggleRec, settings.ToggleRecording);
            if (_primaryShortcuts.Count > 0) _primaryPollTimer.Change(0, 8);
        }
    }

    internal void SetPrimaryCaptureSuspended(bool suspended, HotkeySettings settings)
    {
        if (_primaryCaptureSuspended == suspended) return;
        _primaryCaptureSuspended = suspended;
        _appliedShortcuts = null;
        if (suspended) UnregisterPrimaryHotkeys();
        else ApplySettings(settings);
    }

    internal static bool IsDesktopPlannerShortcut(string? combo) => DesktopPlannerShortcut.TryParse(combo, out _);

    internal static bool ConflictsWithDesktopPlanner(string combo, HotkeySettings settings, string? tftReroll, string? tftBuyXp) =>
        DesktopPlannerShortcut.TryParse(combo, out var binding) &&
        (new[] { settings.SaveReplay, settings.ToggleRecording, settings.AddBookmark }.Any(other =>
            !string.IsNullOrWhiteSpace(other) &&
            ((TryParseHotkey(other, out var m, out var k) && (m, k) == (binding.Modifiers, binding.VirtualKey)) ||
             (DesktopPlannerShortcut.TryParse(other, out var alternate) && alternate == binding))) ||
         new[] { tftReroll, tftBuyXp }.Any(other => ConflictsWithTftKey(other, binding)));

    private static bool ConflictsWithTftKey(string? mapped, DesktopPlannerShortcut binding)
    {
        var key = mapped?.Trim();
        if (string.IsNullOrEmpty(key)) return false;
        // Treat TFT's single shop keys as reserved even with modifiers: the game may handle the key itself.
        if (key.Length == 1 && char.ToUpperInvariant(key[0]) == binding.VirtualKey) return true;
        return TryParseHotkey(key, out var mods, out var vk) && binding.VirtualKey == vk &&
               (mods == 0 || mods == binding.Modifiers);
    }

    internal bool CanRegisterDesktopPlannerShortcut(DesktopPlannerShortcut binding)
    {
        if (_modePickerActive) return false;
        if (_registeredDesktopPlanner == binding.Canonical) return true;
        // A temporary distinct ID does not dispatch planner actions, even if Windows queues a message.
        if (!RegisterHotKey(_hwnd, IdDesktopPlannerProbe, binding.Modifiers | MOD_NOREPEAT, binding.VirtualKey)) return false;
        UnregisterHotKey(_hwnd, IdDesktopPlannerProbe);
        return true;
    }

    // No polling fallback: a reserved shortcut must fail closed when Windows cannot register it.
    public bool SetDesktopPlannerShortcut(string? combo)
    {
        if (!DesktopPlannerShortcut.TryParse(combo, out var binding))
        {
            UnregisterDesktopPlanner();
            return false;
        }
        if (_registeredDesktopPlanner == binding.Canonical) return true;
        UnregisterDesktopPlanner();
        if (!RegisterHotKey(_hwnd, IdDesktopPlanner, binding.Modifiers | MOD_NOREPEAT, binding.VirtualKey)) return false;
        _registeredDesktopPlanner = binding.Canonical;
        return true;
    }

    private void UnregisterDesktopPlanner()
    {
        if (_registeredDesktopPlanner is not null) UnregisterHotKey(_hwnd, IdDesktopPlanner);
        _registeredDesktopPlanner = null;
    }

    public void RegisterModePickerHotkeys(bool supportsFullGame = true, bool supportsHighlights = true)
    {
        UnregisterModePickerHotkeys();
        _modePickerSupportsFullGame = supportsFullGame;
        _modePickerSupportsHighlights = supportsHighlights;
        _modePickerActive = true;
        Array.Clear(_lastChoiceTick);
        _lastConfirmTick = 0;

        // Seed initial key states so chords already held before opening never trigger falsely.
        var comboMod = IsVkDown(VK_CONTROL) && !IsVkDown(VK_MENU) && !IsVkDown(VK_SHIFT);
        for (int choice = 1; choice <= 5; choice++)
        {
            if ((choice == 1 && !_modePickerSupportsHighlights) || (choice == 3 && !_modePickerSupportsFullGame)) continue;
            var topState = GetAsyncKeyState(VK_1 + (choice - 1));
            var numState = GetAsyncKeyState(VK_NUMPAD1 + (choice - 1));
            _prevChoiceDown[choice] = comboMod && (((topState & 0x8000) != 0) || ((numState & 0x8000) != 0));
        }
        var retState = GetAsyncKeyState(VK_RETURN);
        _prevConfirmDown = comboMod && ((retState & 0x8000) != 0);

        Span<(int Id, uint Vk)> items =
        [
            (IdModeChoice1, VK_1),
            (IdModeChoice2, VK_2),
            (IdModeChoice3, VK_3),
            (IdModeChoice4, VK_4),
            (IdModeChoice5, VK_5),
            (IdModeNum1, VK_NUMPAD1),
            (IdModeNum2, VK_NUMPAD2),
            (IdModeNum3, VK_NUMPAD3),
            (IdModeNum4, VK_NUMPAD4),
            (IdModeNum5, VK_NUMPAD5),
            (IdModeConfirm, VK_RETURN)
        ];

        foreach (var (id, vk) in items)
        {
            if (!_modePickerSupportsHighlights && (id is IdModeChoice1 or IdModeNum1)) continue;
            if (!_modePickerSupportsFullGame && (id is IdModeChoice3 or IdModeNum3)) continue;
            RegisterHotKey(_hwnd, id, MOD_CONTROL | MOD_NOREPEAT, vk);
        }

        // Fallback key-state polling while the Mode Picker OSD is open so Ctrl+1..4 / Ctrl+Enter
        // always respond even when a game or another app claims Ctrl+1..4 or runs elevated.
        _modePickerPollTimer.Start();
    }

    public void UnregisterModePickerHotkeys()
    {
        _modePickerActive = false;
        _modePickerPollTimer.Stop();
        Array.Clear(_prevChoiceDown);
        _prevConfirmDown = false;

        UnregisterHotKey(_hwnd, IdModeChoice1);
        UnregisterHotKey(_hwnd, IdModeChoice2);
        UnregisterHotKey(_hwnd, IdModeChoice3);
        UnregisterHotKey(_hwnd, IdModeChoice4);
        UnregisterHotKey(_hwnd, IdModeChoice5);
        UnregisterHotKey(_hwnd, IdModeNum1);
        UnregisterHotKey(_hwnd, IdModeNum2);
        UnregisterHotKey(_hwnd, IdModeNum3);
        UnregisterHotKey(_hwnd, IdModeNum4);
        UnregisterHotKey(_hwnd, IdModeNum5);
        UnregisterHotKey(_hwnd, IdModeConfirm);
    }

    private void OnModePickerPollTick(object? sender, EventArgs e)
    {
        if (!_modePickerActive) return;

        var ctrlDown = IsVkDown(VK_CONTROL);
        var altDown = IsVkDown(VK_MENU);
        var shiftDown = IsVkDown(VK_SHIFT);
        var comboMod = ctrlDown && !altDown && !shiftDown;

        for (int choice = 1; choice <= 5; choice++)
        {
            if ((choice == 1 && !_modePickerSupportsHighlights) || (choice == 3 && !_modePickerSupportsFullGame)) continue;
            var isDown = comboMod && (IsVkDown(VK_1 + (choice - 1)) || IsVkDown(VK_NUMPAD1 + (choice - 1)));
            var rising = isDown && !_prevChoiceDown[choice];
            _prevChoiceDown[choice] = isDown;

            if (rising)
            {
                EmitModeChoiceDebounced(choice);
            }
        }

        var confirmDown = comboMod && IsVkDown(VK_RETURN);
        var confirmRising = confirmDown && !_prevConfirmDown;
        _prevConfirmDown = confirmDown;
        if (confirmRising)
        {
            EmitModeConfirmDebounced();
        }
    }

    private void EmitModeChoiceDebounced(int choice)
    {
        if (!_modePickerActive || choice is < 1 or > 5 ||
            (choice == 1 && !_modePickerSupportsHighlights) || (choice == 3 && !_modePickerSupportsFullGame)) return;
        var now = Environment.TickCount64;
        if (now - _lastChoiceTick[choice] < 160) return;
        _lastChoiceTick[choice] = now;
        _prevChoiceDown[choice] = true;
        ModePickerChoicePressed?.Invoke(choice);
    }

    private void EmitModeConfirmDebounced()
    {
        if (!_modePickerActive) return;
        var now = Environment.TickCount64;
        if (now - _lastConfirmTick < 160) return;
        _lastConfirmTick = now;
        _prevConfirmDown = true;
        ModePickerConfirmPressed?.Invoke();
    }

    private static bool IsVkDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void TryRegister(int id, string? combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return;
        if (!TryParseHotkey(combo, out var mods, out var vk)) return;
        if (id == IdToggleRec &&
            !string.IsNullOrWhiteSpace(_appliedShortcuts?.Replay) &&
            TryParseHotkey(_appliedShortcuts.Value.Replay!, out var replayMods, out var replayVk) &&
            (mods, vk) == (replayMods, replayVk)) return;

        var registered = RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk);
        var registrationError = registered ? 0 : Marshal.GetLastPInvokeError();
        _primaryShortcuts[id] = new Shortcut(mods, (int)vk, _isPrimaryKeyDown((int)vk));
        _trace?.Invoke($"Register {combo}: win32={registered}, error={registrationError}; polling enabled");
    }

    private void OnPrimaryPollTick()
    {
        lock (_primaryGate)
        {
            if (_primaryShortcuts.Count == 0) return;
            var modifiers = (_isPrimaryKeyDown(VK_CONTROL) ? MOD_CONTROL : 0) |
                            (_isPrimaryKeyDown(VK_SHIFT) ? MOD_SHIFT : 0) |
                            (_isPrimaryKeyDown(VK_MENU) ? MOD_ALT : 0) |
                            (_isPrimaryKeyDown(0x5B) || _isPrimaryKeyDown(0x5C) ? MOD_WIN : 0);
            PollPrimaryShortcut(IdSaveReplay, modifiers);
            PollPrimaryShortcut(IdToggleRec, modifiers);
        }
    }

    private void PollPrimaryShortcut(int id, uint modifiers)
    {
        if (!_primaryShortcuts.TryGetValue(id, out var shortcut)) return;
        var down = _isPrimaryKeyDown(shortcut.Key);
        var pressed = down && !shortcut.WasDown && modifiers == shortcut.Modifiers;
        shortcut.WasDown = down;
        if (!down) shortcut.DispatchedWhileDown = false;
        if (pressed) DispatchPrimaryShortcut(id, shortcut, "poll");
    }

    private void ReceivePrimaryHotkey(int id, IntPtr messageKeys)
    {
        lock (_primaryGate)
        {
            if (!_primaryShortcuts.TryGetValue(id, out var shortcut)) return;
            var keys = (uint)messageKeys.ToInt64();
            if ((keys >> 16) != shortcut.Key || (keys & 0xF) != shortcut.Modifiers) return;
            shortcut.WasDown = _isPrimaryKeyDown(shortcut.Key);
            if (!shortcut.WasDown) shortcut.DispatchedWhileDown = false;
            var now = Environment.TickCount64;
            var age = unchecked((int)now - GetMessageTime());
            DispatchPrimaryShortcut(id, shortcut, "WM_HOTKEY", age >= 0 ? now - age : now);
        }
    }

    private void DispatchPrimaryShortcut(int id, Shortcut shortcut, string source, long? pressedAt = null)
    {
        // Both Windows delivery and polling may see the same tap.
        var tick = pressedAt ?? Environment.TickCount64;
        if (shortcut.DispatchedWhileDown || tick - shortcut.LastDispatchTick < 85 || _source.Dispatcher.HasShutdownStarted) return;
        shortcut.LastDispatchTick = tick;
        shortcut.DispatchedWhileDown = shortcut.WasDown;
        _source.Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)(() =>
        {
            lock (_primaryGate)
            {
                if (!_primaryShortcuts.TryGetValue(id, out var registered) || registered != shortcut) return;
            }
            _trace?.Invoke($"{(id == IdSaveReplay ? "Replay/bookmark" : "Toggle recording")} via {source}");
            if (id == IdSaveReplay) SaveReplayPressed?.Invoke();
            else ToggleRecordingPressed?.Invoke();
        }));
    }

    private void UnregisterPrimaryHotkeys()
    {
        _primaryPollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        lock (_primaryGate) _primaryShortcuts.Clear();
        UnregisterHotKey(_hwnd, IdSaveReplay);
        UnregisterHotKey(_hwnd, IdToggleRec);
    }

    private void UnregisterAll()
    {
        UnregisterPrimaryHotkeys();
        UnregisterModePickerHotkeys();
        UnregisterDesktopPlanner();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case IdSaveReplay:
                case IdToggleRec:
                    ReceivePrimaryHotkey(wParam.ToInt32(), lParam);
                    handled = true;
                    break;
                case IdDesktopPlanner:
                    if (DesktopPlannerShortcut.TryParse(_registeredDesktopPlanner, out var binding))
                    {
                        var keys = (uint)lParam.ToInt64();
                        if ((keys >> 16) == binding.VirtualKey && (keys & 0xF) == binding.Modifiers && !_modePickerActive) DesktopPlannerPressed?.Invoke();
                    }
                    handled = true;
                    break;
                case IdModeChoice1:
                case IdModeChoice2:
                case IdModeChoice3:
                case IdModeChoice4:
                case IdModeChoice5:
                    EmitModeChoiceDebounced(wParam.ToInt32() - 9100);
                    handled = true;
                    break;
                case IdModeNum1:
                case IdModeNum2:
                case IdModeNum3:
                case IdModeNum4:
                case IdModeNum5:
                    EmitModeChoiceDebounced(wParam.ToInt32() - 9110);
                    handled = true;
                    break;
                case IdModeConfirm:
                    EmitModeConfirmDebounced();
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
        _primaryPollTimer.Dispose();
        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetMessageTime();
}
