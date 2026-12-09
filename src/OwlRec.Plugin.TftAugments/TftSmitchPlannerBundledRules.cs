using System.Text.Json;

namespace OwlRec.Plugin.TftAugments;

/// <summary>Version-pinned static inputs shipped exclusively in the optional TFT Helper.</summary>
internal static class TftSmitchPlannerBundledRules
{
    // Facts only: starting counts, traits, levels, slot costs and numeric champion IDs.
    // Choko TFT Lab's 19.1D gamedata and codeTable19 (2026-12-08), cross-checked
    // Team Planner IDs at https://tftez.gg/api/static. No guides or playable rosters.
    internal const string ResourceName = "OwlRec.TftPlanner.Set19.19.1.json";
    private const string Revision = "19.1-2026-12-08-factual-v1";
    // Set 19 codes do not encode their patch. Stop at the start of the scheduled
    // Dec 15 Pacific patch day rather than assume an unknown live patch is equal.
    // https://support.riotgames.com/en-us/tft/events/patch-schedule-teamfight-tactics/
    internal static readonly DateTimeOffset ExpiresAt = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
    private static readonly Lazy<TftPlanCatalog?> Pack = new(Read);

    internal static TftPlanCatalog? At(DateTimeOffset now) => now < ExpiresAt ? Pack.Value : null;

    private static TftPlanCatalog? Read()
    {
        try
        {
            using var stream = typeof(TftSmitchPlannerBundledRules).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null || stream.Length is <= 0 or > 64_000) return null;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("revision", out var revision) || revision.GetString() != Revision) return null;
            var catalog = TftPlanCatalog.Read(text);
            return catalog.Traits.Length == 27 && catalog.Codes.Count == 94 &&
                catalog.Units.Length == 94 && catalog.Units.All(u => u is { Cost: >= 1 and <= 7, Slots: >= 1 and <= 2 })
                ? catalog : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }
}
