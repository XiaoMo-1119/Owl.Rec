using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    // The ordinary scan stays at 2 fps. Only bounded windows around D, F or
    // shop-button observations use 10 fps, streamed through the same raw pipe.
    internal sealed class ShopRerollSampling
    {
        internal const int FocusRate = 10;
        internal const double FocusTolerance = .10;
        private const int Step = FocusRate / SampleRate;
        private const int MaxTriggers = 192;
        private readonly (long First, long Last)[] _windows;
        private readonly (long First, long Last)[] _rerollWindows;
        private readonly double[] _triggers;
        private long _index;
        private int _window;
        private int _rerollWindow;
        private int _trigger;
        internal bool HasFocusedWindows => _windows.Length != 0;

        internal ShopRerollSampling(ClipRecord clip)
        {
            var inputs = clip.Metadata is { HasRebasedChapters: false, TftShopActionHints: { } hints } &&
                double.IsFinite(clip.DurationSeconds) && clip.DurationSeconds is > 0 and <= 86400
                ? hints.Where(h => (string.Equals(h.Source, "key", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(h.Source, "click", StringComparison.OrdinalIgnoreCase)) &&
                        double.IsFinite(h.OffsetSeconds) && h.OffsetSeconds >= 0 && h.OffsetSeconds < clip.DurationSeconds).ToArray()
                : [];
            double[] Find(string action) => inputs.Where(h => string.Equals(h.Action, action, StringComparison.OrdinalIgnoreCase))
                .Select(h => h.OffsetSeconds).Distinct().Order().Take(MaxTriggers).ToArray();
            _triggers = Find("reroll");
            _rerollWindows = BuildWindows(_triggers);
            _windows = BuildWindows(_triggers.Concat(Find("buy_xp")).Distinct().Order());

            (long First, long Last)[] BuildWindows(IEnumerable<double> times)
            {
                var windows = new List<(long First, long Last)>();
                var final = (long)Math.Ceiling(clip.DurationSeconds * FocusRate);
                foreach (var trigger in times)
                {
                    var first = Math.Max(0, (long)Math.Floor((trigger - .40) * FocusRate));
                    var last = Math.Min(final, (long)Math.Ceiling((trigger + .75) * FocusRate));
                    if (windows.Count > 0 && windows[^1].Last + 1 >= first)
                        windows[^1] = (windows[^1].First, Math.Max(windows[^1].Last, last));
                    else
                        windows.Add((first, last));
                }
                return windows.ToArray();
            }
        }

        internal string Filter => !HasFocusedWindows
            ? $"fps={SampleRate}"
            : $"fps={FocusRate}:start_time=0,select='not(mod(n,{Step}))+{string.Join("+", _windows.Select(w =>
                FormattableString.Invariant($"between(n,{w.First},{w.Last})")))}'";

        internal (double Offset, bool Focused, bool CrossedInput) Next()
        {
            if (!HasFocusedWindows) return (_index++ / (double)SampleRate, false, false);
            // Use the exact same integer tick predicate as the FFmpeg filter;
            // the rawvideo pipe itself has no presentation timestamps.
            while (true)
            {
                var tick = _index++;
                while (_window < _windows.Length && _windows[_window].Last < tick) _window++;
                var sampleExtra = _window < _windows.Length && _windows[_window].First <= tick;
                if (!sampleExtra && tick % Step != 0) continue;
                // F supplies additional economy frames but is not evidence of a reroll.
                while (_rerollWindow < _rerollWindows.Length && _rerollWindows[_rerollWindow].Last < tick) _rerollWindow++;
                var focused = _rerollWindow < _rerollWindows.Length && _rerollWindows[_rerollWindow].First <= tick;
                var offset = tick / (double)FocusRate;
                var initialTrigger = _trigger;
                while (_trigger < _triggers.Length && _triggers[_trigger] <= offset) _trigger++;
                return (offset, focused, initialTrigger != _trigger);
            }
        }
    }
}