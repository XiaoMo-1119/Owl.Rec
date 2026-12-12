using System.Text;
using System.Text.RegularExpressions;

namespace OwlRec.Core.Games;

internal sealed class DarktideLocalCharacter
{
    private const int MaximumSettingsBytes = 4 * 1024 * 1024;
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Selection = new(
        @"\[StateMainMenu\]\s+(?:Starting|Rejoining) the game with selected character (?<id>[a-f0-9-]{36})\b",
        MatchOptions);
    // Trust the mod's confirmed local switch, not a chat message or a pending request.
    private static readonly Regex ConfirmedModSwitch = new(
        @"^(?:\d{2}:\d{2}:\d{2}\.\d{3}\s+)?\[Lua\]\s+\[MOD\]\[InstantCharacterChange\]\[ECHO\]\s+\[InstantCharacterChange\]\s+Switch applied \u2014 now playing as .+ \((?<role>[a-z][a-z _-]{0,40}), lv \d+\)\s*$",
        MatchOptions);
    private static readonly Regex FlatRecord = new(@"\{(?<fields>[^{}]{1,2048})\}", MatchOptions);
    private static readonly Regex CharacterId = new(@"\bcharacter_id\s*=\s*""(?<id>[a-f0-9-]{36})""", MatchOptions);
    private static readonly Regex Archetype = new(@"\barchetype\s*=\s*""(?<role>[a-z][a-z _-]{0,40})""", MatchOptions);

    internal sealed record CharacterSelection(string? Id, string? Archetype = null);
    private volatile CharacterSelection _current = new(null);
    public string? SelectedId => _current.Id;
    public CharacterSelection Current => _current;

    public void ObserveLogLine(string line)
    {
        var selection = Selection.Match(line);
        if (selection.Success)
        {
            _current = new(Guid.TryParseExact(selection.Groups["id"].Value, "D", out var id) ? id.ToString("D") : null);
            return;
        }

        var modSwitch = ConfirmedModSwitch.Match(line);
        if (modSwitch.Success)
            _current = new(null, NormalizeArchetype(modSwitch.Groups["role"].Value));
    }

    public void Reset() => _current = new(null);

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
