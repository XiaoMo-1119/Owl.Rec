using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    // At most two extra HUD reads per attempt. No second decode, retained images, or per-frame OCR loop.
    internal sealed class ShopBuyProbe
    {
        private readonly (TftShopActionHint Hint, int Slot)[] _clicks;
        private readonly double _duration;
        private readonly int[] _attempts = new int[4];
        private int _index;
        private Pending? _pending;
        private sealed record Pending(object Anchor, TftShopActionHint Hint, int Index, int Cost,
            bool[] Remaining, byte[][] Signatures, FrameEconomy Before, double LastFrame, bool SawEmpty);

        private ShopBuyProbe((TftShopActionHint, int)[] clicks, double duration) =>
            (_clicks, _duration) = (clicks, duration);

        internal static ShopBuyProbe? Create(ClipRecord clip)
        {
            if (clip.Metadata is not { HasRebasedChapters: false, TftShopActionHints.Count: > 0 } meta ||
                !double.IsFinite(clip.DurationSeconds) || clip.DurationSeconds <= 0) return null;
            var hints = meta.TftShopActionHints!.Where(h => double.IsFinite(h.OffsetSeconds) &&
                h.OffsetSeconds >= 0 && h.OffsetSeconds < clip.DurationSeconds).OrderBy(h => h.OffsetSeconds).ToArray();
            var boundaries = ShopRereadBoundaries(clip, includeTriggers: true);
            var clicks = new List<(TftShopActionHint, int)>();
            for (var i = 0; i < hints.Length; i++)
            {
                var h = hints[i];
                var slot = h.Action switch { "shop_slot_1" => 0, "shop_slot_2" => 1, "shop_slot_3" => 2,
                    "shop_slot_4" => 3, "shop_slot_5" => 4, _ => -1 };
                if (slot < 0 || h.Source != "click" || h.TimestampUtc == default ||
                    (i > 0 && h.OffsetSeconds - hints[i - 1].OffsetSeconds <= .65) ||
                    (i + 1 < hints.Length && hints[i + 1].OffsetSeconds - h.OffsetSeconds <= 1.2)) continue;
                var pos = Array.BinarySearch(boundaries, h.OffsetSeconds - .65);
                pos = pos >= 0 ? pos : ~pos;
                // A stage marker can lag the visible transition.
                if (pos < boundaries.Length && boundaries[pos] <= h.OffsetSeconds + 3.2) continue;
                clicks.Add((h, slot));
            }
            return clicks.Count > 0 ? new(clicks.ToArray(), clip.DurationSeconds) : null;
        }

        internal void Break() => _pending = null;

        internal async ValueTask<(int Index, DateTimeOffset Click)?> ObserveAsync(double at, object anchor,
            ObservedSlot?[] cards, bool[] original, byte[][] originalSig, bool[] occupied, byte[][] sig,
            Func<ValueTask<FrameEconomy>> read, Func<int, ValueTask<string?>>? readExact = null)
        {
            if (_pending is { } p)
            {
                if (!ReferenceEquals(anchor, p.Anchor) || at <= p.LastFrame || at - p.LastFrame > .55 ||
                    at - p.Hint.OffsetSeconds > 1.1) Break();
                else if (at <= p.Hint.OffsetSeconds)
                {
                    // The slot must remain occupied until the recorded press.
                    if (!MatchesRereadAnchor(original, p.Signatures, occupied, sig) || !occupied[p.Index]) Break();
                    else _pending = p with { LastFrame = at };
                }
                else if (!MatchesRereadAnchor(p.Remaining, p.Signatures, occupied, sig)) Break();
                else if (!p.SawEmpty) _pending = p with { LastFrame = at, SawEmpty = true };
                else
                {
                    Break();
                    var after = await read();
                    if (p.Before.Gold - after.Gold == p.Cost && p.Before.Level == after.Level &&
                        p.Before.Xp == after.Xp)
                        return (p.Index, p.Hint.TimestampUtc);
                }
                if (_pending is not null) return null;
            }

            while (_index < _clicks.Length && _clicks[_index].Hint.OffsetSeconds <= at) _index++;
            if (_index >= _clicks.Length || _clicks[_index].Hint.OffsetSeconds - at > .55) return null;
            var (hint, slot) = _clicks[_index];
            if (cards[slot] is not { ExactChampionId.Length: > 0, Purchased: false, Cost: >= 1 and <= 7 } card ||
                !occupied[slot] || !original[slot] || occupied.Count(v => v) < 3) return null;
            for (var i = 0; i < 5; i++)
                if (original[i] != occupied[i] || (i != slot && occupied[i] &&
                    ComputeL1Diff(originalSig[i], sig[i]) > RecoverySignatureTolerance)) return null;
            _index++;
            var quarter = Math.Clamp((int)(at / _duration * 4), 0, 3);
            if (_attempts[quarter] >= 16) return null;
            _attempts[quarter]++;
            // The hover animation can brighten the exact card to be bought. If its portrait
            // changed, re-read its printed name on this pre-click frame. Never loosen similarity.
            if (ComputeL1Diff(originalSig[slot], sig[slot]) > RecoverySignatureTolerance &&
                (readExact is null || !string.Equals(await readExact(slot), card.ExactChampionId, StringComparison.OrdinalIgnoreCase))) return null;
            var before = await read();
            if (before.Gold is not int gold || gold < card.Cost || before.Level is not (>= 1 and <= 11) ||
                before.Xp is not { Cur: >= 0, Max: > 0 } xp || xp.Cur >= xp.Max) return null;
            var remaining = (bool[])occupied.Clone();
            remaining[slot] = false;
            _pending = new(anchor, hint, slot, card.Cost, remaining, sig, before, at, false);
            return null;
        }
    }
}
