using System.Globalization;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static partial class TftCompBoardEvidence
{
    [GeneratedRegex(@"\A(?:DA_|TFT)([0-9]{1,2})_([A-Z][A-Z0-9_]*)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixSetId();
    [GeneratedRegex(@"\ADA_([A-Z][A-Z_]*?)([0-9]{1,2})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuffixSetId();
    [GeneratedRegex(@"\A(?:DA_([A-Z_]+?)[0-9]{1,2}|TFT[0-9]+_Item_([A-Z_]+?))_?Emblem\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmblemId();

    internal static int? SetNumber(TftFinalBoard board)
    {
        if (board.SetNumber is > 0) return board.SetNumber;
        var sets = board.Units.Select(u =>
        {
            var prefix = PrefixSetId().Match(u.ChampionId);
            var suffix = SuffixSetId().Match(u.ChampionId);
            var raw = prefix.Success ? prefix.Groups[1].Value : suffix.Success ? suffix.Groups[2].Value : "";
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var set) ? set : 0;
        }).Where(s => s > 0).Distinct().ToArray();
        return sets.Length switch { 0 => null, 1 => sets[0], _ => -1 };
    }

    internal static Dictionary<string, string> BuildAliases(IReadOnlyList<TftChampionInfo> champions)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var champ in champions)
        {
            var key = CanonicalId(champ.Id);
            if (key.Length == 0) continue;
            Add(champ.Id, key);
            Add(champ.Name, key);
        }
        return aliases;

        void Add(string value, string key)
        {
            var alias = TftAugmentText.Normalize(value);
            if (alias.Length == 0) return;
            if (!aliases.TryAdd(alias, key) && aliases[alias] != key) aliases[alias] = "";
        }
    }

    internal static HashSet<string> UnitSet(IEnumerable<string> names, Dictionary<string, string> aliases) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => aliases.TryGetValue(TftAugmentText.Normalize(n), out var a)
            ? a : CanonicalId(n)).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Riot's exact Set 19.1 equipment ID for the Prodigy Emblem does not
    // include the trait name. Do not infer an alias for other sets or patches.
    internal static string? ReadSet19EmblemAlias(string itemId, int? set, string? patch) =>
        set == 19 && patch is (null or "19.1" or "16.24") &&
        itemId.Equals("TFT_Emblem_CHANGEME", StringComparison.OrdinalIgnoreCase) ? "DA_Prodigy19" : null;

    internal static string? ReadEmblemTrait(string itemId, int? set, string? patch)
    {
        if (ReadSet19EmblemAlias(itemId, set, patch) is { } alias) return alias;
        var match = EmblemId().Match(itemId);
        return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value) : null;
    }

    private static string CanonicalId(string id)
    {
        var prefix = PrefixSetId().Match(id);
        if (prefix.Success) return TftAugmentText.Normalize(prefix.Groups[2].Value);
        var suffix = SuffixSetId().Match(id);
        if (suffix.Success) return TftAugmentText.Normalize(suffix.Groups[1].Value);
        if (id.Equals("DA_Seraphine19_Indie", StringComparison.OrdinalIgnoreCase)) return "seraphine";
        if (id.StartsWith("Choko_", StringComparison.OrdinalIgnoreCase)) return TftAugmentText.Normalize(id[6..]);
        return TftAugmentText.Normalize(id);
    }
}
