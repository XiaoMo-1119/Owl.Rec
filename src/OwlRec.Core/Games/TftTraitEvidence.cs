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

    // A purchase or emblem acquisition does not show that a unit/item made the final board.
    // Even upgrades are only a proxy: report active traits backed by two distinct named
    // upgraded champions near the end, mark them as estimates, and omit everything else.
    internal static IReadOnlyList<TftFinalTrait> Estimate(IReadOnlyList<TftShopRound>? rounds,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits, double end)
    {
        if (rounds is not { Count: > 0 } || !double.IsFinite(end) || end <= 0) return [];
        var names = new Dictionary<string, TftChampionInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in champions)
        {
            if (c.Traits is not { Count: > 0 }) continue;
            names.TryAdd(TftAugmentText.Normalize(c.Name), c);
            names.TryAdd(TftAugmentText.Normalize(c.Id), c);
        }

        var byAlias = new Dictionary<string, TftTraitCatalogItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in traits)
        {
            byAlias.TryAdd(TftAugmentText.Normalize(t.ApiName), t);
            byAlias.TryAdd(TftAugmentText.Normalize(t.Name), t);
            if (Aliases(t) is { } aliases)
                foreach (var alias in aliases) byAlias.TryAdd(TftAugmentText.Normalize(alias), t);
        }

        var units = rounds.SelectMany(r => r.StarHits)
            .Where(h => h.Source == "event" && h.StarLevel is 2 or 3 && h.OffsetSeconds >= Math.Max(0, end - 120) && h.OffsetSeconds <= end)
            .Select(h => names.GetValueOrDefault(TftAugmentText.Normalize(h.UnitName)))
            .OfType<TftChampionInfo>().DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var votes = units.SelectMany(c => c.Traits!
            .Select(raw => byAlias.GetValueOrDefault(TftAugmentText.Normalize(raw)))
            .OfType<TftTraitCatalogItem>().DistinctBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase));
        var result = new List<TftFinalTrait>();
        foreach (var group in votes.GroupBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase))
        {
            var count = group.Count();
            if (count < 2) continue;
            var trait = group.First();
            var (style, next) = Breakpoint(trait, count);
            if (style > 0) result.Add(new(trait.ApiName, trait.Name, count, style, next,
                Math.Round(end, 1), "deduced", trait.IconFile));
        }
        return result.OrderByDescending(t => t.ActiveStyle).ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }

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
