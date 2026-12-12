using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    // Two FPS away from inputs, 10 near D/F, and 20 only near D on native
    // 30+ FPS clips. This is postgame only: no extra live screenshots or decoder.
    internal sealed class ShopRerollSampling
    {
        internal const int FocusRate = 10;
        internal const double FocusTolerance = .10;
        internal const double BurstSpacing = .055;
        // 25 ms input poll + 25 ms half-frame bucket + rounded metadata margin.
        internal const double BurstTrailingGuard = .065;
        private const int BurstRate = 20;
        private const int MaxTriggers = 192;
        private readonly (long First, long Last)[] _windows;
        private readonly (long First, long Last)[] _rerollWindows;
        private readonly (long First, long Last)[] _bursts;
        private readonly double[] _triggers;
        private readonly int _rate;
        private readonly long _firstTick;
        private long _index;
        private int _window;
        private int _rerollWindow;
        private int _burst;
        private int _trigger;
        internal bool HasFocusedWindows => _windows.Length != 0;
        internal bool HasBurstWindows => _bursts.Length != 0;

        internal static ulong BurstFrameFingerprint(ReadOnlySpan<byte> crop)
        {
            // The fps filter can emit a repeated source picture. A second
            // timestamp alone is not proof of two independent observations.
            ulong value = 14695981039346656037UL;
            for (var i = 0; i < crop.Length; i += 16)
                value = unchecked((value ^ crop[i]) * 1099511628211UL);
            return value;
        }

        internal ShopRerollSampling(ClipRecord clip, double start = 0, double? end = null, bool retry = false)
        {
            var inputs = clip.Metadata is { HasRebasedChapters: false, TftShopActionHints: { } hints } &&
                double.IsFinite(clip.DurationSeconds) && clip.DurationSeconds is > 0 and <= 86400
                ? hints.Where(h => (string.Equals(h.Source, "key", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(h.Source, "click", StringComparison.OrdinalIgnoreCase)) &&
                        double.IsFinite(h.OffsetSeconds) && h.OffsetSeconds >= start && h.OffsetSeconds < (end ?? clip.DurationSeconds)).ToArray()
                : [];
            double[] Find(string action) => inputs.Where(h => string.Equals(h.Action, action, StringComparison.OrdinalIgnoreCase))
                .Select(h => h.OffsetSeconds).Distinct().Order().Take(MaxTriggers).ToArray();
            _triggers = Find("reroll");
            _rate = _triggers.Length > 0 && clip.Metadata?.Fps >= 30 ? (retry ? 30 : BurstRate) : FocusRate;
            _rerollWindows = BuildWindows(_triggers, FocusRate, .40, .75);
            _windows = BuildWindows(_triggers.Concat(Find("buy_xp")).Distinct().Order(), FocusRate, .40, .75);
            _firstTick = _index = (long)start * (HasFocusedWindows ? _rate : SampleRate);
            _bursts = _rate >= BurstRate ? BuildWindows(_triggers, _rate, .25, .50) : [];

            (long First, long Last)[] BuildWindows(IEnumerable<double> times, int rate, double lead, double tail)
            {
                var windows = new List<(long First, long Last)>();
                var stride = _rate / rate;
                var final = (long)Math.Ceiling(clip.DurationSeconds * _rate);
                foreach (var trigger in times)
                {
                    var first = Math.Max(0, (long)Math.Floor((trigger - lead) * rate) * stride);
                    var last = Math.Min(final, (long)Math.Ceiling((trigger + tail) * rate) * stride);
                    if (windows.Count > 0 && windows[^1].Last + stride >= first)
                        windows[^1] = (windows[^1].First, Math.Max(windows[^1].Last, last));
                    else
                        windows.Add((first, last));
                }
                return windows.ToArray();
            }
        }

        internal string Filter
        {
            get
            {
                if (!HasFocusedWindows) return $"fps={SampleRate}";
                var focus = WindowsFilter(_windows);
                if (_bursts.Length > 0) focus = $"not(mod(n,{_rate / FocusRate}))*({focus})+{WindowsFilter(_bursts)}";
                return $"fps={_rate}:start_time=0,select='not(mod(n,{_rate / SampleRate}))+{focus}'";
            }
        }

        private string WindowsFilter(IEnumerable<(long First, long Last)> windows) =>
            string.Join("+", windows.Select(w => FormattableString.Invariant($"between(n,{w.First - _firstTick},{w.Last - _firstTick})")));

        internal (double Offset, bool Focused, bool CrossedInput) Next()
        {
            if (!HasFocusedWindows) return (_index++ / (double)SampleRate, false, false);
            // Use the exact same integer tick predicate as the FFmpeg filter;
            // the rawvideo pipe itself has no presentation timestamps.
            while (true)
            {
                var tick = _index++;
                while (_window < _windows.Length && _windows[_window].Last < tick) _window++;
                while (_burst < _bursts.Length && _bursts[_burst].Last < tick) _burst++;
                var sampleExtra = _burst < _bursts.Length && _bursts[_burst].First <= tick ||
                    tick % (_rate / FocusRate) == 0 && _window < _windows.Length && _windows[_window].First <= tick;
                if (!sampleExtra && tick % (_rate / SampleRate) != 0) continue;
                // F supplies additional economy frames but is not evidence of a reroll.
                while (_rerollWindow < _rerollWindows.Length && _rerollWindows[_rerollWindow].Last < tick) _rerollWindow++;
                var focused = _rerollWindow < _rerollWindows.Length && _rerollWindows[_rerollWindow].First <= tick;
                var offset = tick / (double)_rate;
                var initialTrigger = _trigger;
                while (_trigger < _triggers.Length && _triggers[_trigger] <= offset) _trigger++;
                return (offset, focused, initialTrigger != _trigger);
            }
        }
    }
}
