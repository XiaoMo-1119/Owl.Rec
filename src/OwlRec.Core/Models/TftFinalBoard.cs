namespace OwlRec.Core.Models;

/// <summary>The recorded player's deployed units in Riot's local final match stats, not a guide composition.</summary>
public sealed record TftFinalBoard(IReadOnlyList<TftBoardUnit> Units, int? SetNumber = null);

public sealed record TftBoardUnit(
    string ChampionId,
    int Stars,
    // Null means the postgame payload did not identify the equipment; empty means no items.
    IReadOnlyList<string>? ItemIds);
