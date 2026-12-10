using System.Runtime.InteropServices;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

/// <summary>
/// Tracks external Win32 mouse clicks inside TFT's augment/shop regions and D/F hotkeys
/// only while the game process owns the foreground window. Performs zero DLL injection,
/// hooks, or memory reading.
/// </summary>
internal sealed class TftAugmentClickTracker : IAsyncDisposable
{
    private const int VkLbutton = 0x01;
    private const int VkReturn = 0x0D;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12; // Alt
    private const int VkEscape = 0x1B;
    private const int VkLwin = 0x5B;
    private const int VkRwin = 0x5C;
    private const int VkD = 0x44; // Default TFT Reroll hotkey
    private const int VkF = 0x46; // Default TFT Buy XP hotkey
    private const int PollIntervalMs = 25;
    private const int MaxBufferedHints = 500;
    private const int MaxBufferedShopActions = 2000;
    private const double SameSlotDebounceSeconds = 0.25;
    private const double ChatAutoCloseSeconds = 25.0;

    private readonly object _gate = new();
    private readonly List<TftAugmentClickHint> _hints = [];
    private readonly List<TftShopActionHint> _shopActions = [];
    private readonly RiotMonitoringTask _task = new();

    public void Start(
        int processId,
        Func<DateTimeOffset, double?> elapsedProvider,
        CancellationToken ct,
        Func<(string RerollKey, string BuyXpKey)>? hotkeyProvider = null)
    {
        if (processId <= 0) return;
        _task.Start(token => PollLoopAsync(processId, elapsedProvider, hotkeyProvider, token), ct);
    }

    public Task StopAsync() => _task.StopAsync();

    public void Reset()
    {
        lock (_gate)
        {
            _hints.Clear();
            _shopActions.Clear();
        }
    }

    public IReadOnlyList<TftAugmentClickHint> GetSnapshot()
    {
        lock (_gate)
        {
            return _hints.Count == 0 ? [] : _hints.ToArray();
        }
    }

    public IReadOnlyList<TftShopActionHint> GetShopActionHintsSnapshot()
    {
        lock (_gate)
        {
            return _shopActions.Count == 0 ? [] : _shopActions.ToArray();
        }
    }

    internal static int? MapScreenPointToAugmentSlot(
        int cursorX,
        int cursorY,
        int clientLeft,
        int clientTop,
        int clientWidth,
        int clientHeight)
    {
        if (clientWidth < 320 || clientHeight < 200) return null;

        var scale = 1080.0 / clientHeight;
        var scaledW = clientWidth * scale;
        var x1080 = (cursorX - clientLeft) * scale + (1920.0 - scaledW) / 2.0;
        var y1080 = (cursorY - clientTop) * scale;

        // Full augment card body (y = 240..795). Deliberately excludes Reroll buttons (~815..885) and Hide (~910..960).
        if (y1080 < 240.0 || y1080 > 795.0) return null;

        if (x1080 >= 315.0 && x1080 <= 741.0) return 0;
        if (x1080 >= 747.0 && x1080 <= 1173.0) return 1;
        if (x1080 >= 1179.0 && x1080 <= 1605.0) return 2;
        return null;
    }

    /// <summary>
    /// Maps a screen click coordinate inside the TFT client window to a shop button action
    /// or numbered shop offer using calibrated 1920x1080 HUD coordinates. Coordinates are not saved.
    /// </summary>
    internal static string? MapScreenPointToShopAction(
        int cursorX,
        int cursorY,
        int clientLeft,
        int clientTop,
        int clientWidth,
        int clientHeight)
    {
        if (clientWidth < 320 || clientHeight < 200) return null;
        if (cursorX < clientLeft || cursorY < clientTop ||
            cursorX - clientLeft >= clientWidth || cursorY - clientTop >= clientHeight) return null;

        var scale = 1080.0 / clientHeight;
        var scaledW = clientWidth * scale;
        var x1080 = (cursorX - clientLeft) * scale + (1920.0 - scaledW) / 2.0;
        var y1080 = (cursorY - clientTop) * scale;

        // Exclude separators, end caps, and the bench.
        if (y1080 is >= 932 and <= 1065 && x1080 >= 552)
        {
            var slot = (int)((x1080 - 552) / 202);
            if (slot < 5 && (x1080 - 552) - slot * 202 <= 182)
                return slot switch { 0 => "shop_slot_1", 1 => "shop_slot_2", 2 => "shop_slot_3", 3 => "shop_slot_4", _ => "shop_slot_5" };
        }
        if (x1080 < 328.0 || x1080 > 534.0) return null;
        if (y1080 >= 920.0 && y1080 <= 995.0) return "buy_xp";
        if (y1080 > 995.0 && y1080 <= 1074.0) return "reroll";
        return null;
    }

