using System.Text.Json.Serialization;

namespace OwlRec.Core.Models;

public sealed record TftAugmentChoice(
    string Name,
    string? Description,
    double OffsetSeconds,
    string? ImageFile = null,
    string? Category = null)
{
    // Optional exact catalog identity captured by the analyzer; never infer it from translated text.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogId { get; init; }
}

public sealed record TftAugmentSlot(int Slot, TftAugmentChoice? Initial, IReadOnlyList<TftAugmentChoice> Replacements);

public sealed record TftAugmentRound(
    string Stage, double OffsetSeconds, IReadOnlyList<TftAugmentSlot> Slots, TftAugmentChoice? Selected);

public sealed record TftShopCard
{
    [JsonConstructor]
    public TftShopCard(
        int Slot,
        string Name,
        int Cost,
        bool Purchased = false,
        string? ImageFile = null)
    {
        this.Slot = Slot;
        this.Name = Name;
        this.Cost = Cost;
        this.Purchased = Purchased;
        this.ImageFile = ImageFile;
    }

    // Binary-compatible overload for older TFT plugin DLLs
    public TftShopCard(int Slot, string Name, int Cost, bool Purchased)
        : this(Slot, Name, Cost, Purchased, null) { }

    public int Slot { get; init; }
    public string Name { get; init; }
    public int Cost { get; init; }
    public bool Purchased { get; init; }
    public string? ImageFile { get; init; }
}

public sealed record TftShopSnapshot(
    double OffsetSeconds,
    int? Gold,
    int RollIndex,
    bool IsFreeRoll,
    IReadOnlyList<TftShopCard> Cards);

public sealed record TftStarHit
{
    [JsonConstructor]
    public TftStarHit(
        string UnitName,
        int StarLevel,
        int Cost,
        double OffsetSeconds,
        string Source,
        string? ImageFile = null)
    {
        this.UnitName = UnitName;
        this.StarLevel = StarLevel;
        this.Cost = Cost;
        this.OffsetSeconds = OffsetSeconds;
        this.Source = Source;
        this.ImageFile = ImageFile;
    }

    // Binary-compatible overload for older TFT plugin DLLs
    public TftStarHit(string UnitName, int StarLevel, int Cost, double OffsetSeconds, string Source)
        : this(UnitName, StarLevel, Cost, OffsetSeconds, Source, null) { }

    public string UnitName { get; init; }
    public int StarLevel { get; init; }
    public int Cost { get; init; }
    public double OffsetSeconds { get; init; }
    public string Source { get; init; }
    public string? ImageFile { get; init; }
}

public sealed record TftShopRound
{
    [JsonConstructor]
    public TftShopRound(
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
        int XpGoldSpent = 0)
    {
        this.Stage = Stage;
        this.OffsetSeconds = OffsetSeconds;
        this.Level = Level;
        this.StartGold = StartGold;
        this.EndGold = EndGold;
        this.RollCount = RollCount;
        this.RollGoldSpent = RollGoldSpent;
        this.TotalGoldSpent = TotalGoldSpent;
        this.IsRollDown = IsRollDown;
        this.Snapshots = Snapshots;
        this.StarHits = StarHits;
        this.StartLevel = StartLevel;
        this.EndLevel = EndLevel;
        this.XpBuyCount = XpBuyCount;
        this.XpGoldSpent = XpGoldSpent;
    }

    // Binary-compatible overload for older TFT plugin DLLs
    public TftShopRound(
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
        IReadOnlyList<TftStarHit> StarHits)
        : this(Stage, OffsetSeconds, Level, StartGold, EndGold, RollCount, RollGoldSpent, TotalGoldSpent, IsRollDown, Snapshots, StarHits, null, null, 0, 0) { }

    public string Stage { get; init; }
    public double OffsetSeconds { get; init; }
    public int? Level { get; init; }
    public int? StartGold { get; init; }
    public int? EndGold { get; init; }
    public int RollCount { get; init; }
    public int RollGoldSpent { get; init; }
    public int TotalGoldSpent { get; init; }
    public bool IsRollDown { get; init; }
    public IReadOnlyList<TftShopSnapshot> Snapshots { get; init; }
    public IReadOnlyList<TftStarHit> StarHits { get; init; }
    public int? StartLevel { get; init; }
    public int? EndLevel { get; init; }
    public int XpBuyCount { get; init; }
    public int XpGoldSpent { get; init; }
}

// A left_bar_name row has a recognized name but no readable count. Keep 0 as
// the unknown-count sentinel to preserve the independently updated plugin ABI.
public sealed record TftFinalTrait(
    string ApiName,
    string Name,
    int Count,
    int ActiveStyle,
    int? NextBreakpoint,
    double OffsetSeconds,
    string Source,
    string? IconFile = null)
{
    // Published catalog thresholds, not inferred from this recording. Keep the
    // positional constructor unchanged for independently updated analyzer DLLs.
    public IReadOnlyList<int>? Breakpoints { get; init; }
    public string? Description { get; init; }
    public string? DescriptionSource { get; init; }
    public string? DescriptionVersion { get; init; }
    public string? DescriptionLocale { get; init; }
}

public sealed record TftDetectedComp(
    string Name,
    string? Tier,
    double Confidence,
    string Source,
    string? CompId = null,
    string? Url = null);

public sealed record TftCompProviderReview(string Provider, string Status, TftDetectedComp? Match = null)
{
    public DateTimeOffset? CheckedAtUtc { get; init; }
    public DateTimeOffset? VerifiedAtUtc { get; init; }
}

