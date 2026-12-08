namespace OwlRec.Core.Models;

public sealed record TftAugmentChoice(
    string Name,
    string? Description,
    double OffsetSeconds,
    string? ImageFile = null,
    string? Category = null);

public sealed record TftAugmentSlot(int Slot, TftAugmentChoice? Initial, IReadOnlyList<TftAugmentChoice> Replacements);

public sealed record TftAugmentRound(
    string Stage, double OffsetSeconds, IReadOnlyList<TftAugmentSlot> Slots, TftAugmentChoice? Selected);

public sealed record TftShopCard(
    int Slot,
    string Name,
    int Cost,
    bool Purchased = false,
    string? ImageFile = null);

public sealed record TftShopSnapshot(
    double OffsetSeconds,
    int? Gold,
    int RollIndex,
    bool IsFreeRoll,
    IReadOnlyList<TftShopCard> Cards);

public sealed record TftStarHit(
    string UnitName,
    int StarLevel,
    int Cost,
    double OffsetSeconds,
    string Source,
    string? ImageFile = null);

public sealed record TftShopRound(
    string Stage,
    double OffsetSeconds,
    int? Level,
    int? StartGold,
    int? EndGold,
    int RollCount,
    int RollGoldSpent,
    int TotalGoldSpent,
    bool IsRollDown,
    IReadOnlyList<TftShopSnapshot> Snapshots,
    IReadOnlyList<TftStarHit> StarHits,
    int? StartLevel = null,
    int? EndLevel = null,
    int XpBuyCount = 0,
    int XpGoldSpent = 0);

public sealed record TftFinalTrait(
    string ApiName,
    string Name,
    int Count,
    int ActiveStyle,
    int? NextBreakpoint,
    double OffsetSeconds,
    string Source,
    string? IconFile = null);

public sealed record TftAugmentReview(
    string State,
    IReadOnlyList<TftAugmentRound> Rounds,
    IReadOnlyList<TftShopRound>? ShopRounds = null,
    IReadOnlyList<TftFinalTrait>? FinalTraits = null);

public sealed record TftAugmentReviewProgress(
    string ClipId,
    string Phase,
    int Percent,
    string? Stage = null,
    int CompletedRounds = 0,
    int TotalRounds = 0);
