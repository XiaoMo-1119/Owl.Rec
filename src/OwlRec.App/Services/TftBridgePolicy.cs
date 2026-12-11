using System.Text.Json;
using OwlRec.Core.Storage;

namespace OwlRec.App.Services;

internal static class TftBridgePolicy
{
    // Deny future plugin feature commands unless they are explicitly part of the
    // base application's installer contract. Generic commands are untouched.
    internal static bool RequiresPlugin(string method) =>
        method.StartsWith("tft-content:", StringComparison.Ordinal) ||
        method.StartsWith("tft-augments:", StringComparison.Ordinal) &&
        method is not ("tft-augments:status" or "tft-augments:uiStatus" or "tft-augments:install" or "tft-augments:remove" or
            "tft-augments:update-status" or "tft-augments:check-update" or "tft-augments:apply-update");

    internal static object? UnavailableResult(string method) => method switch
    {
        "tft-augments:saveWaveGoals" or "tft-augments:refineWave" => false,
        "tft-augments:waveGoals" => new Dictionary<long, object>(),
        "tft-augments:reanalyze" or "tft-augments:openDesktopPlanner" or "tft-augments:registerDesktopPlannerCode" or "tft-augments:desktopPlannerShortcutCapture" => false,
        "tft-augments:reanalyzeComps" => "noEvidence",
        "tft-augments:openWindow" or "tft-augments:seek" => new { ok = false },
        _ => null
    };

    internal static bool TryReadTftLibraryClipIds(JsonElement parameters, out string[] clipIds)
    {
        clipIds = [];
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("clipIds", out var array) ||
            array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > SqliteClipRepository.TftLibraryTraitsBatchLimit) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 and <= 128 } id ||
                string.IsNullOrWhiteSpace(id)) return false;
            ids.Add(id);
        }
        clipIds = ids.ToArray();
        return true;
    }

    internal static bool TryReadTftLibraryTraitClipId(JsonElement parameters, out string clipId)
    {
        clipId = "";
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("clipId", out var id) ||
            id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 128 } value ||
            string.IsNullOrWhiteSpace(value)) return false;
        clipId = value;
        return true;
    }

    internal static bool RequiresPluginAsset(string path) =>
        path.StartsWith("/tft-augment-icon/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/tft-champion-icon/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/tft-trait-icon/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/tft-item-icon/", StringComparison.OrdinalIgnoreCase);

    internal static bool CanOpenPage(Uri uri, bool pluginAvailable)
    {
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        return uri.Host.ToLowerInvariant() switch
        {
            "github.com" or "www.github.com" or "ko-fi.com" or "www.ko-fi.com" => true,
            "chokomkp.com" or "www.chokomkp.com" or "tftacademy.com" or "www.tftacademy.com" => pluginAvailable,
            _ => false
        };
    }
}
