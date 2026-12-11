using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static partial class TftShopLuckAnalyzer
{
    private sealed record EarlierOfferRoll(ButtonEvidence Button, double ObservedAt,
        IReadOnlyList<TftShopReviewer.ObservedSlot> ExactOffers, bool Complete, int? Level);
    private sealed record OfferAttempt(bool Confirmed, EarlierOfferRoll? Read);
    private sealed record ChapterInput(ButtonEvidence Button, HighlightChapter Chapter);

    private static Dictionary<string, EarlierOffer> BuildEarlierOffers(ClipRecord clip,
        IReadOnlyList<EarlierOfferRoll> rolls, ButtonEvidence[] inputs, IReadOnlyDictionary<string, Target> units,
        Func<Target, int, int[], EqualTierReference?> getReference)
    {
        var results = new Dictionary<string, EarlierOffer>(StringComparer.OrdinalIgnoreCase);
        if (rolls.Count == 0 || clip.DurationSeconds <= 0 || !double.IsFinite(clip.DurationSeconds)) return results;

        var byInput = rolls.ToDictionary(roll => roll.Button.Index);
        var chapters = clip.Metadata?.Chapters ?? [];
        var windows = chapters.Where(chapter => double.IsFinite(chapter.StartSeconds) && double.IsFinite(chapter.EndSeconds)
                && chapter.StartSeconds >= 0 && chapter.EndSeconds > chapter.StartSeconds
                && chapter.EndSeconds <= clip.DurationSeconds + FpsWindowTolerance)
            .OrderBy(chapter => chapter.StartSeconds).ToArray();
        if (chapters.Count == 0)
        {
            CountSeries(inputs.OrderBy(input => input.Offset).Select(input =>
                new OfferAttempt(byInput.TryGetValue(input.Index, out var known), known)), "continuous");
            return results;
        }

        // Only acknowledged physical inputs, never a neutral shop opening, are potential
        // rolls. Assign inside one unique chapter and avoid crossing a stitched seam.
        var placed = inputs.Select(input =>
        {
            var matched = windows.Where(chapter => chapter.StartSeconds < input.Offset && input.Offset < chapter.EndSeconds)
                .Take(2).ToArray();
            return matched is [var chapter] ? new ChapterInput(input, chapter) : null;
        }).OfType<ChapterInput>().ToArray();

        if (windows.Length > 1 && placed.Length == inputs.Length && HasConsistentSourceClocks(placed))
        {
            // Replay chapters can repeat footage or leave gaps. Order and deduplicate by
            // physical input, not by the concatenated video offsets. An ambiguous copy is
            // never repaired by assembling slots from other copied or partial shops.
            CountSeries(placed.GroupBy(entry => entry.Button.CapturedAt.UtcTicks).OrderBy(group => group.Key)
                .Select(group => CollapseReads(group.Select(ReadInChapter))), "stitched");
            return results;
        }

        // Older or ambiguous chapter metadata cannot be put on a single game clock.
        // In that case stop the probability at the same continuous video chapter.
        foreach (var chapter in windows)
            CountSeries(placed.Where(entry => ReferenceEquals(entry.Chapter, chapter))
                .OrderBy(entry => entry.Button.Offset).Select(ReadInChapter), "segment");
        return results;

        OfferAttempt ReadInChapter(ChapterInput input) =>
            byInput.TryGetValue(input.Button.Index, out var roll) && roll.ObservedAt < input.Chapter.EndSeconds
                ? new(true, roll) : new(false, null);

        void CountSeries(IEnumerable<OfferAttempt> attempts, string scope)
        {
            var confirmed = 0;
            var complete = 0;
            var unmatched = 0;
            var earlierTierSlots = new int[6];
            var earlierLevels = new int[11];
            foreach (var attempt in attempts)
            {
                if (!attempt.Confirmed)
                {
                    unmatched++;
                    continue;
                }
                if (attempt.Read is { } current)
                {
                    foreach (var exact in current.ExactOffers)
                    {
                        var id = exact.ExactChampionId!;
                        if (results.ContainsKey(id) || !units.TryGetValue(id, out var target)) continue;
                        // Write every first positive before adding this shop to the prefix.
                        // The hit's own reroll cannot count toward an earlier-hit chance.
                        results.TryAdd(id, new(current.ObservedAt, confirmed, complete, unmatched, scope,
                            getReference(target, complete, earlierTierSlots)) { CompleteShopLevels = (int[])earlierLevels.Clone() });
                    }
                    if (current.Complete)
                    {
                        complete++;
                        if (current.Level is >= 1 and <= 11) earlierLevels[current.Level.Value - 1]++;
                        foreach (var exact in current.ExactOffers)
                        {
                            var tier = TftShopSet19Reference.OrdinaryTier(exact.ExactChampionId!);
                            if (tier > 0 && tier == exact.Cost) earlierTierSlots[tier]++;
                        }
                    }
                }
                confirmed++;
            }
        }
    }

    private static bool HasConsistentSourceClocks(IReadOnlyList<ChapterInput> inputs)
    {
        foreach (var (input, chapter) in inputs)
        {
            if (input.CapturedAt == default || input.GameSeconds is not double game || !double.IsFinite(game) ||
                chapter.RecordedAtUtc is not DateTimeOffset recorded || chapter.GameStartSeconds is not double start ||
                chapter.GameEndSeconds is not double end || !double.IsFinite(start) || !double.IsFinite(end) ||
                Math.Abs((end - start) - (chapter.EndSeconds - chapter.StartSeconds)) > FpsWindowTolerance)
                return false;
            var relative = input.Offset - chapter.StartSeconds;
            if (Math.Abs(relative - (input.CapturedAt - recorded).TotalSeconds) > FpsWindowTolerance ||
                Math.Abs(relative - (game - start)) > FpsWindowTolerance)
                return false;
        }

        double? lastGame = null;
        foreach (var physical in inputs.GroupBy(entry => entry.Button.CapturedAt.UtcTicks).OrderBy(group => group.Key))
        {
            if (physical.GroupBy(entry => entry.Chapter).Any(copies => copies.Count() != 1)) return false;
            var min = physical.Min(entry => entry.Button.GameSeconds!.Value);
            var max = physical.Max(entry => entry.Button.GameSeconds!.Value);
            if (max - min > FpsWindowTolerance || (lastGame is double last && min < last - FpsWindowTolerance))
                return false;
            lastGame = Math.Max(lastGame ?? max, max);
        }
        return true;
    }

    private static OfferAttempt CollapseReads(IEnumerable<OfferAttempt> alternatives)
    {
        var reads = alternatives.Select(attempt => attempt.Read).OfType<EarlierOfferRoll>()
            .OrderByDescending(roll => roll.Complete)
            .ThenByDescending(roll => roll.ExactOffers.Count)
            .ThenBy(roll => roll.ObservedAt).ToArray();
        if (reads.Length == 0) return new(false, null);
        var contradictory = reads.SelectMany(roll => roll.ExactOffers).GroupBy(card => card.Slot)
            .Any(group => group.Select(card => card.ExactChampionId).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any());
        if (contradictory) return new(true, null);
        var best = reads[0];
        return new(true, best.Complete && reads.Any(r => r.Complete && r.Level != best.Level)
            ? best with { Level = null } : best);
    }
}
