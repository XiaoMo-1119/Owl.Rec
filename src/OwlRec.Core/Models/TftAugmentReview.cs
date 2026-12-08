namespace OwlRec.Core.Models;

public sealed record TftAugmentChoice(string Name, string? Description, double OffsetSeconds);

public sealed record TftAugmentSlot(int Slot, TftAugmentChoice? Initial, IReadOnlyList<TftAugmentChoice> Replacements);

public sealed record TftAugmentRound(
    string Stage, double OffsetSeconds, IReadOnlyList<TftAugmentSlot> Slots, TftAugmentChoice? Selected);

public sealed record TftAugmentReview(string State, IReadOnlyList<TftAugmentRound> Rounds);
