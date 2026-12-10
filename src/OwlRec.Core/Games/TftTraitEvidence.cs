using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

#if OWL_TFT_PLUGIN
internal static class PluginTraitEvidence
#else
internal static class HostTraitEvidence
#endif
{
#if OWL_TFT_PLUGIN
    // v2.9.19 hosts predate catalog aliases; an independently updated plugin must
    // not emit a hard get_Aliases reference that fails before the first OCR row.
    private static readonly Func<TftTraitCatalogItem, IReadOnlyList<string>?>? ReadAliases =
        typeof(TftTraitCatalogItem).GetProperty("Aliases")?.GetMethod?
            .CreateDelegate<Func<TftTraitCatalogItem, IReadOnlyList<string>?>>();
    internal static IReadOnlyList<string>? Aliases(TftTraitCatalogItem trait) => ReadAliases?.Invoke(trait);
#endif

    internal static double FinalBoardAnchor(ClipRecord clip) => clip.Events?
        .Where(e => e.EventType == TimelineEventType.MissionEnd && e.OffsetSeconds > 15)
        .Select(e => Math.Min(clip.DurationSeconds, e.OffsetSeconds))
        .DefaultIfEmpty(Math.Max(0, clip.DurationSeconds)).Max() ?? Math.Max(0, clip.DurationSeconds);

#if !OWL_TFT_PLUGIN
    internal static bool HasConfirmedOverflow(int? hiddenCount) => hiddenCount is >= 1 and <= 15;

    internal static bool IsBoardTrait(TftFinalTrait t) => t.Source == "final_board" && t.Count >= 1 &&
        (t.Count <= 15 || t.Count <= 20 && string.Equals(t.ApiName, "DA_KDA19", StringComparison.OrdinalIgnoreCase));

    internal static TftFinalTrait[] VisibleTraits(IReadOnlyList<TftFinalTrait>? existing) => (existing ?? [])
        .Where(t => (t.Count is >= 1 and <= 15 && (t.Source is "left_bar" or "both")) ||
                    IsBoardTrait(t) ||
                    (t.Count == 0 && t.Source == "left_bar_name"))
        .Select(t => t.Source == "both" // Old mixed counts cannot be unwound without rescanning the video.
            ? t with { Count = 0, ActiveStyle = 0, NextBreakpoint = null, Source = "left_bar_name" }
            : t)
        .ToArray();

    internal static TftAugmentReview RemoveLegacyEstimates(TftAugmentReview review)
    {
        if (review.FinalTraits is not { } existing) return review;
        var visible = VisibleTraits(existing);
        var inferred = existing.Where(t => t.Source == "deduced").ToArray();
        var allowPersisted = HasConfirmedOverflow(review.TraitOverflowCount) &&
            visible.Any(t => t.Source == "left_bar" && t.Count > 0) &&
            inferred.Length <= review.TraitOverflowCount.GetValueOrDefault() &&
            inferred.Select(t => t.ApiName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == inferred.Length &&
            inferred.All(t => t.Count > 0 && t.ActiveStyle > 0 && !visible.Any(v =>
                string.Equals(v.ApiName, t.ApiName, StringComparison.OrdinalIgnoreCase)));
        TftFinalTrait[] filtered = allowPersisted ? [.. visible, .. inferred] : visible;
        if (existing.SequenceEqual(filtered)) return review;
        return review with
        {
            FinalTraits = filtered,
            DetectedComp = null,
            CompProviderReviews = null,
            CompCatalogProvider = null,
            CompCatalogStatus = null
        };
    }

#endif

#if OWL_TFT_PLUGIN
    internal static (int Style, int? Next) Breakpoint(TftTraitCatalogItem trait, int count)
    {
        if (trait.Breakpoints is not { Count: > 0 } bps) return (count >= 2 ? 1 : 0, null);
        var active = 0;
        int? next = null;
        foreach (var bp in bps.OrderBy(b => b.MinUnits))
        {
            if (count >= bp.MinUnits) active = Math.Max(1, bp.Style);
            else next ??= bp.MinUnits;
        }
        return (active, next);
    }
#endif
}
