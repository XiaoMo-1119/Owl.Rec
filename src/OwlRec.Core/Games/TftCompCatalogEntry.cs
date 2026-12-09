namespace OwlRec.Core.Games;

internal sealed record TftCompCatalogEntry(
    string Id,
    string Name,
    string? Tier,
    int SetNumber,
    IReadOnlyList<string> CoreUnits,
    IReadOnlyList<Dictionary<string, int>> BoardTraitMaps,
    IReadOnlyList<IReadOnlyList<string>> BoardUnits,
    bool RequiresEmblem,
    string? RequiredEmblemTrait,
    string Source,
    string? Url = null);
