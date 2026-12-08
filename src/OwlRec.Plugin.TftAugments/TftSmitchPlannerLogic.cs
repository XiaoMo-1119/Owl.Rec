using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OwlRec.Plugin.TftAugments;

internal enum TftPlanImportError { None, Invalid, WrongSet, UnknownUnit, AmbiguousUnit }
internal sealed record TftPlanUnit(string Key, string English, string Chinese, int Cost, int Slots, bool Locked, int[] Traits);
internal sealed record TftPlanTrait(string English, string Chinese, int MinUnits);
internal sealed record TftPlanOption(TftPlanUnit[] Units, TftPlanUnit[] Added, TftPlanUnit[] Removed, TftPlanTrait[] Traits);
internal sealed record TftPlanSearch(TftPlanOption[] Options, bool BudgetReached, bool RemovedTarget);
internal sealed record TftPlanCatalog(TftPlanUnit[] Units, TftPlanTrait[] Traits, Dictionary<int, TftPlanUnit[]> Codes)
{
    internal static TftPlanCatalog Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var patch = root.GetProperty("patch");
        // The unlock rule has been verified for the live 19.1 release, not future balance changes.
        if (patch.GetProperty("set").GetInt32() != 19 ||
            patch.GetProperty("patch").GetString() != "19.1" ||
            root.GetProperty("codeTable19").GetProperty("set").GetString() != "TFTSet19")
            throw new InvalidDataException("Unsupported planning catalog");
        var data = root.GetProperty("gamedata");
        var keys = new Dictionary<string, int>(StringComparer.Ordinal);
        var traits = new List<TftPlanTrait>();
        foreach (var t in data.GetProperty("traits").EnumerateArray())
        {
            var key = Required(t, "key");
            // K/DA gets one guaranteed star per distinct unit. Random collabs and instrument choices cannot be guaranteed.
            if (t.GetProperty("kind").GetString() is not ("class" or "origin") ||
                key is "Collab" or "MysticalInstrument") continue;
            var min = t.GetProperty("breakpoints").EnumerateArray().Select(n => n.GetInt32()).FirstOrDefault();
            if (min <= 0 || min > 9) continue;
            keys.Add(key, traits.Count);
            traits.Add(new(Required(t, "en"), Required(t, "zh"), min));
        }
        var units = new Dictionary<string, TftPlanUnit>(StringComparer.Ordinal);
        foreach (var c in data.GetProperty("champions").EnumerateArray())
        {
            var key = Required(c, "key");
            var traitIds = c.GetProperty("traits").EnumerateArray()
                .Select(t => keys.GetValueOrDefault(t.GetString() ?? "", -1)).Where(i => i >= 0).Distinct().ToArray();
            var locked = c.TryGetProperty("lock", out var l) && (l.ValueKind == JsonValueKind.True ||
                l.ValueKind == JsonValueKind.Number && l.GetInt32() != 0);
            units.Add(key, new(key, Required(c, "en"), Required(c, "zh"), c.GetProperty("cost").GetInt32(),
                c.GetProperty("slots").GetInt32(), locked, traitIds));
        }
        var codes = new Dictionary<int, TftPlanUnit[]>();
        foreach (var row in root.GetProperty("codeTable19").GetProperty("codes").EnumerateObject())
        {
            if (!int.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is <= 0 or > 4095) continue;
            var ids = row.Value.EnumerateArray().Select(x => x.GetString() ?? "").Distinct().ToArray();
            if (ids.Length == 0 || ids.Any(id => !units.ContainsKey(id))) continue;
            codes.Add(code, ids.Select(id => units[id]).ToArray());
        }
        if (traits.Count < 9 || units.Count == 0 || codes.Count == 0) throw new InvalidDataException("Incomplete team code catalog");
        // Only offer verified pieces that can be encoded, and never offer another locked piece as a new buy.
        return new(codes.Values.SelectMany(x => x).DistinctBy(x => x.Key).ToArray(), traits.ToArray(), codes);
    }

    private static string Required(JsonElement obj, string key) =>
        obj.GetProperty(key).GetString() is { Length: > 0 and <= 100 } s ? s : throw new InvalidDataException("Invalid game data");
}

internal static partial class TftSmitchPlannerLogic
{
    internal const int RequiredTraits = 9, Level = 9, MaxChanges = 3;

