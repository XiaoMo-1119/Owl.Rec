using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static partial class TftFinalBoardTraits
{
    internal const string Source = "final_board";
    private const string Kda = "DA_KDA19";

    // Never use a display name or a cross-set fuzzy match for a deployed unit.
    [GeneratedRegex(@"\ADA_(?:19_[A-Z][A-Z0-9_]*|[A-Z][A-Z_]*19(?:_[A-Z][A-Z0-9_]*)?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Set19Id();

    internal static TftFinalTrait[]? Resolve(TftFinalBoard? board, IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits, double offset, bool previewWithSona = false)
    {
        // Local PC settlements do not always write a patch. An explicit newer patch
        // must not inherit the 19.1 rules; patchless archives are labelled board-derived.
        if (board?.Units is not { Count: > 0 and <= 40 } || TftCompBoardEvidence.SetNumber(board) != 19 ||
            board.GamePatch is not (null or "19.1" or "16.24") || !double.IsFinite(offset) || offset <= 0)
            return null;

        var compare = StringComparer.OrdinalIgnoreCase;
        var catalog = traits.Where(t => Set19Id().IsMatch(t.ApiName)).ToLookup(t => t.ApiName, compare);
        var aliases = new Dictionary<string, string?>(compare);
        var itemKeys = new Dictionary<string, string?>(compare);
        foreach (var t in catalog.SelectMany(g => g))
        {
            Add(aliases, t.ApiName, t.ApiName);
            Add(aliases, t.Name, t.ApiName);
            foreach (var alias in PluginTraitEvidence.Aliases(t) ?? []) Add(aliases, alias, t.ApiName);
            // Match Riot item API keys, not translated names (e.g. Virtuosos -> Classical).
            Add(itemKeys, t.ApiName + "_Emblem", t.ApiName);
        }

        var byId = champions.Where(c => Set19Id().IsMatch(c.Id)).ToLookup(c => ChampionKey(c.Id), compare);
        var members = new Dictionary<string, Dictionary<string, int>>(compare);
        var hasSona = board.Units.Any(u => compare.Equals(ChampionKey(u.ChampionId), "Sona19"));
        if (previewWithSona && !hasSona) return null;
        // Set 19.1 Producer selects a band, not a class. Only these explicit
        // class and innate Sona traits are guaranteed to keep their exact counts.
        var sonaSafe = new HashSet<string>([
            "DA_Arcanist19", "DA_Bodyguard19", "DA_Choreographer19", "DA_Encore19",
            "DA_Frontman19", "DA_Hitmaker19", "DA_Juggernaut19", "DA_Manager19",
            "DA_Prodigy19", "DA_Renegade19", "DA_Mosher19", "DA_Swiftstriker19",
            "DA_Trickshot19", "DA_Sona19_UniqueTrait", "DA_Collab19"
        ], compare);
        // A four-champion milestone is irreversible. Fewer than four still on
        // the board is not evidence that earlier three-stars were never sold.
        var superstarProven = board.Units.Where(u => u.Stars is >= 3 and <= 9 && Set19Id().IsMatch(u.ChampionId) &&
                !IsSeraphine(ChampionKey(u.ChampionId)))
            .Select(u => ChampionKey(u.ChampionId)).Distinct(compare).Take(4).Count() == 4;
        foreach (var unit in board.Units)
        {
            if (!Set19Id().IsMatch(unit.ChampionId) || unit.ItemIds is null || unit.Stars is < 1 or > 9) return null;
            var key = ChampionKey(unit.ChampionId);
            // Sona's selection changes another trait's count; unlike Seraphine's
            // isolated progression, it cannot safely be omitted from the math.
            if ((!previewWithSona && compare.Equals(key, "Sona19")) ||
                (compare.Equals(key, "Rakan19") && unit.ItemIds.Any(i => i.Contains("Emblem", StringComparison.OrdinalIgnoreCase))))
                return null;
            HashSet<string>? inherent = null;
            if (IsSeraphine(key))
            {
                inherent = new(compare);
                var form = superstarProven || compare.Equals(key, "Seraphine19_Superstar")
                    ? "DA_Seraphine19_SuperstarTrait"
                    : compare.Equals(key, "Seraphine19_RisingStar") ? "DA_Seraphine19_RisingStarTrait" : null;
                // With only the base ID and fewer than four known three-stars,
                // omit this one unresolved trait. Other traits still have exact
                // roster counts, and her equipment is handled below as usual.
                if (form is not null && catalog[form].Any(t => t.Breakpoints is { Count: > 0 })) inherent.Add(form);
            }
            foreach (var candidate in IsSeraphine(key)
                ? Enumerable.Empty<TftChampionInfo>()
                : byId[key].Where(c => c.Traits is { Count: > 0 }))
            {
                var list = new HashSet<string>(compare);
                foreach (var raw in candidate.Traits!)
                {
                    if (aliases.GetValueOrDefault(TftAugmentText.Normalize(raw)) is not { } id) return null;
                    list.Add(id);
                }
                if (inherent is not null && !inherent.SetEquals(list)) return null;
                inherent = list;
            }
            if (inherent is null) return null;

            foreach (var item in unit.ItemIds)
            {
                if (!item.Contains("Emblem", StringComparison.OrdinalIgnoreCase)) continue;
                var traitId = TftCompBoardEvidence.ReadSet19EmblemAlias(item, 19, board.GamePatch)
                    ?? itemKeys.GetValueOrDefault(TftAugmentText.Normalize(item));
                if (traitId is null || !catalog[traitId].Any()) return null;
                inherent.Add(traitId); // Multiple copies on the same champion are not extra unique members.
            }

            foreach (var traitId in inherent)
            {
                if (!members.TryGetValue(traitId, out var roster)) members[traitId] = roster = new(compare);
                roster[key] = Math.Max(roster.GetValueOrDefault(key), unit.Stars);
            }
        }

        var result = new List<TftFinalTrait>();
        foreach (var (id, roster) in members)
        {
            if (hasSona && !sonaSafe.Contains(id)) continue;
            var rows = catalog[id].Where(t => t.Breakpoints is { Count: > 0 }).ToArray();
            if (rows.Length == 0) return null; // No guessed thresholds for unknown/special traits.
            var trait = rows[0]; // Host supplies the preferred locale first.
            var tiers = trait.Breakpoints!.OrderBy(b => b.MinUnits).ToArray();
            if (tiers.Any(b => b.MinUnits <= 0) || rows.Any(t => !t.Breakpoints!.OrderBy(b => b.MinUnits).SequenceEqual(tiers)))
                return null;
            // K/DA thresholds use total stars of the distinct fielded members,
            // including champions who gained membership via an equipped emblem.
            var isKda = compare.Equals(id, Kda);
            var count = isKda ? roster.Values.Sum() : roster.Count;
            // These high breakpoints additionally depend on quest completion,
            // which the roster does not prove. Use the sidebar for those boards.
            if (isKda ? count >= 21 : count > 15 || (compare.Equals(id, "DA_IonicSpark19") && count >= 10))
                return null;
            var (style, next) = PluginTraitEvidence.Breakpoint(trait, count);
            // The 19.1 HUD shows the 7-star song tier as silver (same badge as
            // three Renegades). Generated catalog styles rank it gold because
            // it is the third numerical breakpoint. The count and next song are unchanged.
            if (isKda && count is >= 7 and < 10 && next == 10 &&
                tiers.Any(t => t.MinUnits == 7))
                style = 2;
            if (style > 0)
                result.Add(new(id, trait.Name, count, style, next, Math.Round(offset, 1), Source, trait.IconFile)
                { Breakpoints = tiers.Select(t => t.MinUnits).ToArray() });
        }
        return result.OrderByDescending(t => t.ActiveStyle).ThenByDescending(t => t.Count)
            .ThenBy(t => t.ApiName, compare).ToArray();

        static void Add(Dictionary<string, string?> map, string alias, string id)
        {
            var normalized = TftAugmentText.Normalize(alias);
            if (normalized.Length > 0 && !map.TryAdd(normalized, id) &&
                !string.Equals(map[normalized], id, StringComparison.OrdinalIgnoreCase))
                map[normalized] = null;
        }
    }

    private static bool IsSeraphine(string key) =>
        key.Equals("Seraphine19", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("Seraphine19_", StringComparison.OrdinalIgnoreCase);

    private static string ChampionKey(string id) => id.StartsWith("DA_19_", StringComparison.OrdinalIgnoreCase)
        ? id[6..] + "19" : id[3..];
}
