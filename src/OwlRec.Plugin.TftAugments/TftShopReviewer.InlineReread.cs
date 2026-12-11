using System.Diagnostics;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using Windows.Media.Ocr;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    internal const int MaxInlineRereadWindows = 24;
    internal const int MaxInlineRereadOcrCalls = 72;
    internal const int MaxInlineRereadSamples = 3;
    internal static readonly TimeSpan InlineRereadBudgetLimit = TimeSpan.FromMilliseconds(1200);

    // Reuse only the next three decoded frames. A reroll, new stage or a
    // possible stitched-cut boundary closes the window before new pictures can vote.
    internal static double InlineRereadEnd(double anchor, double duration, IReadOnlyList<double> boundaries,
        bool densePair = false)
    {
        var rate = densePair ? ShopRerollSampling.FocusRate : SampleRate;
        var end = Math.Min(duration, anchor + MaxInlineRereadSamples / (double)rate);
        foreach (var boundary in boundaries)
        {
            if (boundary <= anchor) continue;
            return Math.Min(end, boundary - (densePair ? ShopRerollSampling.BurstTrailingGuard : .26));
        }
        return end;
    }

    private static double[] ShopRereadBoundaries(ClipRecord clip, bool includeTriggers)
    {
        var cuts = (clip.Metadata?.Chapters ?? []).SelectMany(c => new[] { c.StartSeconds, c.EndSeconds })
            .Where(t => double.IsFinite(t) && t > 0 && t < clip.DurationSeconds);
        var all = includeTriggers ? cuts
            .Concat((clip.Metadata?.TftShopActionHints ?? [])
                .Where(h => string.Equals(h.Action, "reroll", StringComparison.OrdinalIgnoreCase)).Select(h => h.OffsetSeconds))
            .Concat((clip.Events ?? []).Where(IsShopStageEvent).Select(e => e.OffsetSeconds)) : cuts;
        return all.Where(t => double.IsFinite(t) && t >= 0 && t < clip.DurationSeconds).Distinct().Order().ToArray();
    }

    internal static bool MatchesRereadAnchor(bool[] original, byte[][] originalSignatures,
        bool[] occupied, byte[][] signatures)
    {
        for (var slot = 0; slot < 5; slot++)
            if (occupied[slot] != original[slot] ||
                occupied[slot] && ComputeL1Diff(originalSignatures[slot], signatures[slot]) > RecoverySignatureTolerance)
                return false;
        return true;
    }

    private sealed class InlineShopReread
    {
        private readonly MutableShopFrame _shop;
        private readonly OcrEngine _engine;
        private readonly TftShopChampionMatcher _catalog;
        private readonly (int Slot, InlineLabelEvidence Evidence)[] _missing;
        private readonly double _end;
        private readonly InlineOcrBudget _budget;
        private readonly bool _retryContrast;
        private int _samples;

        internal InlineShopReread(MutableShopFrame shop, int[] missing, OcrEngine engine,
            TftShopChampionMatcher catalog, byte[] anchor, double end, InlineOcrBudget budget, bool retryContrast)
        {
            _shop = shop;
            _engine = engine;
            _catalog = catalog;
            _end = end;
            _budget = budget;
            _retryContrast = retryContrast;
            _missing = missing.Select(slot => (slot, new InlineLabelEvidence(HashShopLabel(anchor, slot)))).ToArray();
        }

        // Return false once there can be no more votes for this accepted shop.
        internal async Task<bool> ObserveAsync(double offset, byte[] crop, bool[] occupied, byte[][] signatures,
            CancellationToken ct)
        {
            if (offset > _end || _shop.InitialOccupancy is not { } original ||
                !MatchesRereadAnchor(original, _shop.Signatures, occupied, signatures) || !_budget.HasTime)
                return false;

            ++_samples;
            foreach (var (slot, evidence) in _missing)
            {
                ct.ThrowIfCancellationRequested();
                if (!_budget.HasTime) return false;
                var hash = HashShopLabel(crop, slot);
                if (!evidence.TryStartRead(hash)) continue;
                try
                {
                    var text = await _budget.ReadAsync(token => OcrSlotNameAsync(crop, slot, _engine, token), ct);
                    var match = text is null ? null : _catalog.MatchRecovery(TftShopChampionMatcher.Parse(text));
                    if (match is null && _retryContrast)
                    {
                        text = await _budget.ReadAsync(token => OcrSlotNameAsync(crop, slot, _engine, token, enhanceContrast: true), ct);
                        if (text is not null) match = _catalog.MatchRecovery(TftShopChampionMatcher.Parse(text));
                    }
                    evidence.Observe(_samples, match);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
                {
                    // This path is an optimization only; the accepted snapshot stands.
                    return false;
                }
            }
            return _samples < MaxInlineRereadSamples && _budget.HasTime;
        }

        internal void Complete()
        {
            _shop.RecoveredDisplaySlots = _missing.Select(entry => entry.Evidence.ToSlot(entry.Slot + 1)).OfType<ObservedSlot>().ToArray();
            _shop.RereadConflicts = _missing.Where(entry => entry.Evidence.HasConflict).Select(entry => entry.Slot).ToHashSet();
        }
    }

    internal sealed class InlineLabelEvidence(ulong anchor)
    {
        private readonly HashSet<ulong> _seen = [anchor];
        private readonly RecoverySlotEvidence _evidence = new();
        internal bool HasConflict => _evidence.HasConflict;
        // FFmpeg fps can repeat a low-rate source frame. Identical OCR input
        // never corroborates itself, even if it arrived at another frame index.
        internal bool TryStartRead(ulong labelHash) => !HasConflict && _seen.Add(labelHash);
        internal void Observe(int frameIndex, TftChampionInfo? match) => _evidence.Observe(frameIndex, match);
        internal ObservedSlot? ToSlot(int slot) => _evidence.ToSlot(slot);
    }

    internal sealed class InlineOcrBudget(TimeSpan limit)
    {
        private TimeSpan _spent;
        private int _attempts, _windows;
        internal bool HasTime => _spent < limit && _attempts < MaxInlineRereadOcrCalls;
        internal bool TryStartWindow()
        {
            if (!HasTime || _windows >= MaxInlineRereadWindows) return false;
            _windows++;
            return true;
        }

        internal async Task<string?> ReadAsync(Func<CancellationToken, Task<string>> read, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!HasTime) return null;
            using var remaining = CancellationTokenSource.CreateLinkedTokenSource(ct);
            remaining.CancelAfter(limit - _spent);
            var timer = Stopwatch.StartNew();
            _attempts++;
            try { return await read(remaining.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _spent = limit;
                return null;
            }
            finally { _spent += timer.Elapsed; }
        }
    }

    internal static ulong HashShopLabel(byte[] crop, int slot)
    {
        // Raw label pixels only; timer/gold/XP changes cannot distinguish votes.
        ulong hash = 14695981039346656037UL;
        var x = FirstSlotX + slot * SlotStride + NameOffsetX;
        for (var y = NameY; y < NameY + NameH; y++)
        {
            var start = y * CropWidth + x;
            for (var i = start; i < start + NameW; i++)
                hash = unchecked((hash ^ crop[i]) * 1099511628211UL);
        }
        return hash;
    }

    private static IEnumerable<int> StillMissingShopSlots(MutableShopFrame shop, bool requireExactFullShop)
    {
        if (shop.InitialOccupancy is not { } original) yield break;
        // A fuzzy display match is still unread for the statistical sample.
        // Only expand that work on a five-slot opt-in shop analysis.
        var retryFuzzy = requireExactFullShop && original.All(present => present);
        for (var slot = 0; slot < 5; slot++)
            if (original[slot] && shop.Occupied[slot] &&
                (shop.Slots[slot] is null || retryFuzzy && shop.Slots[slot]?.ExactChampionId is null) &&
                shop.RereadConflicts?.Contains(slot) != true &&
                shop.RecoveredDisplaySlots?.Any(card => card.Slot == slot + 1) != true)
                yield return slot;
    }
}
