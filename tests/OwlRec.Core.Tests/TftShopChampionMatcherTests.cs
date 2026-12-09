using System.Text.RegularExpressions;
using OwlRec.Core.Games;
using OwlRec.Core.Plugins;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftShopChampionMatcherTests
{
    [Fact]
    public void OrderedExactFallbackAndStrictRecoveryPreserveDuplicateIdentityRules()
    {
        var original = new TftChampionInfo("DA_Ahri", "  ＡＨＲＩ ", 4, "en_US", "original.png");
        var sameId = original with { Name = "A-hri.", ImageFile = "alias.png" };
        var caseVariant = original with { Id = "da_ahri", ImageFile = "variant.png" };
        var otherCost = original with { Id = "DA_Other", Cost = 2, ImageFile = "other.png" };
        var ordered = new TftShopChampionMatcher([original, sameId, otherCost]);

        Assert.Same(original, ordered.Match(TftShopChampionMatcher.Parse("Ahri")).Champion);
        Assert.Same(otherCost, ordered.Match(TftShopChampionMatcher.Parse("Ahri 2")).Champion);
        Assert.Equal((original, 3), ordered.Match(TftShopChampionMatcher.Parse("Ahri 3")));
        Assert.Same(sameId, ordered.MatchRecovery(TftShopChampionMatcher.Parse("Ahri 4")));
        Assert.Null(ordered.MatchRecovery(TftShopChampionMatcher.Parse("Ahri")));
        Assert.Null(ordered.MatchRecovery(TftShopChampionMatcher.Parse("Ahri 3")));
        Assert.Null(new TftShopChampionMatcher([original, caseVariant]).MatchRecovery(TftShopChampionMatcher.Parse("Ahri 4")));

        var one = original with { Name = "Bark" };
        var two = original with { Name = "Barn" };
        var tied = TftShopChampionMatcher.Parse("Bar 4");
        Assert.Same(one, new TftShopChampionMatcher([one, two]).Match(tied).Champion);
        Assert.Same(two, new TftShopChampionMatcher([two, one]).Match(tied).Champion);
        Assert.Null(ordered.MatchRecovery(TftShopChampionMatcher.Parse("Ahr 4")));
    }

    [Fact]
    public void LocaleLookupKeepsFirstInputOrderAndBaselineOnlyFallback()
    {
        var tw = new TftChampionInfo("AhriTW", "阿璃", 4, "ZH_tw");
        var twAlternate = tw with { Id = "AhriTWExact", Locale = "zh_TW", Cost = 3 };
        var cn = tw with { Id = "AhriCN", Name = "阿狸", Locale = "zh_CN" };
        var en = tw with { Id = "AhriEN", Name = "Ahri", Locale = "en_US" };
        var catalogs = new TftShopChampionCatalogs([en, tw, cn, twAlternate]);

        var taiwan = Assert.IsType<TftShopChampionMatcher>(catalogs.Find("zh_TW"));
        Assert.Same(taiwan, catalogs.Find("ZH_tw"));
        Assert.Same(tw, taiwan.Match(TftShopChampionMatcher.Parse("阿璃")).Champion);
        Assert.Same(twAlternate, taiwan.Match(TftShopChampionMatcher.Parse("阿璃 3")).Champion);
        Assert.Same(cn, catalogs.ForBaseline("zh_CN").MatchRecovery(TftShopChampionMatcher.Parse("阿狸 4")));
        Assert.Same(en, catalogs.ForBaseline("EN_us").MatchRecovery(TftShopChampionMatcher.Parse("Ahri 4")));
        Assert.Null(catalogs.Find("ja_JP"));
        Assert.Same(catalogs.ForBaseline("ja_JP"), catalogs.ForBaseline("ko_KR"));
        Assert.Same(tw, catalogs.ForBaseline("ja_JP").Match(TftShopChampionMatcher.Parse("阿璃 4")).Champion);
        Assert.NotSame(taiwan, new TftShopChampionCatalogs([tw]).Find("zh_TW"));
    }

    [Theory]
    [InlineData(23)]
    [InlineData(62)]
    [InlineData(240)]
    [InlineData(403)]
    [InlineData(1979)]
    [InlineData(2026)]
    public void IndexedMatcherMatchesPreviousFullResultsAcrossLocaleAndCostPermutations(int seed)
    {
        var random = new Random(seed);
        var catalog = MakeCatalog(random);
        var index = new TftShopChampionCatalogs(catalog);
        foreach (var locale in new[] { "en_US", "ZH_tw", "zh_CN", "ja_JP" })
        {
            var local = catalog.Where(champ => string.Equals(champ.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (local.Length == 0) local = catalog;
            var matcher = index.ForBaseline(locale);
            foreach (var text in MakeQueries(random, local, 325))
            {
                var label = TftShopChampionMatcher.Parse(text);
                var original = LegacyMatch(text, local);
                var actual = matcher.Match(label);
                Assert.Equal(original.ParsedCost, actual.ParsedCost);
                Assert.Same(original.Champion, actual.Champion);
                Assert.Same(LegacyRecovery(text, local), matcher.MatchRecovery(label));
            }
        }

        foreach (var text in new[] { "", " 　 ", " 5 ", "+", "－５", "阿璃3" })
        {
            var empty = new TftShopChampionMatcher([]);
            Assert.Equal(LegacyMatch(text, []), empty.Match(TftShopChampionMatcher.Parse(text)));
            Assert.Null(empty.MatchRecovery(TftShopChampionMatcher.Parse(text)));
        }
    }

    [Theory]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(150)]
    public void FuzzyDistanceMatchesTheOldHeapRowsAcrossTheBoundedStackLimit(int length)
    {
        var prefix = new string('B', length - 2);
        TftChampionInfo[] catalog = [
            new("first", prefix + "AN", 2, "en_US"),
            new("second", prefix + "BD", 3, "en_US"),
            new("third", prefix + "NX", 3, "en_US")
        ];
        var matcher = new TftShopChampionMatcher(catalog);
        foreach (var text in new[] { prefix + "AZ", prefix + "AX 3", "C" + prefix[..^1] + "BN", prefix[..^5] + "LYX" })
        {
            var expected = LegacyMatch(text, catalog);
            var actual = matcher.Match(TftShopChampionMatcher.Parse(text));
            Assert.Equal(expected.ParsedCost, actual.ParsedCost);
            Assert.Same(expected.Champion, actual.Champion);
        }
    }

    internal static TftChampionInfo[] MakeCatalog(Random random)
    {
        var catalog = new List<TftChampionInfo>();
        string[] en = ["Ahri", "Kha’Zix", "Kai'Sa", "Miss Fortune", "Dr. Mundo", "Lux", "Jax", "Alistar", "Kled", "Fizz", "Kennen", "Jhin", "Nunu & Willump", "Neeko"];
        string[] tw = ["阿璃", "卡力斯", "凱莎", "好運姐", "蒙多醫生", "拉克絲", "賈克斯", "亞歷斯塔", "克雷德", "飛斯", "凱能", "燼", "努努和威朗普", "妮可"];
        string[] cn = ["阿狸", "卡兹克", "卡莎", "厄运小姐", "蒙多医生", "拉克丝", "贾克斯", "阿利斯塔", "克烈", "菲兹", "凯南", "烬", "努努和威朗普", "妮蔻"];
        foreach (var (locale, names, symbols) in new[] {
            ("en_US", en, "bcefijklmopqstxyz"), ("zh_TW", tw, "音星文月光飛獅特璐"), ("zh_CN", cn, "音星文月光飞狮特璐") })
        {
            for (var i = 0; i < 52; i++)
            {
                var name = names[i % names.Length];
                if (i >= names.Length && i % 3 != 0)
                    name += new string(Enumerable.Range(0, random.Next(1, 5)).Select(_ => symbols[random.Next(symbols.Length)]).ToArray());
                catalog.Add(new($"DA_Alias_{i}", name, random.Next(0, 8), locale, $"sample_{i}.png"));
                if (i % 8 == 0)
                    catalog.Add(new(i % 16 == 0 ? $"DA_Alias_{i}" : $"da_alias_{i}", $"【{name}】",
                        catalog[^1].Cost, locale.ToUpperInvariant(), $"alias_{i}.png"));
            }
            catalog.Add(new("DA_Punctuation", "？？！", 5, locale));
            catalog.Add(new("DA_Empty", "", 1, locale));
            catalog.Add(new("DA_One", "A", 1, locale));
            catalog.Add(new("DA_Composed", "e\u0301 +", 3, locale));
        }
        var array = catalog.ToArray();
        random.Shuffle(array.AsSpan());
        return array;
    }

    internal static string[] MakeQueries(Random random, TftChampionInfo[] candidates, int count)
    {
        var queries = new string[count];
        for (var i = 0; i < count; i++)
        {
            var name = candidates[random.Next(candidates.Length)].Name;
            var variant = random.Next(12);
            var modified = variant switch
            {
                1 when name.Length > 0 => name[..^1],
                2 when name.Length > 1 => name[0] + "奧" + name[2..],
                3 => name.ToUpperInvariant(),
                4 => name + "+ ",
                5 => name + "Ｘ",
                6 => string.Empty,
                7 => "　　　",
                8 => "完全不同的商店文字",
                _ => name
            };
            var suffix = random.Next(6) switch
            {
                0 => "  " + random.Next(0, 9),
                1 => " ５ ",
                2 => "【5】",
                _ => ""
            };
            queries[i] = modified + suffix;
        }
        return queries;
    }

    // Previous scan implementation, intentionally independent of the new index and parse path.
    private static readonly Regex TrailingCostRegex = new(
        @"([1-5])\s*$",
        RegexOptions.CultureInvariant);

    internal static (TftChampionInfo? Champion, int ParsedCost) LegacyMatch(
        string ocrText,
        IReadOnlyList<TftChampionInfo> catalog)
    {
        if (string.IsNullOrWhiteSpace(ocrText) || catalog.Count == 0)
        {
            return (null, 0);
        }

        var parsedCost = 0;
        var cleaned = ocrText.Trim();
        var costMatch = TrailingCostRegex.Match(cleaned);
        if (costMatch.Success && int.TryParse(costMatch.Groups[1].Value, out var c))
        {
            parsedCost = c;
            cleaned = cleaned[..costMatch.Index].Trim();
        }

        var norm = TftAugmentText.Normalize(cleaned);
        if (norm.Length == 0)
        {
            return (null, parsedCost);
        }

        TftChampionInfo? exactFallback = null;
        foreach (var champ in catalog)
        {
            var cn = TftAugmentText.Normalize(champ.Name);
            if (cn == norm)
            {
                if (parsedCost == 0 || champ.Cost == parsedCost) return (champ, parsedCost);
                exactFallback ??= champ;
            }
        }
        if (exactFallback is not null) return (exactFallback, parsedCost);

        TftChampionInfo? best = null;
        var bestScore = 0.0;
        foreach (var champ in catalog)
        {
            var cn = TftAugmentText.Normalize(champ.Name);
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

    internal static TftChampionInfo? LegacyRecovery(string text, IReadOnlyList<TftChampionInfo> catalog)
    {
        var cleaned = text.Trim();
        var cost = 0;
        var suffix = TrailingCostRegex.Match(cleaned);
        if (suffix.Success && int.TryParse(suffix.Groups[1].Value, out cost))
            cleaned = cleaned[..suffix.Index].Trim();

        var normalized = TftAugmentText.Normalize(cleaned);
        if (normalized.Length == 0) return null;

        TftChampionInfo? match = null;
        foreach (var champ in catalog)
        {
            if ((cost != 0 && cost != champ.Cost) || TftAugmentText.Normalize(champ.Name) != normalized)
                continue;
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

        var prev = new int[m + 1];
        var curr = new int[m + 1];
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
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }
}
