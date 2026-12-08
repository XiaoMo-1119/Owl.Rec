using OwlRec.Core.Plugins;
using System.Text.RegularExpressions;

namespace OwlRec.App.Services;

internal static class TftOptionalUiRequestPolicy
{
    internal const string Origin = "https://app.owlrec.local";
    private const string AssetFolder = "assets/tft-optional/";
    internal const string Prefix = Origin + "/" + AssetFolder;
    internal enum Context { Other, Script, Stylesheet }
    private static readonly Regex BaseAssetPath = new(
        @"\A/assets/(?:(?:index|dices)-[A-Za-z0-9_-]{8,32}\.js|index-[A-Za-z0-9_-]{8,32}\.css)\z", RegexOptions.CultureInvariant);

    internal static string? GetBasePath(string requestUri, string method)
    {
        if (method != "GET" || !requestUri.StartsWith(Origin + "/", StringComparison.Ordinal)) return null;
        var path = requestUri[Origin.Length..];
        if (path is "/" or "/index.html" || path.StartsWith("/index.html?", StringComparison.Ordinal)) return "index.html";
        if (path is "/owlrec-logo.png" or "/favicon.ico") return "owlrec-logo.png";
        return path.Length < 90 && BaseAssetPath.IsMatch(path) ? path[1..] : null;
    }

    internal static string? GetAllowedPath(string requestUri, string method, string? topPage, Context context,
        string? origin, string? referer, string? fetchSite)
    {
        if (!string.Equals(method, "GET", StringComparison.Ordinal) ||
            !requestUri.StartsWith(Prefix, StringComparison.Ordinal) ||
            !DesktopCompanionPermission.IsTrustedPage(topPage) ||
            (origin is not null && !string.Equals(origin, Origin, StringComparison.Ordinal)) ||
            (referer is not null && !IsOwnOrigin(referer)) ||
            (fetchSite is not null && !string.Equals(fetchSite, "same-origin", StringComparison.Ordinal)) ||
            (origin is null && referer is null && fetchSite is null)) return null;

        var path = requestUri[(Origin.Length + 1)..];
        if (path.Length >= 100 || path.Contains('?') || path.Contains('#') || path.Contains('%') || path.Contains('\\')) return null;
        var name = path[AssetFolder.Length..];
        if (name.Length == 0 || name.Contains('/')) return null;
        return context switch
        {
            Context.Script when name.EndsWith(".js", StringComparison.Ordinal) => path,
            Context.Stylesheet when name.EndsWith(".css", StringComparison.Ordinal) => path,
            _ => null,
        };
    }

    private static bool IsOwnOrigin(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "app.owlrec.local" && uri.IsDefaultPort && uri.UserInfo.Length == 0;
}
