using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    internal static bool IsShopStageEvent(TimelineEvent item) => StageEventRegex.IsMatch(item.Label ?? string.Empty);
}

/// <summary>Postgame comparison, not live odds or an estimate of unrecorded offers/buys.</summary>
internal static class TftShopLuckAnalyzer
{
    private const int SlotsPerShop = 5;
    private const double FpsWindowTolerance = 0.26;
    private const double MaxInputToVisualSeconds = 1.5;
    private const double MaxGapBetweenVisualsSeconds = 2.0;
    private const double StageMarkerDelaySeconds = 2.0;

    // These plugin-local DTOs are reflected/converted at the host boundary.
    // Old hosts can still load the analyzer without referencing new host types.
    internal sealed record EqualTierReference(double ExpectedCopies, int SameTierSlots, int OrdinaryChampionCount, string CatalogVersion);
    internal sealed record Target(string ChampionId, string Name, IReadOnlyDictionary<string, string> Names, int Cost,
        int? OfferedCopies, int? AcquiredCopies = null, double? ExpectedCopies = null, EqualTierReference? EqualTierReference = null);
    internal sealed record Result(int ConfirmedRerolls, int? ConfirmedFreeRerolls, int SampledRerolls, int SampledSlots,
        string BaselineStatus, string? BaselinePatch, IReadOnlyList<Target> Targets);

    private readonly record struct ButtonEvidence(int Index, double Offset);

