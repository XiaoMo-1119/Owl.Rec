using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static class TftHiddenTraitEstimator
{
    // Only infer from the host-provided recorded-match identity and verified
    // overflow marker. Board units are exact IDs; late recorded upgrades are a
    // weaker proxy, so require two different named champions for that fallback.
    internal static IReadOnlyList<TftFinalTrait> EstimateHidden(IReadOnlyList<TftShopRound>? rounds,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits, double end,
        TftFinalBoard? finalBoard, IReadOnlyList<TftFinalTrait> visible, int? hiddenCount)
    {
        if (!HostTraitEvidence.HasConfirmedOverflow(hiddenCount) || !visible.Any(t => t.Source == "left_bar" && t.Count > 0) ||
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
            if (PluginTraitEvidence.Aliases(t) is { } aliases)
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
            var (style, next) = PluginTraitEvidence.Breakpoint(trait, count);
            if (style > 0) result.Add(new(trait.ApiName, trait.Name, count, style, next,
                Math.Round(end, 1), "deduced", trait.IconFile));
        }
        // More eligible estimates than available slots means we cannot tell which
        // rows were hidden versus which OCR simply missed. Do not pick arbitrarily.
        if (result.Count > hiddenCount.GetValueOrDefault()) return [];
        return result.OrderByDescending(t => t.ActiveStyle).ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }
}
