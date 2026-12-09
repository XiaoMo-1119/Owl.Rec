using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal static class TftChokoGuideUrl
{
    private const string Origin = "https://www.chokomkp.com/";
    private static readonly Regex ValidId = new(@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,199}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ExplicitDataSet = new(@"\A/data/s(18|19)/site-data\.json\z", RegexOptions.CultureInvariant);
    private static readonly Regex IdSet = new(@"\As(18|19)[_-]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static string Build(string? compId, int setNumber)
    {
        var homepage = setNumber switch { 18 => Origin + "?s=18", 19 => Origin + "?s=19", _ => Origin };
        if (string.IsNullOrWhiteSpace(compId) || !ValidId.IsMatch(compId)) return homepage;

        // Public app.js links to #c- plus the same ID with punctuation runs replaced by one dash.
        return homepage + "#c-" + Regex.Replace(compId, "[^A-Za-z0-9]+", "-");
    }

    internal static int SetFromFeed(string? dataUrl)
    {
        if (!TrySiteUri(dataUrl, out var site)) return 0;
        var exact = ExplicitDataSet.Match(site!.AbsolutePath);
        return exact.Success && int.TryParse(exact.Groups[1].Value, out var n) ? n : 0;
    }

    internal static TftDetectedComp? Repair(TftDetectedComp? match)
    {
        if (match is not { Source: TftCompSources.Choko }) return match;

        var n = 0;
        if (TrySiteUri(match.Url, out var site))
        {
            n = (site!.AbsolutePath, site.Query) switch
            {
                ("/", "?s=18") or ("/s18/", _) => 18,
                ("/", "?s=19") or ("/s19/", _) => 19,
                _ => 0
            };
        }
        if (n == 0 && match.CompId is { } id)
        {
            var prefix = IdSet.Match(id);
            if (prefix.Success) int.TryParse(prefix.Groups[1].Value, out n);
        }
        // Catalogs shipped by Owl.Rec before guide permalinks were restricted to S19.
        if (n == 0 && match.Url is not null) n = TftCompSources.Set;
        return match with { Url = Build(match.CompId, n) };
    }

    private static bool TrySiteUri(string? value, out Uri? site) =>
        Uri.TryCreate(value, UriKind.Absolute, out site) && site.Scheme == Uri.UriSchemeHttps && site.IsDefaultPort &&
        site.UserInfo.Length == 0 && (site.IdnHost is "www.chokomkp.com" or "chokomkp.com");
}
