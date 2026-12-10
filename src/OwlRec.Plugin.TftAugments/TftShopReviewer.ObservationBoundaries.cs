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
        internal bool HasStartingStage { get; }

        internal ShopObservationBoundaries(ClipRecord clip)
        {
            // Only break at the start of a recorded chapter, not also at the
            // nearly identical preceding end from a slightly rounded edit.
            var cuts = (clip.Metadata?.Chapters ?? [])
                .Select(c => (Offset: c.StartSeconds, Kind: ShopBoundary.ClipCut));
            var stages = (clip.Events ?? []).Select(e => (Name: ShopStageName(e), e.OffsetSeconds))
                .Where(e => e.Name is not null && Valid(e.OffsetSeconds))
                .GroupBy(e => e.Name, StringComparer.Ordinal)
                .Select(g => (Offset: g.Min(e => e.OffsetSeconds), Kind: ShopBoundary.Stage)).ToArray();
            HasStartingStage = stages.Any(stage => stage.Offset == 0);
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

    // The stage can start while the augment picker is still covering the shop.
    // Keep a bounded first-shop recovery open until the next stage/cut, not
    // just for the first few seconds on the video clock.
    internal sealed class BrightShopOpeningProbe
    {
        private const int MaxAttempts = 3;
        private const double RetryDelay = 2.0;
        private bool _verifiedStage;
        private int _attempts;
        private double _firstAt;
        private double _nextAttempt;

        internal void Reset(bool verifiedStage, double offset)
        {
            _verifiedStage = verifiedStage;
            _attempts = 0;
            _firstAt = offset;
            _nextAttempt = offset;
        }

        internal bool HasStage => _verifiedStage;
        internal bool CanContinue(bool verifiedActiveNames) => _verifiedStage && verifiedActiveNames;

        internal bool CanRead(double offset) =>
            _verifiedStage && _attempts < MaxAttempts && offset >= _nextAttempt;
        internal bool IsImmediate(double offset) => _attempts == 0 && offset - _firstAt <= 1.5;
        internal void RecordAttempt(double offset)
        {
            _attempts++;
            _nextAttempt = offset + RetryDelay;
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
