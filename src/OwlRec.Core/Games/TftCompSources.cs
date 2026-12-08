using System.Text.Json;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed record TftCompCatalogResult(string Provider, string Status, TftCompCatalogEntry[] Entries);

internal static class TftCompSources
{
    public const string Choko = "chokomkp", Academy = "tftacademy";
    // The shipped catalog and the two public provider feeds both target Set 19.
    internal const int Set = 19;
    internal const string AcademyFeed = "https://tftacademy.com/api/tierlist/comps?set=19";
    internal static string Select(string? setting) => setting == Academy ? Academy : Choko;

    internal static string[] SelectedProviders(string? setting) => setting == "both" ? [Academy, Choko] : [Select(setting)];

    internal static bool HasCompEvidence(TftAugmentReview? review, TftFinalBoard? finalBoard = null) =>
        review?.FinalTraits?.Any(t => t.Count > 0) == true || finalBoard?.Units is { Count: > 1 };

    internal static TftAugmentReview MatchReview(
        TftAugmentReview review,
        IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions,
        TftFinalBoard? finalBoard = null)
    {
        var providerResults = catalogs.Select(c =>
        {
            var matched = TftCompMatcher.MatchBestComp(review.FinalTraits, review.ShopRounds, review.Rounds, c.Entries, traits, champions, finalBoard);
            return new TftCompProviderReview(c.Provider, c.Status, matched?.Source == c.Provider ? matched : null);
        }).ToArray();
        // Unambiguous deterministic primary for backward compatibility and a single title update.
        var primary = providerResults.Where(r => r.Match is not null).OrderByDescending(r => r.Match!.Confidence).FirstOrDefault();
        return review with
        {
            CompProviderReviews = providerResults,
            DetectedComp = primary?.Match ?? TftCompMatcher.MatchBestComp(review.FinalTraits, review.ShopRounds, review.Rounds, [], traits, champions, finalBoard),
            CompCatalogProvider = primary?.Provider ?? providerResults.FirstOrDefault()?.Provider,
            CompCatalogStatus = primary?.Status ?? providerResults.FirstOrDefault()?.Status
        };
    }

    internal static TftAugmentReview KeepInactiveResults(TftAugmentReview original, TftAugmentReview refreshed)
    {
        var current = refreshed.CompProviderReviews ?? [];
        var inactive = ForDisplay(original, "both").CompProviderReviews!.Where(p => p.Status != "notAnalyzed" &&
            current.All(c => c.Provider != p.Provider));
        return refreshed with { CompProviderReviews = [.. current, .. inactive] };
    }

    internal static TftAugmentReview ForDisplay(TftAugmentReview review, string? setting)
    {
        var legacy = review.CompCatalogProvider ?? (review.DetectedComp?.Source is Academy or Choko ? review.DetectedComp.Source : null);
        var providers = review.CompProviderReviews ?? (legacy is null ? [] : [new TftCompProviderReview(legacy,
            review.CompCatalogStatus ?? "cached", review.DetectedComp?.Source == legacy ? review.DetectedComp : null)]);
        return review with
        {
            DetectedComp = TftChokoGuideUrl.Repair(review.DetectedComp),
            CompProviderReviews = SelectedProviders(setting).Select(source =>
            {
                var result = providers.FirstOrDefault(r => r.Provider == source);
                return result is null ? new TftCompProviderReview(source, "notAnalyzed") : result with { Match = TftChokoGuideUrl.Repair(result.Match) };
            }).ToArray()
        };
    }

    internal static async Task<TftCompCatalogResult> LoadAsync(
        string root, string? selected, Func<string, CancellationToken, Task<TftCompCatalogEntry[]>> fetch, CancellationToken ct)
    {
        var provider = Select(selected);
        var path = Path.Combine(root, $"comps-s{Set}-{provider}-v2.json");
        TftCompCatalogEntry[] stale = [];
        foreach (var file in new[] { path, Path.Combine(root, "comps-v1.json") })
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(file)) continue;
            try
            {
                var entries = Valid(JsonSerializer.Deserialize<TftCompCatalogEntry[]>(await File.ReadAllTextAsync(file, ct),
                    OwlJsonOptions.Default), provider);
                if (entries.Length == 0) continue;
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(file);
                if (age >= TimeSpan.Zero && age < TimeSpan.FromHours(24)) return new(provider, "cached", entries);
                stale = entries;
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }

