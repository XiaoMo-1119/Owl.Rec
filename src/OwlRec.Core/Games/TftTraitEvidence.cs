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
#else
    private static IReadOnlyList<string>? Aliases(TftTraitCatalogItem trait) => trait.Aliases;
#endif

    internal static double FinalBoardAnchor(ClipRecord clip) => clip.Events?
        .Where(e => e.EventType == TimelineEventType.MissionEnd && e.OffsetSeconds > 15)
        .Select(e => Math.Min(clip.DurationSeconds, e.OffsetSeconds))
        .DefaultIfEmpty(Math.Max(0, clip.DurationSeconds)).Max() ?? Math.Max(0, clip.DurationSeconds);

#if !OWL_TFT_PLUGIN
    internal static bool HasConfirmedOverflow(int? hiddenCount) => hiddenCount is >= 1 and <= 15;

    internal static TftFinalTrait[] VisibleTraits(IReadOnlyList<TftFinalTrait>? existing) => (existing ?? [])
        .Where(t => (t.Count is >= 1 and <= 15 && (t.Source is "left_bar" or "both")) ||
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

    // Only the host can infer: it owns recorded-match identity and the verified
    // overflow marker. Board units are exact IDs; late recorded upgrades are a
    // weaker proxy, so require two different named champions for that fallback.
    internal static IReadOnlyList<TftFinalTrait> EstimateHidden(IReadOnlyList<TftShopRound>? rounds,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits, double end,
        TftFinalBoard? finalBoard, IReadOnlyList<TftFinalTrait> visible, int? hiddenCount)
    {
        if (!HasConfirmedOverflow(hiddenCount) || !visible.Any(t => t.Source == "left_bar" && t.Count > 0) ||
            !double.IsFinite(end) || end <= 0) return [];
        var names = new Dictionary<string, (string Id, TftChampionInfo? Champion)>(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<string, TftChampionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in champions)
        {
            if (c.Traits is not { Count: > 0 }) continue;
            ids.TryAdd(c.Id, c);
            void Register(string raw)
            {
                var name = TftAugmentText.Normalize(raw);
                if (name.Length == 0) return;
                if (!names.TryAdd(name, (c.Id, c)) && !string.Equals(names[name].Id, c.Id, StringComparison.OrdinalIgnoreCase))
                    names[name] = (string.Empty, null);
            }
            Register(c.Name);
            Register(c.Id);
        }

        var byAlias = new Dictionary<string, (string Id, TftTraitCatalogItem? Trait)>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in traits)
        {
            void Register(string raw)
            {
                var name = TftAugmentText.Normalize(raw);
                if (name.Length == 0) return;
                if (!byAlias.TryAdd(name, (t.ApiName, t)) && !string.Equals(byAlias[name].Id, t.ApiName, StringComparison.OrdinalIgnoreCase))
                    byAlias[name] = (string.Empty, null);
            }
            Register(t.ApiName);
            Register(t.Name);
            if (Aliases(t) is { } aliases)
                foreach (var alias in aliases) Register(alias);
        }

        var units = (finalBoard is not null
            ? finalBoard.Units.Select(u => ids.GetValueOrDefault(u.ChampionId))
            : (rounds ?? []).SelectMany(r => r.StarHits)
                .Where(h => h.Source == "event" && h.StarLevel is 2 or 3 &&
                    h.OffsetSeconds >= Math.Max(0, end - 90) && h.OffsetSeconds <= end)
                .Select(h => names.GetValueOrDefault(TftAugmentText.Normalize(h.UnitName)).Champion))
            .OfType<TftChampionInfo>().DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var votes = units.SelectMany(c => c.Traits!
            .Select(raw => byAlias.GetValueOrDefault(TftAugmentText.Normalize(raw)).Trait)
            .OfType<TftTraitCatalogItem>().DistinctBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase));
        var visibleIds = visible.Select(t => t.ApiName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<TftFinalTrait>();
        foreach (var group in votes.GroupBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase))
        {
            var count = group.Count();
            if (visibleIds.Contains(group.Key) || (finalBoard is null && count < 2)) continue;
            var trait = group.First();
            if (trait.Breakpoints is not { Count: > 0 }) continue;
            var (style, next) = Breakpoint(trait, count);
            if (style > 0) result.Add(new(trait.ApiName, trait.Name, count, style, next,
                Math.Round(end, 1), "deduced", trait.IconFile));
        }
        // More eligible estimates than available slots means we cannot tell which
        // rows were hidden versus which OCR simply missed. Do not pick arbitrarily.
        if (result.Count > hiddenCount.GetValueOrDefault()) return [];
        return result.OrderByDescending(t => t.ActiveStyle).ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }
#endif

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
}
