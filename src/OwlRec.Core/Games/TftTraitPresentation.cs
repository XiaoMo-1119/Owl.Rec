using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static class TftTraitPresentation
{
    internal static IReadOnlyList<TftFinalTrait> WithoutSiteDescriptions(IReadOnlyList<TftFinalTrait> rows) =>
        rows.Any(row => row.Description is not null || row.DescriptionSource is not null ||
            row.DescriptionLocale is not null || row.DescriptionVersion is not null)
            ? rows.Select(row => row with
            {
                Description = null, DescriptionSource = null, DescriptionLocale = null, DescriptionVersion = null
            }).ToArray()
            : rows;

    internal static IReadOnlyList<TftFinalTrait> WithCatalogBreakpoints(IReadOnlyList<TftFinalTrait> rows,
        IReadOnlyList<TftTraitCatalogItem> catalog, string? appLanguage)
    {
        var locale = appLanguage?.Replace('-', '_').ToLowerInvariant() switch
        {
            "zh_tw" => "zh_TW",
            "zh_cn" => "zh_CN",
            _ => "en_US"
        };
        var byId = catalog.ToLookup(t => t.ApiName, StringComparer.OrdinalIgnoreCase);
        return rows.Select(row =>
        {
            var data = byId[row.ApiName].Where(t => t.Breakpoints is { Count: > 0 }).Select(t =>
                (t.Locale, Values: t.Breakpoints!.Where(b => b.MinUnits > 0).Select(b => b.MinUnits).Distinct().Order().ToArray()))
                .Where(t => t.Values.Length > 0).ToArray();
            var preferred = data.Where(t => string.Equals(t.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
            var candidates = preferred.Length > 0 ? preferred : data;
            // A same-name trait from a different set isn't evidence. If the exact
            // ID still has conflicting available thresholds, don't present a guess.
            var agreed = candidates.Length > 0 && candidates.All(t => t.Values.SequenceEqual(candidates[0].Values))
                ? candidates[0].Values : null;
            return row with { Breakpoints = agreed };
        }).ToArray();
    }
}