        try
        {
            var fresh = Valid(await fetch(provider, ct), provider);
            ct.ThrowIfCancellationRequested();
            if (fresh.Length > 0)
            {
                // Only replace the selected provider's cache, atomically, after validating usable boards.
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(root);
                    await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(fresh, OwlJsonOptions.Default), ct);
                    File.Move(temp, path, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                finally
                {
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                return new(provider, "live", fresh);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidOperationException or FormatException)
        {
            System.Diagnostics.Debug.WriteLine($"TFT comp source {provider}: {ex.Message}");
        }
        ct.ThrowIfCancellationRequested();
        return new(provider, stale.Length > 0 ? "stale" : "unavailable", stale);
    }

    private static TftCompCatalogEntry[] Valid(TftCompCatalogEntry[]? entries, string provider) =>
        (entries ?? []).Where(e => e is not null && e.Source == provider && e.SetNumber == Set &&
            !string.IsNullOrWhiteSpace(e.Id) && !string.IsNullOrWhiteSpace(e.Name) && e.CoreUnits is not null &&
            e.BoardTraitMaps is { Count: > 0 } && e.BoardUnits?.Count == e.BoardTraitMaps.Count &&
            e.BoardTraitMaps.All(b => b is { Count: > 0 } && b.All(t => !string.IsNullOrWhiteSpace(t.Key) && t.Value > 0)) &&
            e.BoardUnits.All(b => b is { Count: > 0 } && b.All(u => !string.IsNullOrWhiteSpace(u))))
        .Select(e => e.Source == Choko ? e with { Url = TftChokoGuideUrl.Build(e.Id, e.SetNumber) } : e).ToArray();

    // Pages can ship non-public drafts alongside published guides. Never import those, titles alone,
    // early-game boards or unresolved partial boards as if they were full public compositions.
    internal static TftCompCatalogEntry[] ParseAcademy(string json, IReadOnlyList<TftChampionInfo> champions)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("guides", out var guides) ||
            guides.ValueKind != JsonValueKind.Array) return [];
        var byId = champions.Where(c => c.Traits is { Count: > 0 })
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var result = new List<TftCompCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in guides.EnumerateArray())
        {
            if (g.ValueKind != JsonValueKind.Object || !g.TryGetProperty("isPublic", out var pub) || pub.ValueKind != JsonValueKind.True ||
                !g.TryGetProperty("set", out var set) || set.ValueKind != JsonValueKind.Number || !set.TryGetInt32(out var n) || n != Set ||
                !g.TryGetProperty("finalComp", out var board) || board.ValueKind != JsonValueKind.Array) continue;
            var title = Str(g, "title");
            var slug = Str(g, "compSlug");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrEmpty(slug) || !Regex.IsMatch(slug, @"\Aset-19-[a-z0-9-]{1,160}\z")) continue;
            var units = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var emblems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resolved = true;
            foreach (var unit in board.EnumerateArray())
            {
                var id = Str(unit, "apiName");
                if (string.IsNullOrEmpty(id)) { resolved = false; break; }
                // First use the exact Riot ID. Choko-only champion metadata uses Choko_<set-key>.
                if (!byId.TryGetValue(id, out var champ) &&
                    !byId.TryGetValue("Choko_" + ChokoUnitKey(id), out champ)) { resolved = false; break; }
                if (!units.Add(champ.Id)) continue;
                foreach (var key in champ.Traits!.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase))
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                if (unit.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String) continue;
                        var m = Regex.Match(item.GetString()!, @"\ADA_(\w+)19_Emblem\z", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        var trait = m.Groups[1].Value;
                        counts[trait] = counts.GetValueOrDefault(trait) + 1;
                        emblems.Add(trait);
                    }
            }
            if (!resolved || units.Count == 0 || counts.Count == 0 || !seen.Add(slug)) continue;
            var main = g.TryGetProperty("mainChampion", out var mc) ? Str(mc, "apiName") : null;
            var core = main is not null && byId.TryGetValue(main, out var coreChamp) ? coreChamp.Id : "Choko_" + ChokoUnitKey(main ?? "");
            result.Add(new(slug, title, Str(g, "tier"), Set, units.Contains(core) ? [core] : [],
                [counts], [units.ToArray()], emblems.Count > 0, emblems.Count == 1 ? emblems.First() : null, Academy,
                "https://tftacademy.com/tierlist/comps/" + slug));
        }
        return result.ToArray();
    }

    private static string ChokoUnitKey(string id) => id switch
    {
        "DA_19_Ahri" => "Ahri",
        "DA_Seraphine19_Indie" => "Seraphine",
        _ => Regex.Match(id, @"\ADA_([A-Za-z_]+)19\z").Groups[1].Value.Replace("_", "")
    };
    private static string? Str(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
}