    internal sealed class ShopMousePress
    {
        private string? _pressedAction;
        private DateTimeOffset _pressedAt;

        public (string Action, DateTimeOffset At)? Update(
            bool pressed, bool released, bool isDown, string? actionUnderPointer, DateTimeOffset now)
        {
            if (pressed)
            {
                // A quick press and release can happen within one polling interval.
                if (!isDown)
                {
                    Reset();
                    return actionUnderPointer is not null ? (actionUnderPointer, now) : null;
                }
                _pressedAction = actionUnderPointer;
                _pressedAt = now;
            }

            if (!released) return null;
            (string Action, DateTimeOffset At)? click = _pressedAction is not null && _pressedAction == actionUnderPointer
                ? (_pressedAction, _pressedAt)
                : null;
            Reset();
            return click;
        }

        public void Reset() => _pressedAction = null;
    }

    internal static List<TftShopActionHint> MapShopActionsToSingleRange(
        IReadOnlyList<TftShopActionHint> rawHints,
        DateTimeOffset actualStart,
        double durationSeconds)
    {
        if (rawHints.Count == 0 || durationSeconds <= 0) return [];

        var actualEnd = actualStart.AddSeconds(durationSeconds);
        var mapped = new List<TftShopActionHint>();
        foreach (var hint in rawHints)
        {
            if (hint.TimestampUtc < actualStart || hint.TimestampUtc > actualEnd) continue;
            var offset = Math.Clamp((hint.TimestampUtc - actualStart).TotalSeconds, 0, durationSeconds);
            mapped.Add(hint with { OffsetSeconds = Math.Round(offset, 2) });
        }
        return mapped.Count > MaxBufferedShopActions
            ? mapped.Skip(mapped.Count - MaxBufferedShopActions).ToList()
            : mapped;
    }

    internal static List<TftShopActionHint> MapShopActionsToChapter(
        IReadOnlyList<TftShopActionHint> rawHints,
        DateTimeOffset actualStart,
        double partDuration,
        double offsetBase)
    {
        if (rawHints.Count == 0 || partDuration <= 0) return [];

        var actualEnd = actualStart.AddSeconds(partDuration);
        var mapped = new List<TftShopActionHint>();
        foreach (var hint in rawHints)
        {
            if (hint.TimestampUtc < actualStart || hint.TimestampUtc > actualEnd) continue;
            var offset = offsetBase + Math.Clamp((hint.TimestampUtc - actualStart).TotalSeconds, 0, partDuration);
            mapped.Add(hint with { OffsetSeconds = Math.Round(offset, 2) });
        }
        return mapped;
    }

    internal static List<TftAugmentClickHint> MapToSingleRange(
        IReadOnlyList<TftAugmentClickHint> rawHints,
        DateTimeOffset actualStart,
        double durationSeconds,
        IReadOnlyList<TimelineEvent>? clipEvents = null)
    {
        if (rawHints.Count == 0 || durationSeconds <= 0) return [];

        var actualEnd = actualStart.AddSeconds(durationSeconds);
        var mapped = new List<TftAugmentClickHint>();
        foreach (var hint in rawHints)
        {
            if (hint.TimestampUtc < actualStart || hint.TimestampUtc > actualEnd) continue;
            var offset = Math.Clamp((hint.TimestampUtc - actualStart).TotalSeconds, 0, durationSeconds);
            mapped.Add(hint with { OffsetSeconds = offset });
        }

        if (mapped.Count <= 120) return mapped;

        if (clipEvents is { Count: > 0 })
        {
            var anchorOffsets = clipEvents
                .Where(ev => ev.EventType == TimelineEventType.Objective &&
                             (TftAugmentEvents.IsAugmentEvent(ev.Label) ||
                              ev.Label.Contains("Stage", StringComparison.OrdinalIgnoreCase)))
                .Select(ev => ev.OffsetSeconds)
                .ToArray();
            if (anchorOffsets.Length > 0)
            {
                var filtered = mapped
                    .Where(h => anchorOffsets.Any(anchor => h.OffsetSeconds >= anchor - 40.0 && h.OffsetSeconds <= anchor + 210.0))
                    .ToList();
                if (filtered.Count > 0)
                {
                    mapped = filtered;
                }
            }
        }

        return mapped.Count > 250 ? mapped.Skip(mapped.Count - 250).ToList() : mapped;
    }