    // 02 + ten 3-hex codes + explicit set. No extraction from unrelated notes or URLs.
    [GeneratedRegex(@"\A02[0-9a-fA-F]{30}TFTSet[0-9]{1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TeamCode();

    internal static (TftPlanImportError Error, int[] Codes) Decode(string? value)
    {
        if (value is null || value.Length > 128) return (TftPlanImportError.Invalid, []);
        var text = value.Trim();
        if (!TeamCode().IsMatch(text)) return (TftPlanImportError.Invalid, []);
        if (!text.EndsWith("TFTSet19", StringComparison.Ordinal)) return (TftPlanImportError.WrongSet, []);
        var ids = new List<int>(10);
        for (var offset = 2; offset < 32; offset += 3)
        {
            var code = int.Parse(text.AsSpan(offset, 3), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            if (code != 0) ids.Add(code);
        }
        return ids.Count == 0 ? (TftPlanImportError.Invalid, []) : (TftPlanImportError.None, ids.ToArray());
    }

    internal static (TftPlanImportError Error, TftPlanUnit[] Units) Import(string? value, TftPlanCatalog catalog)
    {
        var decoded = Decode(value);
        return decoded.Error == TftPlanImportError.None ? Resolve(decoded.Codes, catalog) : (decoded.Error, []);
    }

    internal static (TftPlanImportError Error, TftPlanUnit[] Units) Resolve(int[] ids, TftPlanCatalog catalog)
    {
        var found = new List<TftPlanUnit>(10);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in ids)
        {
            if (!catalog.Codes.TryGetValue(code, out var units)) return (TftPlanImportError.UnknownUnit, []);
            if (units.Length != 1) return (TftPlanImportError.AmbiguousUnit, []);
            if (keys.Add(units[0].Key)) found.Add(units[0]);
        }
        return found.Count == 0 ? (TftPlanImportError.Invalid, []) : (TftPlanImportError.None, found.ToArray());
    }

    internal static TftPlanSearch Find(TftPlanCatalog catalog, IReadOnlyList<TftPlanUnit> imported, CancellationToken ct,
        int budget = 400_000, int required = RequiredTraits, int level = Level, int maxChanges = MaxChanges)
    {
        ct.ThrowIfCancellationRequested();
        // A solver cannot assume the unit it is trying to unlock is already fieldable.
        var original = imported.Where(u => u.Key != "Smeech").ToArray();
        var originalKeys = original.Select(u => u.Key).ToHashSet(StringComparer.Ordinal);
        var options = new List<TftPlanOption>(3);
        var seenSolutions = new HashSet<string>(StringComparer.Ordinal);
        var stock = catalog.Units.Where(u => !u.Locked && u.Key is not ("Smeech" or "Sona") && !originalKeys.Contains(u.Key) &&
            u.Cost is >= 1 and <= 7 && u.Slots is >= 1 and <= 2 && u.Traits.Length > 0)
            .OrderBy(u => u.Cost).ThenBy(u => u.Key, StringComparer.Ordinal).ToArray();
        var counts = new int[catalog.Traits.Length];
        var removals = new List<TftPlanUnit>(3);
        var additions = new List<TftPlanUnit>(3);
        var slots = 0;
        foreach (var unit in original) Apply(unit, 1);
        var limited = false;
        for (var changes = 0; changes <= maxChanges && options.Count == 0 && !limited; changes++)
        {
            // One exchange = 1 change; a pure addition/removal also counts as 1 change.
            for (var remove = 0; remove <= changes && !limited; remove++)
                for (var add = 0; add <= changes && !limited; add++)
                    if (Math.Max(remove, add) == changes && remove <= original.Length)
                        PickRemoval(0, remove, add);
        }
        return new(options.ToArray(), limited, original.Length != imported.Count);

        bool Continue()
        {
            if (budget-- <= 0) { limited = true; return false; }
            if ((budget & 511) == 0) ct.ThrowIfCancellationRequested();
            return true;
        }
        void PickRemoval(int start, int left, int additionsLeft)
        {
            if (!Continue()) return;
            if (left == 0) { PickAddition(0, additionsLeft); return; }
            for (var i = start; i <= original.Length - left && !limited; i++)
            {
                var u = original[i];
                removals.Add(u); Apply(u, -1);
                PickRemoval(i + 1, left - 1, additionsLeft);
                Apply(u, 1); removals.RemoveAt(removals.Count - 1);
            }
        }
        void PickAddition(int start, int left)
        {
            if (slots + left > level || !Continue()) return;
            if (left == 0)
            {
                var activeCount = 0;
                for (var i = 0; i < counts.Length; i++)
                    if (counts[i] >= catalog.Traits[i].MinUnits) activeCount++;
                if (activeCount < required) return;
                var active = catalog.Traits.Where((trait, i) => counts[i] >= trait.MinUnits).ToArray();
                var team = original.Except(removals).Concat(additions).ToArray();
                // The two skins represent the same champion choice; do not suggest an unverifiable dual-Akali board.
                if (team.Any(u => u.Key == "Sona") || team.Count(u => u.Key is "AkaliKDA" or "AkaliTrueDamage") > 1) return;
                var key = string.Join(',', team.Select(u => u.Key).Order(StringComparer.Ordinal));
                if (!seenSolutions.Add(key)) return;
                options.Add(new(team, additions.ToArray(), removals.ToArray(), active.ToArray()));
                options.Sort((a, b) =>
                {
                    var price = a.Added.Sum(u => u.Cost).CompareTo(b.Added.Sum(u => u.Cost));
                    if (price != 0) return price;
                    var moreTraits = b.Traits.Length.CompareTo(a.Traits.Length);
                    return moreTraits != 0 ? moreTraits :
                        string.CompareOrdinal(string.Join(',', a.Units.Select(u => u.Key)), string.Join(',', b.Units.Select(u => u.Key)));
                });
                if (options.Count > 3) options.RemoveAt(3);
                return;
            }
            for (var i = start; i <= stock.Length - left && !limited; i++)
            {
                var u = stock[i];
                if (slots + u.Slots > level) continue;
                additions.Add(u); Apply(u, 1);
                PickAddition(i + 1, left - 1);
                Apply(u, -1); additions.RemoveAt(additions.Count - 1);
            }
        }
        void Apply(TftPlanUnit u, int delta)
        {
            // Balance slots separately from traits; even an omitted conditional trait still occupies the board.
            slots += u.Slots * delta;
            foreach (var i in u.Traits) counts[i] += delta;
        }
    }
}
