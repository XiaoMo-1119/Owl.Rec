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

public sealed record TftAugmentReview(string State, IReadOnlyList<TftAugmentRound> Rounds);

public sealed record TftAugmentReviewProgress(
    string ClipId,
    string Phase,
    int Percent,
    string? Stage = null,
    int CompletedRounds = 0,
    int TotalRounds = 0);