public sealed record TftShopEqualTierReference(
    double ExpectedCopies, int SameTierSlots, int OrdinaryChampionCount, string CatalogVersion);

public sealed record TftTwoStarRerollReview(
    double FirstObservedAtSeconds, double StartOffsetSeconds, string? Stage,
    int ConfirmedRerolls, int ConfirmedPaidRerolls, int ConfirmedFreeRerolls, int UnknownPriceRerolls,
    int UnmatchedInputRerolls, int ConfirmedPaidGold, int SampledRerolls, int SampledSlots,
    int? OfferedCopies, TftShopEqualTierReference? EqualTierReference = null);

public sealed record TftShopEarlierOfferReview(
    double FirstObservedAtSeconds, int EarlierConfirmedRerolls, int EarlierCompleteRerolls,
    int EarlierUnmatchedInputs, string Scope, TftShopEqualTierReference? EqualTierReference = null)
{
    // Index 0 is level 1. Counts describe confirmed complete shops, never stage averages.
    public IReadOnlyList<int>? CompleteShopLevels { get; init; }
}

public sealed record TftShopLuckTarget(
    string ChampionId, string Name, IReadOnlyDictionary<string, string> Names, int Cost,
    int? OfferedCopies, int? AcquiredCopies, double? ExpectedCopies, TftShopEqualTierReference? EqualTierReference = null)
{
    public TftTwoStarRerollReview? TwoStarReroll { get; init; }
    public TftShopEarlierOfferReview? EarlierOffer { get; init; }
    public int? AdditionalVisibleCopies { get; init; }
}

public sealed record TftShopRerollPriceCoverage(int ConfirmedPaidRerolls, int ConfirmedFreeRerolls,
    int UnknownPriceRerolls, int UnmatchedInputRerolls, int ConfirmedPaidGold);

public sealed record TftShopDraw(double Input, double Seen, string Stage, int Segment, int? Level, int? Price,
    IReadOnlyList<string?> Slots, string Source)
{
    public int? Gold { get; init; }
    public IReadOnlyList<int>? PassedSlots { get; init; }
    public IReadOnlyList<int>? RecoveredSlots { get; init; }
    public double? NextInput { get; init; }
}
public sealed record TftWaveGoal(string ChampionId, int Stars, int Owned);

public sealed record TftShopLuckReview(
    int ConfirmedRerolls, int? ConfirmedFreeRerolls, int SampledRerolls, int SampledSlots,
    string BaselineStatus, string? BaselinePatch, IReadOnlyList<TftShopLuckTarget> Targets)
{
    public IReadOnlyList<string>? PlayedChampionIds { get; init; }
    public int? TwoStarAnalysisVersion { get; init; }
    public TftShopRerollPriceCoverage? PriceCoverage { get; init; }
    public string? EarlierOfferStatus { get; init; }
    public IReadOnlyList<int>? CompleteShopLevels { get; init; }
    public IReadOnlyList<TftShopDraw>? Draws { get; init; }
}

public sealed record TftReplayLoss(string Stage, double OffsetSeconds);

public sealed record TftAugmentReview
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TftReplayLoss>? ReplayLosses { get; init; }
    [JsonConstructor]
    public TftAugmentReview(
        string State,
        IReadOnlyList<TftAugmentRound> Rounds,
        IReadOnlyList<TftShopRound>? ShopRounds = null,
        IReadOnlyList<TftFinalTrait>? FinalTraits = null,
        TftDetectedComp? DetectedComp = null)
    {
        this.State = State;
        this.Rounds = Rounds;
        this.ShopRounds = ShopRounds;
        this.FinalTraits = FinalTraits;
        this.DetectedComp = DetectedComp;
    }

    // Binary-compatible overloads for older TFT plugin DLLs
    public TftAugmentReview(string State, IReadOnlyList<TftAugmentRound> Rounds)
        : this(State, Rounds, null, null, null) { }

    public TftAugmentReview(string State, IReadOnlyList<TftAugmentRound> Rounds, IReadOnlyList<TftShopRound>? ShopRounds)
        : this(State, Rounds, ShopRounds, null, null) { }

    public TftAugmentReview(
        string State,
        IReadOnlyList<TftAugmentRound> Rounds,
        IReadOnlyList<TftShopRound>? ShopRounds,
        IReadOnlyList<TftFinalTrait>? FinalTraits)
        : this(State, Rounds, ShopRounds, FinalTraits, null) { }

    public string State { get; init; }
    public bool RescanFailed { get; init; }
    public IReadOnlyList<TftAugmentRound> Rounds { get; init; }
    public IReadOnlyList<TftShopRound>? ShopRounds { get; init; }
    // Absent in older recordings/analyzer builds; no change to the optional plugin ABI.
    public TftShopLuckReview? ShopLuck { get; init; }
    public IReadOnlyList<TftFinalTrait>? FinalTraits { get; init; }
    // Only positive from a spatially and temporally corroborated sidebar fold indicator.
    // Older plugin DLLs and previous saved reviews leave it null.
    public int? TraitOverflowCount { get; init; }
    public TftDetectedComp? DetectedComp { get; init; }
    public string? CompCatalogProvider { get; init; }
    public string? CompCatalogStatus { get; init; }
    public IReadOnlyList<TftCompProviderReview>? CompProviderReviews { get; init; }
}

public sealed record TftAugmentReviewProgress(
    string ClipId,
    string Phase,
    int Percent,
    string? Stage = null,
    int CompletedRounds = 0,
    int TotalRounds = 0);
