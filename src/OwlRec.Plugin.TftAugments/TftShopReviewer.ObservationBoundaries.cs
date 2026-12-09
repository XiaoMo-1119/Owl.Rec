using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    [Flags]
    internal enum ShopBoundary { None = 0, Stage = 1, ClipCut = 2 }

    internal sealed class ShopObservationBoundaries
    {
        private readonly (double Offset, ShopBoundary Kind)[] _boundaries;
        private int _position;

        internal ShopObservationBoundaries(ClipRecord clip)
        {
            // Only break at the start of a recorded chapter, not also at the
            // nearly identical preceding end from a slightly rounded edit.
            var cuts = (clip.Metadata?.Chapters ?? [])
                .Select(c => (Offset: c.StartSeconds, Kind: ShopBoundary.ClipCut));
            var stages = (clip.Events ?? []).Select(e => (Name: ShopStageName(e), e.OffsetSeconds))
                .Where(e => e.Name is not null && Valid(e.OffsetSeconds))
                .GroupBy(e => e.Name, StringComparer.Ordinal)
                .Select(g => (Offset: g.Min(e => e.OffsetSeconds), Kind: ShopBoundary.Stage));
            _boundaries = cuts.Concat(stages).Where(b => Valid(b.Offset) && b.Offset > 0)
                .OrderBy(b => b.Offset).ToArray();

            bool Valid(double offset) => double.IsFinite(offset) && offset >= 0 && offset < clip.DurationSeconds;
        }

        internal ShopBoundary Advance(double offset)
        {
            var kind = ShopBoundary.None;
            while (_position < _boundaries.Length && _boundaries[_position].Offset <= offset)
                kind |= _boundaries[_position++].Kind;
            return kind;
        }
    }

    internal static bool HasSameRecognizedShop(IReadOnlyList<bool> previousOccupied,
        IReadOnlyList<ObservedSlot?> previousSlots, IReadOnlyList<bool> nextOccupied,
        IReadOnlyList<ObservedSlot?> nextSlots)
    {
        var same = 0;
        for (var slot = 0; slot < 5; slot++)
        {
            if (!previousOccupied[slot] && nextOccupied[slot]) return false;
            if (previousSlots[slot] is not { } a || nextSlots[slot] is not { } b) continue;

            // Two repeated slots are common in a real reroll. Once an aligned
            // recognized slot changed, those overlaps cannot establish a duplicate.
            if (!string.Equals(TftAugmentText.Normalize(a.Name), TftAugmentText.Normalize(b.Name),
                    StringComparison.Ordinal)) return false;
            same++;
        }
        return same >= 2;
    }
}
