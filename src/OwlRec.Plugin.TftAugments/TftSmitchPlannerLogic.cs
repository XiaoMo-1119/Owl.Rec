using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OwlRec.Plugin.TftAugments;

internal enum TftPlanImportError { None, Invalid, WrongSet, UnknownUnit, AmbiguousUnit }
internal sealed record TftPlanUnit(string Key, string English, string Chinese, int Cost, int Slots, bool Locked, int[] Traits);
internal sealed record TftPlanTrait(string English, string Chinese, int MinUnits)
{
    // Presentation uses the bundled catalog key to resolve the exact official icon.
    internal string Key { get; init; } = "";
}
internal sealed record TftPlanTraitChange(TftPlanTrait Trait, int? BeforeCount, int AfterCount, bool SharedBySwaps)
{
    internal bool ActiveOnBoth => BeforeCount >= Trait.MinUnits && AfterCount >= Trait.MinUnits;
    internal bool Lost => BeforeCount >= Trait.MinUnits && AfterCount < Trait.MinUnits;
    internal bool NewlyActive => BeforeCount < Trait.MinUnits && AfterCount >= Trait.MinUnits;
}
internal sealed record TftPlanOption(TftPlanUnit[] Units, TftPlanUnit[] Added, TftPlanUnit[] Removed, TftPlanTrait[] Traits)
{
    internal TftPlanTraitChange[] TraitChanges { get; init; } = [];
    internal int ChangeCount => Math.Max(Added.Length, Removed.Length);
}
internal enum TftPlanOutcome { AlreadyQualifies, Solved, NoSolution, Incomplete, Unsupported }
internal sealed record TftPlanSearch(TftPlanOption[] Options, bool BudgetReached, bool RemovedTarget)
{
    internal bool Unsupported { get; init; }
    internal TftPlanOption[] VerifiedSlotAlternatives { get; init; } = [];
    internal TftPlanOption[] DisplayOptions => VerifiedSlotAlternatives.Length == 0 ? Options : [..Options, ..VerifiedSlotAlternatives];
    internal TftPlanOutcome Outcome => Unsupported ? TftPlanOutcome.Unsupported :
        BudgetReached ? TftPlanOutcome.Incomplete :
        Options.Length == 0 ? TftPlanOutcome.NoSolution :
        Options[0] is { Added.Length: 0, Removed.Length: 0 } ? TftPlanOutcome.AlreadyQualifies : TftPlanOutcome.Solved;
}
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
            traits.Add(new(Required(t, "en"), Required(t, "zh"), min) { Key = key });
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
        var providerDeclaresAlternateIds = false;
        foreach (var row in root.GetProperty("codeTable19").GetProperty("codes").EnumerateObject())
        {
            if (!int.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code is <= 0 or > 4095) continue;
            if (code is 0x44a or 0x44b) providerDeclaresAlternateIds = true;
            var ids = row.Value.EnumerateArray().Select(x => x.GetString() ?? "").Distinct().ToArray();
            if (ids.Length == 0 || ids.Any(id => !units.ContainsKey(id))) continue;
            codes.Add(code, ids.Select(id => units[id]).ToArray());
        }
        if (!providerDeclaresAlternateIds) CorrectKnownSet19LaunchCodeTable(codes);
        if (traits.Count < 9 || units.Count == 0 || codes.Count == 0) throw new InvalidDataException("Incomplete team code catalog");
        // Only offer verified pieces that can be encoded, and never offer another locked piece as a new buy.
        return new(codes.Values.SelectMany(x => x).DistinctBy(x => x.Key).ToArray(), traits.ToArray(), codes);
    }

    private static void CorrectKnownSet19LaunchCodeTable(Dictionary<int, TftPlanUnit[]> codes)
    {
        // Choko's 19.1 catalog currently aliases all three units under 449 and omits 44a/44b.
        // The live export table at https://tftez.gg/api/static (Set19, 2026-12-07) distinguishes
        // Riot identities DA_Graves19=449, DA_Nasus19=44a, DA_Mordekaiser19=44b.
        // Match only that documented stale shape. Never override existing or differently ambiguous IDs.
        const int gravesCode = 0x449, nasusCode = 0x44a, mordekaiserCode = 0x44b;
        if (!codes.TryGetValue(gravesCode, out var collision) || collision.Length != 3 ||
            codes.ContainsKey(nasusCode) || codes.ContainsKey(mordekaiserCode)) return;
        var graves = Array.Find(collision, unit => unit is { Key: "Graves", English: "Graves" });
        var nasus = Array.Find(collision, unit => unit is { Key: "Nasus", English: "Nasus" });
        var mordekaiser = Array.Find(collision, unit => unit is { Key: "Mordekaiser", English: "Mordekaiser" });
        if (graves is null || nasus is null || mordekaiser is null) return;
        codes[gravesCode] = [graves];
        codes.Add(nasusCode, [nasus]);
        codes.Add(mordekaiserCode, [mordekaiser]);
    }

    private static string Required(JsonElement obj, string key) =>
        obj.GetProperty(key).GetString() is { Length: > 0 and <= 100 } s ? s : throw new InvalidDataException("Invalid game data");
}

internal static partial class TftSmitchPlannerLogic
{
    internal const int RequiredTraits = 9, Level = 9, MaxChanges = 4;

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
        int? budget = null, int required = RequiredTraits, int level = Level, int maxChanges = MaxChanges) =>
        TftSmitchPlannerExactSearch.Run(catalog, imported, ct, budget, required, level, maxChanges);
}
