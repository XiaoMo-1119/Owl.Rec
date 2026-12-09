using System.Text.RegularExpressions;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftShopChampionCatalogs
{
    private readonly Dictionary<string, Lazy<TftShopChampionMatcher>> _byLocale;
    private readonly Lazy<TftShopChampionMatcher> _all;

    internal TftShopChampionCatalogs(IReadOnlyList<TftChampionInfo> champions)
    {
        _byLocale = champions.GroupBy(champion => champion.Locale, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => new Lazy<TftShopChampionMatcher>(() => new(group)),
                StringComparer.OrdinalIgnoreCase);
        _all = new(() => new(champions));
    }

    // Only baseline scanning falls back to the all-language source order.
    internal TftShopChampionMatcher ForBaseline(string locale) => Find(locale) ?? _all.Value;

    internal TftShopChampionMatcher? Find(string locale) =>
        _byLocale.TryGetValue(locale, out var catalog) ? catalog.Value : null;
}

// One read-only index per used locale (or the original all-language fallback).
// Keep catalog order for exact fallbacks, strict duplicate checks, and fuzzy ties.
internal sealed class TftShopChampionMatcher
{
    private static readonly Regex TrailingCostRegex = new(
        @"([1-5])\s*$", RegexOptions.CultureInvariant);

    internal readonly record struct Token(string NormalizedName, int ParsedCost);

    private readonly (TftChampionInfo Champion, string Name)[] _orderedChampions;
    private readonly Dictionary<string, List<TftChampionInfo>> _exactNames = new(StringComparer.Ordinal);

    internal TftShopChampionMatcher(IEnumerable<TftChampionInfo> catalog)
    {
        _orderedChampions = catalog.Select(champion =>
        {
            var normalized = TftAugmentText.Normalize(champion.Name);
            if (normalized.Length > 0)
            {
                if (!_exactNames.TryGetValue(normalized, out var list))
                    _exactNames.Add(normalized, list = []);
                list.Add(champion);
            }
            return (champion, normalized);
        }).ToArray();
    }

    internal int Count => _orderedChampions.Length;

    internal static Token Parse(string text)
    {
        var cleaned = text.Trim();
        var parsedCost = 0;
        var suffix = TrailingCostRegex.Match(cleaned);
        if (suffix.Success && int.TryParse(suffix.Groups[1].Value, out var cost))
        {
            parsedCost = cost;
            cleaned = cleaned[..suffix.Index].Trim();
        }
        return new(TftAugmentText.Normalize(cleaned), parsedCost);
    }

    internal (TftChampionInfo? Champion, int ParsedCost) Match(Token label)
    {
        if (Count == 0) return (null, 0);
        var (norm, parsedCost) = label;
        if (norm.Length == 0) return (null, parsedCost);

        if (_exactNames.TryGetValue(norm, out var exactNames))
        {
            foreach (var champion in exactNames)
                if (parsedCost == 0 || champion.Cost == parsedCost)
                    return (champion, parsedCost);
            return (exactNames[0], parsedCost);
        }

        TftChampionInfo? best = null;
        var bestScore = 0.0;
        foreach (var (champ, cn) in _orderedChampions)
        {
            if (cn.Length == 0) continue;

            double score;
            if (norm.Contains(cn, StringComparison.Ordinal) || cn.Contains(norm, StringComparison.Ordinal))
            {
                var shorter = Math.Min(norm.Length, cn.Length);
                var longer = Math.Max(norm.Length, cn.Length);
                if (shorter < 2 && longer > 2) continue;
                score = 0.72 + 0.25 * ((double)shorter / longer);
            }
            else
            {
                var dist = Levenshtein(norm, cn);
                var maxLen = Math.Max(norm.Length, cn.Length);
                score = 1.0 - (double)dist / maxLen;
            }

            if (parsedCost > 0 && champ.Cost == parsedCost)
            {
                score += 0.06;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = champ;
            }
        }

        return bestScore >= 0.62 ? (best, parsedCost) : (null, parsedCost);
    }

    internal TftChampionInfo? MatchRecovery(Token label)
    {
        var (normalized, cost) = label;
        if (!_exactNames.TryGetValue(normalized, out var exactNames)) return null;

        TftChampionInfo? match = null;
        foreach (var champ in exactNames)
        {
            if (cost != 0 && cost != champ.Cost) continue;
            if (match is not null && match.Id != champ.Id) return null;
            match = champ;
        }
        return match;
    }

    private static int Levenshtein(string a, string b)
    {
        var n = a.Length;
        var m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        // Two bounded rows stay on the stack for normal champion names.
        // Unusually long catalog labels use the old-sized heap rows.
        const int stackRowLimit = 64;
        Span<int> prev = m < stackRowLimit ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> curr = m < stackRowLimit ? stackalloc int[m + 1] : new int[m + 1];
        for (var j = 0; j <= m; j++) prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            var swap = prev;
            prev = curr;
            curr = swap;
        }

        return prev[m];
    }
}