    internal static List<TftAugmentClickHint> MapToChapter(
        IReadOnlyList<TftAugmentClickHint> rawHints,
        DateTimeOffset actualStart,
        double partDuration,
        double offsetBase)
    {
        if (rawHints.Count == 0 || partDuration <= 0) return [];

        var actualEnd = actualStart.AddSeconds(partDuration);
        var mapped = new List<TftAugmentClickHint>();
        foreach (var hint in rawHints)
        {
            if (hint.TimestampUtc < actualStart || hint.TimestampUtc > actualEnd) continue;
            var offset = offsetBase + Math.Clamp((hint.TimestampUtc - actualStart).TotalSeconds, 0, partDuration);
            mapped.Add(hint with { OffsetSeconds = offset });
        }
        return mapped;
    }

    internal static bool TryParseVirtualKey(string? keyName, out int vk)
    {
        vk = 0;
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        var k = keyName.Trim().ToUpperInvariant();
        if (k is "NONE" or "OFF" or "DISABLED") return false;

        if (k.Length == 1)
        {
            var ch = k[0];
            if (ch is >= 'A' and <= 'Z' || ch is >= '0' and <= '9')
            {
                vk = ch;
                return true;
            }
        }

        if (k.StartsWith('F') && k.Length is 2 or 3 && int.TryParse(k[1..], out var fNum) && fNum is >= 1 and <= 12)
        {
            vk = 0x70 + (fNum - 1);
            return true;
        }

        vk = k switch
        {
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "MOUSE4" or "XBUTTON1" => 0x05,
            "MOUSE5" or "XBUTTON2" => 0x06,
            _ => 0
        };
        return vk != 0;
    }

    internal sealed class ChatInputSuppressor
    {
        private bool _isChatOpen;
        private DateTimeOffset _chatOpenedUtc;

        public bool IsChatOpen => _isChatOpen;

        public void OnFocusLost() => _isChatOpen = false;

        public void OnEnterPressed(DateTimeOffset nowUtc)
        {
            if (_isChatOpen && (nowUtc - _chatOpenedUtc).TotalSeconds > ChatAutoCloseSeconds)
            {
                // Previous Enter had timed out; this Enter opens a fresh chat box
                _isChatOpen = true;
                _chatOpenedUtc = nowUtc;
                return;
            }

            _isChatOpen = !_isChatOpen;
            if (_isChatOpen)
            {
                _chatOpenedUtc = nowUtc;
            }
        }

        public void OnEscapePressed() => _isChatOpen = false;

        public void OnLeftClickNormalized(double x1080, double y1080)
        {
            // TFT in-game chat box occupies roughly bottom-left (x: 0..540, y: 500..910).
            // Clicking anywhere outside it (board, shop cards, Buy XP/Reroll buttons) dismisses chat focus.
            if (_isChatOpen && (x1080 > 540.0 || y1080 < 500.0 || y1080 > 910.0))
            {
                _isChatOpen = false;
            }
        }

        public bool ShouldAllowHotkey(DateTimeOffset nowUtc, bool anyModifierDown)
        {
            if (anyModifierDown) return false;
            if (!_isChatOpen) return true;
            if ((nowUtc - _chatOpenedUtc).TotalSeconds > ChatAutoCloseSeconds)
            {
                _isChatOpen = false;
                return true;
            }
            return false;
        }
    }

