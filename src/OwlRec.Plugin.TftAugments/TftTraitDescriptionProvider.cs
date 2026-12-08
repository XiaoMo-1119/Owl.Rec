using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftTraitDescriptionProvider : ITftTraitDescriptionProvider
{
    internal const string Source = "Chokomkp Wiki";
    private static readonly Uri WikiUrl = new("https://www.chokomkp.com/data/s19/wiki.json");
    private const int MaximumBytes = 2 * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    });
    private static readonly Regex VersionToken = new(@"\brls-19\.\d{1,3}\.\d{1,3}\.\d{5,10}\b", RegexOptions.CultureInvariant);
    private static readonly Regex CanonicalSet19 = new(@"\A(?:TFT19_[A-Za-z0-9_]+|DA_[A-Za-z0-9_]+19(?:_[A-Za-z0-9_]+)?)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Placeholder = new(@"&(?:lt|gt|#(?:x[0-9a-f]+|[0-9]+));|\bhttps?://|\b(?:TODO|TBD|placeholder)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex WrittenQuantity = new(@"[一二三四五六七八九十百兩〇零]+\s*(?:秒|分鐘|層|格|%|％)", RegexOptions.CultureInvariant);
    private static readonly Regex SentenceDivider = new(@"(?<=[。！？])|[\r\n]+", RegexOptions.CultureInvariant);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Wiki? _catalog;
    private DateTimeOffset _nextFetch;

    internal sealed record Entry(string Key, string English, string TraditionalChinese, string? Description);
    internal sealed record Wiki(string Version, IReadOnlyList<Entry> Entries);

    public async Task<IReadOnlyList<TftFinalTrait>> AddDescriptionsAsync(IReadOnlyList<TftFinalTrait> rows,
        IReadOnlyList<TftTraitCatalogItem> catalog, int? recordedSet, CancellationToken ct)
    {
        if (recordedSet is not (null or 19) || !rows.Any(r => EligibleForSet19(r.ApiName, recordedSet))) return rows;
        var wiki = await LoadWikiAsync(ct);
        return wiki is null ? rows : Apply(rows, catalog, recordedSet, wiki);
    }

    internal static IReadOnlyList<TftFinalTrait> Apply(IReadOnlyList<TftFinalTrait> rows,
        IReadOnlyList<TftTraitCatalogItem> catalog, int? recordedSet, Wiki wiki)
    {
        if (recordedSet is not (null or 19)) return rows;
        var byId = catalog.ToLookup(t => t.ApiName, StringComparer.OrdinalIgnoreCase);
        return rows.Select(row =>
        {
            if (!EligibleForSet19(row.ApiName, recordedSet) || !byId[row.ApiName].Any()) return row;
            var forTrait = byId[row.ApiName];
            var equivalent = catalog.Where(t => EligibleForSet19(t.ApiName, recordedSet) &&
                !string.Equals(t.ApiName, row.ApiName, StringComparison.OrdinalIgnoreCase)).ToArray();
            var officialEn = Names(forTrait, "en_US");
            var officialZh = Names(forTrait, "zh_TW");
            officialEn.ExceptWith(Names(equivalent, "en_US"));
            officialZh.ExceptWith(Names(equivalent, "zh_TW"));
            var isChokoId = row.ApiName.StartsWith("Choko_", StringComparison.OrdinalIgnoreCase);
            var exactKey = TftAugmentText.Normalize(isChokoId ? row.ApiName[6..] : row.ApiName);
            var candidates = wiki.Entries.Where(entry => TftAugmentText.Normalize(entry.Key) == exactKey ||
                (!isChokoId && (officialEn.Contains(TftAugmentText.Normalize(entry.English)) ||
                    officialZh.Contains(TftAugmentText.Normalize(entry.TraditionalChinese))))).Take(2).ToArray();
            if (candidates.Length != 1 || candidates[0].Description is not { } description) return row;
            return row with
            {
                Description = description,
                DescriptionSource = Source,
                DescriptionVersion = wiki.Version,
                DescriptionLocale = "zh-TW"
            };
        }).ToArray();
    }

    private static bool EligibleForSet19(string apiName, int? recordedSet) => CanonicalSet19.IsMatch(apiName) ||
        (recordedSet == 19 && apiName.StartsWith("Choko_", StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> Names(IEnumerable<TftTraitCatalogItem> traits, string locale) => traits
        .Where(t => string.Equals(t.Locale, locale, StringComparison.OrdinalIgnoreCase))
        .Select(t => TftAugmentText.Normalize(t.Name)).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);

    private async Task<Wiki?> LoadWikiAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now < _nextFetch) return _catalog;
            _nextFetch = now.AddMinutes(30);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                using var response = await Http.GetAsync(WikiUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumBytes) return _catalog;
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var body = new MemoryStream();
                var buffer = new byte[8192];
                while (await input.ReadAsync(buffer, timeout.Token) is var n && n > 0)
                {
                    if (body.Length + n > MaximumBytes) return _catalog;
                    body.Write(buffer, 0, n);
                }
                if (ParsePublishedWiki(body.ToArray()) is { } parsed)
                {
                    _catalog = parsed;
                    _nextFetch = now.AddHours(8);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                // The tooltip remains useful with breakpoints if the optional Wiki is offline.
                System.Diagnostics.Debug.WriteLine($"TFT Wiki description unavailable: {ex.Message}");
            }
            return _catalog;
        }
        finally { _gate.Release(); }
    }

    internal static Wiki? ParsePublishedWiki(ReadOnlyMemory<byte> json)
    {
        if (json.IsEmpty || json.Length > MaximumBytes) return null;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (!string.Equals(ReadText(root, "patch", 16), "Set19", StringComparison.OrdinalIgnoreCase) ||
            !root.TryGetProperty("traits", out var traits) || traits.ValueKind != JsonValueKind.Array ||
            traits.GetArrayLength() is 0 or > 128) return null;
        var attribution = VersionToken.Match(ReadText(root, "codexSource", 500) ?? string.Empty);
        var version = attribution.Success ? $"Set 19 · {attribution.Value}" : "Set 19";
        var entries = new List<Entry>();
        foreach (var trait in traits.EnumerateArray())
        {
            var key = ReadText(trait, "key", 100);
            var en = ReadText(trait, "en", 80) ?? string.Empty;
            var zh = ReadText(trait, "zh", 80) ?? string.Empty;
            // Do not process numeric levels, placeholders, markup or stale measurements.
            if (key is not { Length: > 0 }) continue;
            entries.Add(new(key, en, zh, QualitativeOpening(ReadText(trait, "desc", 450))));
        }
        return entries.Any(e => e.Description is not null) ? new(version, entries) : null;
    }

    private static string? QualitativeOpening(string? description)
    {
        if (description is not { Length: > 0 } || description.IndexOfAny(['<', '>', '{', '}', '[', ']']) >= 0 ||
            Placeholder.IsMatch(description)) return null;
        // Use complete opening sentences verbatim. Stop rather than cutting out
        // numbers from a sentence or resuming after a potentially essential clause.
        var sentences = SentenceDivider.Split(description).Select(s => s.Trim()).Where(s => s.Length > 0)
            .TakeWhile(s => !s.Any(char.IsDigit) && !s.Contains('%') && !s.Contains('％') && !WrittenQuantity.IsMatch(s));
        var text = string.Concat(sentences);
        return text.Any(c => c is >= '\u4e00' and <= '\u9fff') ? text : null;
    }

    private static string? ReadText(JsonElement obj, string name, int max) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString()?.Trim() is { Length: > 0 } text && text.Length <= max &&
        !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ? text : null;
}
