using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace OwlRec.Core.Games;

internal sealed class DarktideLocalCharacter
{
    internal enum ObservationKind
    {
        None,
        Selection,
        ModSwitch,
        LocalAbility,
        StorefrontMapping,
        EorCharacterId
    }

    private const int MaximumSettingsBytes = 4 * 1024 * 1024;
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Selection = new(
        @"\[StateMainMenu\]\s+(?:Starting|Rejoining) the game with selected character (?<id>[a-f0-9-]{36})\b",
        MatchOptions);
    // Trust the mod's confirmed local switch, not a chat message or a pending request.
    private static readonly Regex ConfirmedModSwitch = new(
        @"^(?:\d{2}:\d{2}:\d{2}\.\d{3}\s+)?\[Lua\]\s+\[MOD\]\[InstantCharacterChange\]\[ECHO\]\s+\[InstantCharacterChange\]\s+Switch applied \u2014 now playing as .+ \((?<role>[a-z][a-z _-]{0,40}), lv \d+\)\s*$",
        MatchOptions);
    // Vanilla Darktide logs local predicted ability equips via PlayerUnitAbilityExtension (never teammates).
    private static readonly Regex LocalAbilityEquip = new(
        @"^(?:\d{2}:\d{2}:\d{2}\.\d{3}\s+)?\[Lua\]\s+INFO\s+\[PlayerUnitAbilityExtension\]\s+Equipping ability ""(?<ability>[a-z0-9_]+)"" of type ""(?:combat_ability|grenade_ability)""",
        MatchOptions);
    // Vanilla Darktide store requests pair each local characterId GUID with its canonical archetype suffix.
    private static readonly Regex StorefrontCharacterArchetype = new(
        @"^(?:\d{2}:\d{2}:\d{2}\.\d{3}\s+)?\[Lua\]\s+INFO\s+\[BackendManager\]\s+title_request:\s+GET\s+/store/storefront/(?:credits|marks|contracts|mastery)_store_(?<role>[a-z_]+)\?[^\s]*\bcharacterId=(?<id>[a-f0-9-]{36})\b",
        MatchOptions);
    private static readonly Regex EorCharacterId = new(
        @"""event_name""\s*:\s*""char_eor_complete"".*?""character_id""\s*:\s*""(?<id>[a-f0-9-]{36})""",
        MatchOptions);
    private static readonly Regex FlatRecord = new(@"\{(?<fields>[^{}]{1,2048})\}", MatchOptions);
    private static readonly Regex CharacterId = new(@"\bcharacter_id\s*=\s*""(?<id>[a-f0-9-]{36})""", MatchOptions);
    private static readonly Regex Archetype = new(@"\barchetype\s*=\s*""(?<role>[a-z][a-z _-]{0,40})""", MatchOptions);

    internal sealed record CharacterSelection(string? Id, string? Archetype = null);
    private readonly ConcurrentDictionary<string, string> _learnedArchetypes = new(StringComparer.OrdinalIgnoreCase);
    private volatile CharacterSelection _current = new(null);
    public string? SelectedId => _current.Id;
    public CharacterSelection Current => _current;

    public ObservationKind ObserveLogLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return ObservationKind.None;

        var selection = Selection.Match(line);
        if (selection.Success)
        {
            _current = new(Guid.TryParseExact(selection.Groups["id"].Value, "D", out var id) ? id.ToString("D") : null);
            return ObservationKind.Selection;
        }

        var modSwitch = ConfirmedModSwitch.Match(line);
        if (modSwitch.Success)
        {
            _current = new(null, NormalizeArchetype(modSwitch.Groups["role"].Value));
            return ObservationKind.ModSwitch;
        }

        var storefront = StorefrontCharacterArchetype.Match(line);
        if (storefront.Success &&
            Guid.TryParseExact(storefront.Groups["id"].Value, "D", out var storeId) &&
            NormalizeArchetype(storefront.Groups["role"].Value) is { } storeRole)
        {
            _learnedArchetypes[storeId.ToString("D")] = storeRole;
            return ObservationKind.StorefrontMapping;
        }

