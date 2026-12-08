using System.Runtime.InteropServices;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

/// <summary>
/// Tracks external Win32 mouse clicks inside TFT's augment card region only while the game
/// process owns the foreground window. Performs zero DLL injection, hooks, or memory reading.
/// </summary>
internal sealed class TftAugmentClickTracker : IAsyncDisposable
{
    private const int VkLbutton = 0x01;
    private const int PollIntervalMs = 25;
    private const int MaxBufferedHints = 500;
    private const double SameSlotDebounceSeconds = 0.25;

    private readonly object _gate = new();
    private readonly List<TftAugmentClickHint> _hints = [];
    private readonly RiotMonitoringTask _task = new();

    public void Start(int processId, Func<DateTimeOffset, double?> elapsedProvider, CancellationToken ct)
    {
        if (processId <= 0) return;
        _task.Start(token => PollLoopAsync(processId, elapsedProvider, token), ct);
    }

    public Task StopAsync() => _task.StopAsync();

    public void Reset()
    {
        lock (_gate)
        {
            _hints.Clear();
        }
    }

    public IReadOnlyList<TftAugmentClickHint> GetSnapshot()
    {
        lock (_gate)
        {
            return _hints.Count == 0 ? [] : _hints.ToArray();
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

    private async Task PollLoopAsync(int processId, Func<DateTimeOffset, double?> elapsedProvider, CancellationToken ct)
    {
        var wasDown = false;
        var primed = false;

        while (!ct.IsCancellationRequested)
        {
            if (!TryGetForegroundClientRect(processId, out var clientRect))
            {
                wasDown = false;
                primed = false;
            }
            else
            {
                var state = GetAsyncKeyState(VkLbutton);
                var isDown = (state & 0x8000) != 0;
                var pressedSinceLast = (state & 0x0001) != 0;

                if (!primed)
                {
                    wasDown = isDown;
                    primed = true;
                }
                else
                {
                    var clicked = (!wasDown && isDown) || (!wasDown && !isDown && pressedSinceLast) || (wasDown && !isDown);
                    wasDown = isDown;

                    if (clicked && GetCursorPos(out var pt))
                    {
                        var slot = MapScreenPointToAugmentSlot(
                            pt.X,
                            pt.Y,
                            clientRect.Left,
                            clientRect.Top,
                            clientRect.Right - clientRect.Left,
                            clientRect.Bottom - clientRect.Top);
                        if (slot is int s)
                        {
                            var now = DateTimeOffset.UtcNow;
                            RecordHint(s, now, elapsedProvider(now));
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