    internal static Result Analyze(ClipRecord clip,
        IReadOnlyList<TftShopReviewer.ObservedShopFrame> frames, IReadOnlyList<TftChampionInfo> catalog)
    {
        var visibleStageOffsets = (clip.Events ?? [])
            .Where(TftShopReviewer.IsShopStageEvent)
            .Select(item => item.OffsetSeconds).Where(double.IsFinite).Distinct().Order().ToArray();
        var editOffsets = (clip.Metadata?.Chapters ?? [])
            .SelectMany(chapter => new[] { chapter.StartSeconds, chapter.EndSeconds })
            .Where(time => double.IsFinite(time) && time > 0 && time < clip.DurationSeconds)
            .Distinct().Order().ToArray();
        var buttons = (clip.Metadata?.TftShopActionHints ?? [])
            .Select((hint, index) => (hint, index))
            .Where(value => string.Equals(value.hint.Action, "reroll", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(value.hint.Source, "click", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(value.hint.Source, "key", StringComparison.OrdinalIgnoreCase)))
            .Select(value => new ButtonEvidence(value.index, value.hint.OffsetSeconds))
            .Where(button => double.IsFinite(button.Offset) && button.Offset >= 0 && button.Offset <= clip.DurationSeconds)
            .OrderBy(button => button.Offset).ToArray();
        var units = BuildIdentities(catalog);
        var shownTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var offers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ordinaryTierSlots = new int[6];
        var consumed = new HashSet<int>();
        var confirmed = 0;
        var sampled = 0;
        var recordedSet = clip.Metadata?.TftFinalBoard?.SetNumber;
        var verifiedSet19 = recordedSet == TftShopSet19Reference.SetNumber;

        var unsupportedMode = (recordedSet is > 0 && !verifiedSet19) || clip.Metadata?.GameMode is { } mode &&
            (mode.Contains("DOUBLE", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("TURBO", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("HYPER", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("SPECIAL", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("REVIVAL", StringComparison.OrdinalIgnoreCase));

        // HUD-only changes are not shops; don't sort them into artificial draws.
        TftShopReviewer.ObservedShopFrame? previous = null;
        foreach (var after in frames)
        {
            if (after.IsXpOnlyUpdate) continue;
            if (previous is { } before && TryMatchButton(before, after, buttons, visibleStageOffsets, editOffsets) is { } input &&
                consumed.Add(input.Index))
            {
                confirmed++;
                if (!unsupportedMode)
                {
                    var matches = after.Slots.Where(card => card.Slot is >= 1 and <= SlotsPerShop &&
                            card.ExactChampionId is { } id && units.GetValueOrDefault(id)?.Cost == card.Cost)
                        .ToArray();
                    foreach (var card in matches) shownTargets.Add(card.ExactChampionId!);

                    // A complete comparable draw needs observed identity in every original slot
                    // and the level read on that same frame. Missing/recovered/fuzzy OCR is never a miss.
                    if (after.Level is >= 1 and <= 11 && after.Slots.Count == SlotsPerShop && matches.Length == SlotsPerShop &&
                        matches.Select(card => card.Slot).Distinct().Count() == SlotsPerShop)
                    {
                        sampled++;
                        foreach (var card in matches)
                        {
                            offers[card.ExactChampionId!] = offers.GetValueOrDefault(card.ExactChampionId!) + 1;
                            var tier = verifiedSet19 ? TftShopSet19Reference.OrdinaryTier(card.ExactChampionId!) : 0;
                            if (tier > 0 && tier == card.Cost) ordinaryTierSlots[tier]++;
                        }
                    }
                }
            }
            previous = after;
        }

        if (verifiedSet19 && sampled > 0)
        {
            foreach (var target in units.Values)
                if (TftShopSet19Reference.OrdinaryTier(target.ChampionId) == target.Cost) shownTargets.Add(target.ChampionId);
        }

        var result = shownTargets.Select(id => units[id])
            .Select(target => target with
            {
                OfferedCopies = sampled > 0 ? offers.GetValueOrDefault(target.ChampionId) : null,
                EqualTierReference = BuildEqualTierReference(target)
            })
            .OrderBy(target => target.Cost).ThenBy(target => target.ChampionId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // A confirmed reroll doesn't require a gold debit, so free draws are included.
        // Unchanged gold does not prove a free roll; disappearance alone does not prove buying.
        // This replay contains neither a trusted patch fingerprint nor per-match shop rules.
        // Do not substitute the running catalog version or pretend its pool is this match's pool.
        var eligibility = unsupportedMode ? "unsupportedRules" : sampled == 0 ? "noCompleteSamples" : "unknownPatch";
        return new(confirmed, null, sampled, sampled * SlotsPerShop, eligibility, null, result);

        EqualTierReference? BuildEqualTierReference(Target target)
        {
            if (!verifiedSet19 || sampled == 0) return null;
            var tier = TftShopSet19Reference.OrdinaryTier(target.ChampionId);
            if (tier == 0 || tier != target.Cost) return null;
            var cohort = TftShopSet19Reference.OrdinaryChampionCount(tier);
            var slots = ordinaryTierSlots[tier];
            if (cohort == 0 || slots == 0) return null;

            // Conditional scenario only: among the observed *ordinary* same-tier
            // slots, assume an initial equal-weight ordinary roster. No odds table,
            // current pool contents, unlocks or changes in actual play are inferred.
            return new(slots / (double)cohort, slots, cohort, TftShopSet19Reference.CatalogVersion);
        }
    }

    private static ButtonEvidence? TryMatchButton(TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after, IReadOnlyList<ButtonEvidence> buttons,
        double[] stages, double[] edits)
    {
        var end = after.OffsetSeconds;
        if (!double.IsFinite(end) || before.LastMatchingVisualOffset is not double lastBefore ||
            !double.IsFinite(lastBefore) || lastBefore < before.OffsetSeconds || lastBefore >= end ||
            after.FirstMatchingVisualOffset is not double firstAfter || !double.IsFinite(firstAfter) ||
            firstAfter <= lastBefore || firstAfter >= end ||
            end - lastBefore > MaxGapBetweenVisualsSeconds || stages.Length == 0)
            return null;

        // Clip frame times are 2 fps. Reject ambiguous inputs near either side of
        // the old/new boundary, including repeated D presses in a single sampled draw.
        var start = Math.Max(before.OffsetSeconds, lastBefore - FpsWindowTolerance);
        var i = LowerBound(buttons, start);
        if (i >= buttons.Count) return null;
        var candidate = buttons[i];
        if (candidate.Offset <= before.OffsetSeconds || candidate.Offset > firstAfter ||
            end - candidate.Offset > MaxInputToVisualSeconds ||
            i + 1 < buttons.Count && buttons[i + 1].Offset <= end + FpsWindowTolerance)
            return null;

        // A new round can mimic a manual refresh. Live stage markers may arrive
        // late; never credit a D near that transition or across a stitched cut.
        var stageIndex = Array.BinarySearch(stages, start);
        if (stageIndex >= 0 || ~stageIndex == 0 ||
            (~stageIndex < stages.Length && stages[~stageIndex] <= end + StageMarkerDelaySeconds) ||
            HasBoundary(edits, start, end + FpsWindowTolerance))
            return null;

        return candidate;
    }

    private static bool HasBoundary(double[] boundaries, double start, double end)
    {
        var index = Array.BinarySearch(boundaries, start);
        if (index < 0) index = ~index;
        return index < boundaries.Length && boundaries[index] <= end;
    }

    private static int LowerBound(IReadOnlyList<ButtonEvidence> buttons, double offset)
    {
        var left = 0;
        var right = buttons.Count;
        while (left < right)
        {
            var center = left + (right - left) / 2;
            if (buttons[center].Offset < offset) left = center + 1;
            else right = center;
        }
        return left;
    }

    private static Dictionary<string, Target> BuildIdentities(IReadOnlyList<TftChampionInfo> fullCatalog)
    {
        var targets = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in fullCatalog.Where(champion => !string.IsNullOrWhiteSpace(champion.Id))
                     .GroupBy(champion => champion.Id, StringComparer.OrdinalIgnoreCase))
        {
            var costs = family.Select(champion => champion.Cost).Distinct().ToArray();
            if (costs.Length != 1 || costs[0] is < 1 or > 7) continue;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in family.Where(champion => !string.IsNullOrWhiteSpace(champion.Name) &&
                         champion.Locale is "zh_TW" or "zh_CN" or "en_US"))
                names.TryAdd(name.Locale, name.Name);
            var preferred = names.GetValueOrDefault("en_US") ?? names.Values.FirstOrDefault();
            if (preferred is null) continue;
            targets.Add(family.Key, new(family.Key, preferred, names, costs[0], null));
        }
        return targets;
    }
}
