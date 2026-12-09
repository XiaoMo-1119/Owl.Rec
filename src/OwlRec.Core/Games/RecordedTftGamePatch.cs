using System.Text.Json;

namespace OwlRec.Core.Games;

internal static class RecordedTftGamePatch
{
    // Only the same validated match result that supplied the board may supply the client version.
    // Never use the wall clock, installed client version, set number, Data Dragon's latest or a guide.
    internal static string? Read(JsonElement root, JsonElement stats, int? recordedSet = null)
    {
        string? result = null;
        foreach (var obj in new[] { root, stats })
        {
            if (obj.ValueKind != JsonValueKind.Object) continue;
            foreach (var property in obj.EnumerateObject())
            {
                if (property.Name is not ("gameVersion" or "game_version")) continue;
                if (property.Value.ValueKind != JsonValueKind.String ||
                    Normalize(property.Value.GetString(), recordedSet) is not { } patch || result is not null && result != patch) return null;
                result = patch;
            }
        }
        return result;
    }

    private static string? Normalize(string? value, int? recordedSet)
    {
        if (value is not { Length: >= 3 and <= 80 }) return null;
        // Riot PC version sets may expose the full Windows shipping label (not the Data Dragon build).
        // Reject prerelease channels, other sets/platforms, substrings and decorated arbitrary log text.
        if (value.StartsWith("rls-", StringComparison.Ordinal))
        {
            if (recordedSet is not (>= 1 and <= 999)) return null;
            var suffix = FormattableString.Invariant($".Set{recordedSet}.Shipping.live.windows.client");
            if (!value.EndsWith(suffix, StringComparison.Ordinal)) return null;
            value = value[4..^suffix.Length];
            if (value.Count(c => c == '.') != 3) return null;
        }
        var parts = value.Split('.');
        if (parts.Length is < 2 or > 4 || parts.Any(s => s.Length is 0 or > 10 || !s.All(char.IsAsciiDigit))) return null;
        var patch = parts[0] + "." + parts[1];
        return Services.TftReferenceProtocol.IsScope(1, patch) ? patch : null;
    }
}