        var ability = LocalAbilityEquip.Match(line);
        if (ability.Success &&
            InferArchetypeFromAbility(ability.Groups["ability"].Value) is { } abilityRole)
        {
            var current = _current;
            _current = current with { Archetype = abilityRole };
            if (current.Id is { } id)
            {
                _learnedArchetypes[id] = abilityRole;
            }
            return ObservationKind.LocalAbility;
        }

        var eor = EorCharacterId.Match(line);
        if (eor.Success && Guid.TryParseExact(eor.Groups["id"].Value, "D", out var eorId))
        {
            var normalizedId = eorId.ToString("D");
            if (_current.Id is null)
            {
                _learnedArchetypes.TryGetValue(normalizedId, out var learnedRole);
                _current = new(normalizedId, _current.Archetype ?? learnedRole);
            }
            return ObservationKind.EorCharacterId;
        }

        return ObservationKind.None;
    }

    public void Reset()
    {
        _current = new(null);
        _learnedArchetypes.Clear();
    }

    public string? ResolveArchetype(string settingsPath, CharacterSelection? selection)
    {
        if (selection?.Archetype is { } direct)
        {
            return direct;
        }

        if (selection?.Id is { } id)
        {
            if (_learnedArchetypes.TryGetValue(id, out var learned))
            {
                return learned;
            }

            return ReadArchetype(settingsPath, id);
        }

        return null;
    }

    internal static string? InferArchetypeFromAbility(string abilityName)
    {
        if (string.IsNullOrWhiteSpace(abilityName)) return null;
        var trimmed = abilityName.Trim().ToLowerInvariant();
        var underscore = trimmed.IndexOf('_');
        if (underscore > 0)
        {
            var prefix = trimmed[..underscore];
            if (NormalizeArchetype(prefix) is { } byPrefix)
            {
                return byPrefix;
            }
        }

        return trimmed switch
        {
            "frag_grenade" or "krak_grenade" or "smoke_grenade" => "veteran",
            "shock_grenade" or "fire_grenade" or "throwing_knives" or "bolster_toughness" => "zealot",
            "smite" or "chain_lightning" or "brain_burst" or "assail" => "psyker",
            _ => null
        };
    }

    public static string? ReadArchetype(string settingsPath, string? selectedId)
    {
        if (selectedId is null) return null;

        try
        {
            using var stream = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaximumSettingsBytes) return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return FindArchetype(reader.ReadToEnd(), selectedId);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static string? NormalizeArchetype(string value) =>
        value.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ') switch
        {
            "veteran" => "veteran",
            "zealot" => "zealot",
            "psyker" => "psyker",
            "ogryn" => "ogryn",
            "adamant" or "arbites" or "arbitrator" => "adamant",
            "broker" or "hive scum" => "broker",
            "cryptic" or "skitarii" or "skitarius" or "skitarii alpha primus" => "cryptic",
            "dauntless" or "sister novitiate" or "sisters novitiate" => "dauntless",
            _ => null
        };

    // Some local character rosters record both fields in one settings table. A
    // selection alone provides an ID, so never infer a class from nearby assets.
    internal static string? FindArchetype(string settings, string selectedId)
    {
        string? confirmed = null;
        foreach (Match record in FlatRecord.Matches(settings))
        {
            var fields = record.Groups["fields"].Value;
            if (!fields.Contains(selectedId, StringComparison.OrdinalIgnoreCase)) continue;
            var id = CharacterId.Match(fields);
            if (!id.Success || !id.Groups["id"].Value.Equals(selectedId, StringComparison.OrdinalIgnoreCase)) continue;
            var role = NormalizeArchetype(Archetype.Match(fields).Groups["role"].Value);
            if (role is null) continue;
            if (confirmed is not null && confirmed != role) return null;
            confirmed = role;
        }
        return confirmed;
    }
}