    private async Task PollLoopAsync(
        int processId,
        Func<DateTimeOffset, double?> elapsedProvider,
        Func<(string RerollKey, string BuyXpKey)>? hotkeyProvider,
        CancellationToken ct)
    {
        var wasDown = false;
        var wasRerollDown = false;
        var wasBuyXpDown = false;
        var wasEnterDown = false;
        var wasEscDown = false;
        var lastRerollVk = VkD;
        var lastBuyXpVk = VkF;
        var primed = false;
        var chatGuard = new ChatInputSuppressor();
        var shopMousePress = new ShopMousePress();

        while (!ct.IsCancellationRequested)
        {
            if (!TryGetForegroundClientRect(processId, out var clientRect))
            {
                wasDown = false;
                wasRerollDown = false;
                wasBuyXpDown = false;
                wasEnterDown = false;
                wasEscDown = false;
                primed = false;
                chatGuard.OnFocusLost();
                shopMousePress.Reset();
            }
            else
            {
                var (rerollKeyName, buyXpKeyName) = hotkeyProvider is not null ? hotkeyProvider() : ("D", "F");
                var rerollVk = TryParseVirtualKey(rerollKeyName, out var parsedReroll) ? parsedReroll : 0;
                var buyXpVk = TryParseVirtualKey(buyXpKeyName, out var parsedBuyXp) ? parsedBuyXp : 0;
                if (rerollVk != lastRerollVk)
                {
                    lastRerollVk = rerollVk;
                    wasRerollDown = false;
                }
                if (buyXpVk != lastBuyXpVk)
                {
                    lastBuyXpVk = buyXpVk;
                    wasBuyXpDown = false;
                }

                var state = GetAsyncKeyState(VkLbutton);
                var isDown = (state & 0x8000) != 0;
                var pressedSinceLast = (state & 0x0001) != 0;

                var enterState = GetAsyncKeyState(VkReturn);
                var isEnterDown = (enterState & 0x8000) != 0;
                var enterPressedSinceLast = (enterState & 0x0001) != 0;

                var escState = GetAsyncKeyState(VkEscape);
                var isEscDown = (escState & 0x8000) != 0;
                var escPressedSinceLast = (escState & 0x0001) != 0;

                var rerollState = rerollVk != 0 ? GetAsyncKeyState(rerollVk) : (short)0;
                var isRerollDown = (rerollState & 0x8000) != 0;
                var rerollPressedSinceLast = (rerollState & 0x0001) != 0;

                var buyXpState = buyXpVk != 0 ? GetAsyncKeyState(buyXpVk) : (short)0;
                var isBuyXpDown = (buyXpState & 0x8000) != 0;
                var buyXpPressedSinceLast = (buyXpState & 0x0001) != 0;

                var anyModifierDown =
                    ((GetAsyncKeyState(VkControl) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VkMenu) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VkShift) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VkLwin) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VkRwin) & 0x8000) != 0);

                if (!primed)
                {
                    wasDown = isDown;
                    wasEnterDown = isEnterDown;
                    wasEscDown = isEscDown;
                    wasRerollDown = isRerollDown;
                    wasBuyXpDown = isBuyXpDown;
                    primed = true;
                }
                else
                {
                    var now = DateTimeOffset.UtcNow;

                    var enterTriggered = (!wasEnterDown && isEnterDown) || (!wasEnterDown && !isEnterDown && enterPressedSinceLast);
                    wasEnterDown = isEnterDown;
                    if (enterTriggered)
                    {
                        chatGuard.OnEnterPressed(now);
                    }

                    var escTriggered = (!wasEscDown && isEscDown) || (!wasEscDown && !isEscDown && escPressedSinceLast);
                    wasEscDown = isEscDown;
                    if (escTriggered)
                    {
                        chatGuard.OnEscapePressed();
                    }

                    var clickedDown = (!wasDown && isDown) || (!wasDown && !isDown && pressedSinceLast);
                    var released = wasDown && !isDown;
                    var clicked = clickedDown || released;
                    wasDown = isDown;

                    var rerollTriggered = rerollVk != 0 && ((!wasRerollDown && isRerollDown) || (!wasRerollDown && !isRerollDown && rerollPressedSinceLast));
                    wasRerollDown = isRerollDown;

                    var buyXpTriggered = buyXpVk != 0 && ((!wasBuyXpDown && isBuyXpDown) || (!wasBuyXpDown && !isBuyXpDown && buyXpPressedSinceLast));
                    wasBuyXpDown = isBuyXpDown;

                    if (clicked && GetCursorPos(out var pt))
                    {
                        var width = clientRect.Right - clientRect.Left;
                        var height = clientRect.Bottom - clientRect.Top;
                        if (clickedDown && width >= 320 && height >= 200)
                        {
                            var scale = 1080.0 / height;
                            var x1080 = (pt.X - clientRect.Left) * scale + (1920.0 - width * scale) / 2.0;
                            var y1080 = (pt.Y - clientRect.Top) * scale;
                            chatGuard.OnLeftClickNormalized(x1080, y1080);
                        }

                        var slot = MapScreenPointToAugmentSlot(
                            pt.X,
                            pt.Y,
                            clientRect.Left,
                            clientRect.Top,
                            width,
                            height);
                        if (slot is int s)
                        {
                            RecordHint(s, now, elapsedProvider(now));
                        }
                        var shopAction = shopMousePress.Update(clickedDown, released, isDown,
                            slot is null ? MapScreenPointToShopAction(
                                pt.X,
                                pt.Y,
                                clientRect.Left,
                                clientRect.Top,
                                width,
                                height) : null, now);
                        if (shopAction is { } click)
                        {
                            RecordShopAction(click.Action, "click", click.At, elapsedProvider(click.At));
                        }
                    }
                    else if (clicked)
                    {
                        shopMousePress.Reset();
                    }

                    if (chatGuard.ShouldAllowHotkey(now, anyModifierDown))
                    {
                        if (rerollTriggered)
                        {
                            RecordShopAction("reroll", "key", now, elapsedProvider(now));
                        }

                        if (buyXpTriggered && buyXpVk != rerollVk)
                        {
                            RecordShopAction("buy_xp", "key", now, elapsedProvider(now));
                        }
                    }
                }
            }

            try
            {
                await Task.Delay(PollIntervalMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void RecordShopAction(string action, string source, DateTimeOffset timestampUtc, double? gameTimeSeconds)
    {
        lock (_gate)
        {
            if (_shopActions.Count >= MaxBufferedShopActions)
            {
                _shopActions.RemoveAt(0);
            }

            _shopActions.Add(new TftShopActionHint(0, timestampUtc, action, source, gameTimeSeconds));
        }
    }

    private void RecordHint(int slot, DateTimeOffset timestampUtc, double? gameTimeSeconds)
    {
        lock (_gate)
        {
            if (_hints.Count > 0)
            {
                var last = _hints[^1];
                if (last.Slot == slot && (timestampUtc - last.TimestampUtc).TotalSeconds <= SameSlotDebounceSeconds)
                {
                    _hints[^1] = last with { TimestampUtc = timestampUtc, GameTimeSeconds = gameTimeSeconds ?? last.GameTimeSeconds };
                    return;
                }
            }

            if (_hints.Count >= MaxBufferedHints)
            {
                _hints.RemoveAt(0);
            }

            _hints.Add(new TftAugmentClickHint(slot, 0, timestampUtc, gameTimeSeconds));
        }
    }

    private static bool TryGetForegroundClientRect(int processId, out RECT screenRect)
    {
        screenRect = default;
        var fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero || IsIconic(fgHwnd)) return false;

        _ = GetWindowThreadProcessId(fgHwnd, out var fgPid);
        if ((int)fgPid != processId) return false;

        if (!GetClientRect(fgHwnd, out var client) || client.Right <= client.Left || client.Bottom <= client.Top)
        {
            return false;
        }

        var topLeft = new POINT { X = client.Left, Y = client.Top };
        var bottomRight = new POINT { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(fgHwnd, ref topLeft) || !ClientToScreen(fgHwnd, ref bottomRight))
        {
            return false;
        }

        screenRect = new RECT
        {
            Left = topLeft.X,
            Top = topLeft.Y,
            Right = bottomRight.X,
            Bottom = bottomRight.Y
        };
        return true;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
