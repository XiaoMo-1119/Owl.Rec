using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal static partial class TftShopReviewer
{
    internal static bool IsShopStageEvent(TimelineEvent item) => ShopStageName(item) is not null;
    internal static string? ShopStageName(TimelineEvent item) => item.EventType == TimelineEventType.Objective &&
        StageEventRegex.Match(item.Label ?? string.Empty) is { Success: true } match
        ? match.Groups[1].Value : null;
}

/// <summary>Postgame comparison, not live odds or an estimate of unrecorded offers/buys.</summary>
internal static partial class TftShopLuckAnalyzer
{
    private const int SlotsPerShop = 5;
    private const double FpsWindowTolerance = 0.26;
    private const double MaxInputToVisualSeconds = 1.5;
    private const double MaxGapBetweenVisualsSeconds = 2.0;
    private const double StageMarkerDelaySeconds = 2.0;
    private const double UpgradeBoundarySeconds = 0.75;
    // A real D (or shop button) is recorded before the server's response.
    // The previous shop can remain plainly visible for several dense frames.
    private const double FocusedShopResponseSeconds = 0.42;
    private const double FocusedStageOpeningGuard = 0.75;

    // These plugin-local DTOs are reflected/converted at the host boundary.
    // Old hosts can still load the analyzer without referencing new host types.
    internal sealed record EqualTierReference(double ExpectedCopies, int SameTierSlots, int OrdinaryChampionCount, string CatalogVersion);
    internal sealed record TwoStarReroll(double FirstObservedAtSeconds, double StartOffsetSeconds, string? Stage,
        int ConfirmedRerolls, int ConfirmedPaidRerolls, int ConfirmedFreeRerolls, int UnknownPriceRerolls,
        int UnmatchedInputRerolls, int ConfirmedPaidGold, int SampledRerolls, int SampledSlots,
        int? OfferedCopies, EqualTierReference? EqualTierReference);
    internal sealed record EarlierOffer(double FirstObservedAtSeconds, int EarlierConfirmedRerolls,
        int EarlierCompleteRerolls, int EarlierUnmatchedInputs, string Scope, EqualTierReference? EqualTierReference)
    {
        public int[]? CompleteShopLevels { get; init; }
    }
    internal sealed record Target(string ChampionId, string Name, IReadOnlyDictionary<string, string> Names, int Cost,
        int? OfferedCopies, int? AcquiredCopies = null, double? ExpectedCopies = null, EqualTierReference? EqualTierReference = null)
    {
        public TwoStarReroll? TwoStarReroll { get; init; }
        public EarlierOffer? EarlierOffer { get; init; }
        public int? AdditionalVisibleCopies { get; init; }
    }
    internal sealed record RerollPriceCoverage(int ConfirmedPaidRerolls, int ConfirmedFreeRerolls,
        int UnknownPriceRerolls, int UnmatchedInputRerolls, int ConfirmedPaidGold);
    internal sealed record Draw(double Input, double Seen, string Stage, int Segment, int? Level, int? Price,
        string?[] Slots, string Source)
    {
        public int? Gold { get; init; }
        public int[]? PassedSlots { get; init; }
        public int[]? RecoveredSlots { get; init; }
        public double? NextInput { get; init; }
    }
    internal sealed record Result(int ConfirmedRerolls, int? ConfirmedFreeRerolls, int SampledRerolls, int SampledSlots,
        string BaselineStatus, string? BaselinePatch, IReadOnlyList<Target> Targets)
    {
        public IReadOnlyList<string>? PlayedChampionIds { get; init; }
        public Draw[]? Draws { get; init; }
        public int? TwoStarAnalysisVersion { get; init; }
        public RerollPriceCoverage? PriceCoverage { get; init; }
        public string? EarlierOfferStatus { get; init; }
        public int[]? CompleteShopLevels { get; init; }
    }

    internal readonly record struct ButtonPrice(double ObservedAtSeconds, int Gold, int? GoldBalance = null,
        int? Level = null, int? XpCur = null, int? XpMax = null);
    private sealed record MatchedRoll(ButtonEvidence Button, double ConfirmedAt, int? Price,
        IReadOnlyList<TftShopReviewer.ObservedSlot> Sample);

    private readonly record struct ButtonEvidence(int Index, double Offset, DateTimeOffset CapturedAt, double? GameSeconds);
    private sealed record Milestone(TimelineEvent Event, double Start);

    internal static Result Analyze(ClipRecord clip,
        IReadOnlyList<TftShopReviewer.ObservedShopFrame> frames, IReadOnlyList<TftChampionInfo> catalog,
        IReadOnlyDictionary<double, ButtonPrice>? buttonPrices = null, Result? prior = null,
        double start = 0, double end = double.MaxValue)
    {
        var visibleStageOffsets = (clip.Events ?? [])
            .Where(TftShopReviewer.IsShopStageEvent)
            .Select(item => item.OffsetSeconds).Where(double.IsFinite).Distinct().Order().ToArray();
        var editOffsets = (clip.Metadata?.Chapters ?? [])
            .SelectMany(chapter => new[] { chapter.StartSeconds, chapter.EndSeconds })
            .Where(time => double.IsFinite(time) && time > 0 && time < clip.DurationSeconds)
            .Distinct().Order().ToArray();
        var buttons = (clip.Metadata?.TftShopActionHints ?? [])
            .Select((hint, index) => (hint, index))
            .Where(value => string.Equals(value.hint.Action, "reroll", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(value.hint.Source, "click", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(value.hint.Source, "key", StringComparison.OrdinalIgnoreCase)))
            .Select(value => new ButtonEvidence(value.index, value.hint.OffsetSeconds, value.hint.TimestampUtc, value.hint.GameTimeSeconds))
            .Where(button => double.IsFinite(button.Offset) && button.Offset >= 0 && button.Offset <= clip.DurationSeconds)
            .OrderBy(button => button.Offset).ToArray();
        var units = BuildIdentities(catalog);
        var shownTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var played = clip.Metadata is { HasRebasedChapters: false, TftFinalBoard.Units: { Count: > 0 } board }
            ? board.Select(unit => unit.ChampionId).Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => units.GetValueOrDefault(id)?.ChampionId ?? id)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : null;
        if (played is not null)
            foreach (var id in played.Where(units.ContainsKey)) shownTargets.Add(id);
        var milestones = ReadTwoStarMilestones(clip, catalog, units);
        foreach (var id in milestones.Keys) shownTargets.Add(id);
        var timeline = new List<MatchedRoll>();
        var offers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var additionalOffers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ordinaryTierSlots = new int[6];
        var sampleLevels = new int[11];
        var consumed = new HashSet<int>();
        var confirmed = 0;
        var sampled = 0;
        var recordedSet = clip.Metadata?.TftFinalBoard?.SetNumber;
        var verifiedSet19 = recordedSet == TftShopSet19Reference.SetNumber;

        var unsupportedMode = (recordedSet is > 0 && !verifiedSet19) || clip.Metadata?.GameMode is { } mode &&
            (mode.Contains("DOUBLE", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("TURBO", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("HYPER", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("SPECIAL", StringComparison.OrdinalIgnoreCase) ||
             mode.Contains("REVIVAL", StringComparison.OrdinalIgnoreCase));

        var earlierOfferStatus = unsupportedMode ? "unsupportedRules" :
            clip.Metadata?.HasRebasedChapters == true ? "editedClip" : "analyzed";
        var earlierOfferRolls = earlierOfferStatus == "analyzed" ? new List<EarlierOfferRoll>() : null;
        var canTrackPrices = !unsupportedMode && clip.Metadata?.HasRebasedChapters != true && buttons.Length > 0;
        // Native chapter copies retain the original input timestamp. Count one physical input
        // for the clip summary, even if overlapping highlight segments show it twice.
        var segmented = clip.Metadata is { HasRebasedChapters: false, Chapters.Count: > 1 };
        long CoverageKey(ButtonEvidence button) => segmented && button.CapturedAt != default
            ? button.CapturedAt.UtcTicks : -1L - button.Index;
        var pricedActions = canTrackPrices ? new Dictionary<long, int>() : null;
        var distinctVisualInputs = segmented ? new HashSet<long>() : null;
        var distinctSamples = segmented ? new Dictionary<long, TftShopReviewer.ObservedSlot[]?>() : null;
        var distinctLevels = segmented ? new Dictionary<long, int?>() : null;
        // No completed owner upgrade is required to measure match-wide price evidence.
        var priceIndex = canTrackPrices && buttonPrices is { Count: > 0 }
            ? new Lazy<PriceEvidenceIndex>(() => new(frames, clip.Metadata?.TftShopActionHints ?? []))
            : null;

        var stages = (clip.Events ?? []).Where(TftShopReviewer.IsShopStageEvent)
            .OrderBy(e => e.OffsetSeconds).Select(e => new { e.OffsetSeconds, Label = TftShopReviewer.ShopStageName(e) }).ToArray();
        var draws = new Dictionary<int, Draw>();
        if (prior?.Draws is { } savedDraws)
        {
            var byOffset = savedDraws.ToDictionary(d => d.Input);
            foreach (var button in buttons)
                if (byOffset.TryGetValue(button.Offset, out var saved)) draws[button.Index] = saved;
        }

        // HUD-only changes are not shops; don't sort them into artificial draws.
        TftShopReviewer.ObservedShopFrame? previous = null;
        int? lastDrawIndex = null;
        HashSet<int>? stillVisible = null;
        for (var index = 0; index < frames.Count; index++)
        {
            var after = frames[index];
            if (after.IsXpOnlyUpdate) continue;
            if (previous is { } old && IsFocusedPartialReappearance(old, after))
            {
                // Moving the pointer off a card can uncover a previously hidden
                // slot without refreshing the shop. Keep the old identity/clock
                // so that flicker cannot claim the D before the real new shop.
                // A reappearing panel advances the clock, not the evidence
                // for slots now hidden, replaced or purchased. Never revive
                // one of those slots for a possible missed-offer warning.
                stillVisible ??= old.Slots.Select(c => c.Slot).ToHashSet();
                stillVisible.IntersectWith(after.Slots.Where(current =>
                    !current.Purchased && current.PurchasedAt is null && current.VerifiedBuyClick is null &&
                    current.ExactChampionId != null && old.Slots.Any(original =>
                        original.Slot == current.Slot && original.ExactChampionId == current.ExactChampionId))
                    .Select(c => c.Slot));
                previous = old with { LastMatchingVisualOffset = after.LastMatchingVisualOffset };
                continue;
            }
            var passedCandidates = stillVisible;
            stillVisible = null;
            if (previous is { } before && TryMatchButton(before, after, buttons, visibleStageOffsets, editOffsets) is { } input &&
                consumed.Add(input.Index))
            {
                if (input.Offset < start || input.Offset > end) { previous = after; continue; }
                var slots = new string?[SlotsPerShop];
                var verified = ReadVerifiedSlots(after, units);
                foreach (var card in verified) slots[card.Slot - 1] = card.ExactChampionId;
                var recovered = verified.Where(c => c.PortraitConfirmed || c.SameShopOcrConfirmed)
                    .Select(c => c.Slot).Order().ToArray();
                var price = priceIndex is not null && buttonPrices!.TryGetValue(input.Offset, out var shownPrice)
                    ? VerifyPrice(input, before, after, priceIndex, visibleStageOffsets, editOffsets, shownPrice)
                    : null;
                var level = after.Level ?? BracketedLevel(frames, index, visibleStageOffsets, editOffsets);
                var stage = stages.LastOrDefault(e => e.OffsetSeconds <= input.Offset)?.Label;
                var draw = new Draw(input.Offset, after.OffsetSeconds, stage ?? "", editOffsets.Count(t => t <= input.Offset),
                    level, price, slots, after.RecoveredDisplaySlots?.Any(s => s.PortraitConfirmed) == true ? "portrait" : after.HasFocusedRerollFrames ? "focused" : "video")
                {
                    Gold = after.GoldIsFresh && after.Gold is >= 0 and <= 999 ? after.Gold : null,
                    RecoveredSlots = recovered.Length > 0 ? recovered : null
                };
                // Require the original, still occupied shop at the next confirmed
                // input. A missing purchase receipt alone proves nothing.
                if (lastDrawIndex is int priorIndex && draws[priorIndex] is { } last &&
                    last.Seen == before.OffsetSeconds && last.Segment == draw.Segment && last.Level == draw.Level &&
                    last.Stage == draw.Stage && last.Stage.Length > 0 && input.Offset - last.Input <= 8 &&
                    before.LastMatchingVisualOffset is double stable && stable >= input.Offset &&
                    stable - input.Offset <= FocusedShopResponseSeconds && after.HasFocusedRerollFrames &&
                    HasCorroboratedChangedCards(before, after) &&
                    !buttons.Any(b => b.Offset > last.Input && b.Offset < input.Offset))
                {
                    var hints = clip.Metadata?.TftShopActionHints ?? [];
                    var passed = before.Slots.Where(card => card is { Slot: >= 1 and <= 5, Purchased: false,
                            PurchasedAt: null, VerifiedBuyClick: null, ExactChampionId: not null } &&
                        (passedCandidates == null || passedCandidates.Contains(card.Slot)) &&
                        last.Slots[card.Slot - 1] == card.ExactChampionId &&
                        !hints.Any(h => h.OffsetSeconds >= last.Input && h.OffsetSeconds <= after.OffsetSeconds &&
                            string.Equals(h.Action, $"shop_slot_{card.Slot}", StringComparison.OrdinalIgnoreCase)))
                        .Select(card => card.Slot).Distinct().ToArray();
                    draws[priorIndex] = last with { PassedSlots = passed, NextInput = input.Offset };
                }
                draws[input.Index] = draws.TryGetValue(input.Index, out var saved) ? ImproveDraw(saved, draw) : draw;
                // A rejected conflicting observation must not add missed-offer
                // evidence to a different, previously saved draw.
                lastDrawIndex = draws[input.Index].Slots.SequenceEqual(draw.Slots) ? input.Index : null;
            }
            previous = after;
        }

        foreach (var input in buttons)
        {
            if (!draws.TryGetValue(input.Index, out var draw)) continue;
            var actionKey = CoverageKey(input);
            if (distinctVisualInputs is null || distinctVisualInputs.Add(actionKey)) confirmed++;
            TftShopReviewer.ObservedSlot[] sample = [];
            if (!unsupportedMode)
            {
                var matches = draw.Slots.Select((id, i) => id is not null && units.TryGetValue(id, out var unit)
                    ? new TftShopReviewer.ObservedSlot(i + 1, unit.Name, unit.Cost, false, ExactChampionId: id) : null)
                    .OfType<TftShopReviewer.ObservedSlot>().ToArray();
                foreach (var card in matches) shownTargets.Add(card.ExactChampionId!);

                // A complete draw needs all five original offers plus the
                // anchor level. Only corroborated OCR of that same shop can fill a gap.
                var level = draw.Level;
                if (level is >= 1 and <= 11 && matches.Length == SlotsPerShop &&
                    matches.Select(card => card.Slot).Distinct().Count() == SlotsPerShop)
                {
                    sample = matches;
                    if (distinctLevels is not null && !distinctLevels.TryAdd(actionKey, level) &&
                        distinctLevels[actionKey] != level) distinctLevels[actionKey] = null;
                    if (distinctSamples is null) AddCompleteSample(matches, level);
                    else if (!distinctSamples.TryAdd(actionKey, matches) && distinctSamples[actionKey] is { } earlier &&
                        !earlier.OrderBy(s => s.Slot).Select(s => s.ExactChampionId).SequenceEqual(
                            matches.OrderBy(s => s.Slot).Select(s => s.ExactChampionId), StringComparer.OrdinalIgnoreCase))
                        distinctSamples[actionKey] = null; // A conflicting replay copy cannot provide a clean draw.
                }
                else if (!segmented && earlierOfferStatus == "analyzed")
                {
                    // Partial shops can prove an appearance, never an absence or a slot probability.
                    foreach (var card in matches)
                    {
                        var id = card.ExactChampionId!;
                        additionalOffers[id] = additionalOffers.GetValueOrDefault(id) + 1;
                    }
                }
                earlierOfferRolls?.Add(new(input, draw.Seen, matches, sample.Length == SlotsPerShop, level));
            }
            if (!unsupportedMode && (canTrackPrices || milestones.Count > 0))
            {
                var price = draw.Price;
                if (pricedActions is not null)
                {
                    if (!pricedActions.TryGetValue(actionKey, out var priorPrice) || priorPrice == -1)
                        pricedActions[actionKey] = price ?? -1;
                    else if (price is int fee && priorPrice != fee)
                        pricedActions[actionKey] = -2; // Contradictory overlapping copies stay unpriced.
                }
                if (milestones.Count > 0) timeline.Add(new(input, draw.Seen, price, sample));
            }
        }

        if (distinctSamples is not null)
            foreach (var (key, draw) in distinctSamples)
                if (draw is not null) AddCompleteSample(draw, distinctLevels!.GetValueOrDefault(key));

        if (verifiedSet19 && (sampled > 0 || draws.Count > 0 && !unsupportedMode))
        {
            foreach (var target in units.Values)
                if (draws.Count > 0 || TftShopSet19Reference.OrdinaryTier(target.ChampionId) == target.Cost) shownTargets.Add(target.ChampionId);
        }

        // A physical click can appear in more than one chapter; conflicting copies don't count.
        var buys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!unsupportedMode && clip.Metadata?.HasRebasedChapters == false)
        {
            foreach (var click in frames.Where(f => !f.IsXpOnlyUpdate).SelectMany(f => f.Slots)
                .Where(s => s.VerifiedBuyClick is not null && s.Purchased && s.ExactChampionId is not null)
                .GroupBy(s => s.VerifiedBuyClick!.Value.UtcTicks))
            {
                var ids = click.Select(s => s.ExactChampionId!).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                if (ids.Length != 1 || !units.TryGetValue(ids[0], out var unit) || click.Any(s => s.Cost != unit.Cost)) continue;
                shownTargets.Add(unit.ChampionId);
                buys[unit.ChampionId] = buys.GetValueOrDefault(unit.ChampionId) + 1;
            }
        }
        if (prior is not null)
            foreach (var target in prior.Targets.Where(t => t.AcquiredCopies > 0 && units.ContainsKey(t.ChampionId)))
            {
                buys[target.ChampionId] = Math.Max(buys.GetValueOrDefault(target.ChampionId), target.AcquiredCopies!.Value);
                shownTargets.Add(target.ChampionId);
            }
        var earlierOffers = earlierOfferRolls is not null
            ? BuildEarlierOffers(clip, earlierOfferRolls, buttons, units, BuildEqualTierReference)
            : null;
        var result = shownTargets.Select(id => units[id])
            .Select(target => target with
            {
                OfferedCopies = sampled > 0 ? offers.GetValueOrDefault(target.ChampionId) : null,
                AdditionalVisibleCopies = additionalOffers.TryGetValue(target.ChampionId, out var extra) ? extra : null,
                AcquiredCopies = buys.TryGetValue(target.ChampionId, out var n) ? n : null,
                EqualTierReference = BuildEqualTierReference(target, sampled, ordinaryTierSlots),
                EarlierOffer = earlierOffers?.GetValueOrDefault(target.ChampionId),
                TwoStarReroll = !unsupportedMode && milestones.TryGetValue(target.ChampionId, out var milestone)
                    ? SummarizeBefore(milestone, target) : null
            })
            .OrderBy(target => target.Cost).ThenBy(target => target.ChampionId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // A confirmed reroll doesn't require a gold debit, so free draws are included.
        // Unchanged gold does not prove a free roll; disappearance alone does not prove buying.
        // This replay contains neither a trusted patch fingerprint nor per-match shop rules.
        // Do not substitute the running catalog version or pretend its pool is this match's pool.
        var eligibility = unsupportedMode ? "unsupportedRules" : sampled == 0 ? "noCompleteSamples" : "unknownPatch";
        RerollPriceCoverage? coverage = null;
        if (pricedActions is not null)
        {
            var paid = pricedActions.Values.Count(price => price == 2);
            var free = pricedActions.Values.Count(price => price == 0);
            var attempts = segmented ? buttons.Select(CoverageKey).Distinct().Count() : buttons.Length;
            coverage = new(paid, free, pricedActions.Count - paid - free, attempts - pricedActions.Count, paid * 2);
        }
        return new(confirmed, null, sampled, sampled * SlotsPerShop, eligibility, null, result)
        {
            Draws = earlierOfferStatus == "analyzed" ? buttons.Where(b => draws.ContainsKey(b.Index))
                .GroupBy(CoverageKey).Select(PhysicalDraw).OrderBy(d => d.Input).ToArray() : null,
            PlayedChampionIds = played is { Length: > 0 } ? played : null,
            TwoStarAnalysisVersion = 1,
            PriceCoverage = coverage,
            EarlierOfferStatus = earlierOfferStatus,
            CompleteShopLevels = earlierOfferStatus == "analyzed" && sampled > 0 ? sampleLevels : null
        };

        Draw PhysicalDraw(IGrouping<long, ButtonEvidence> group)
        {
            var copies = group.Select(b => draws[b.Index]).ToArray();
            if (copies.Length == 1) return copies[0];
            var best = copies.OrderByDescending(d => d.Level.HasValue && d.Slots.All(id => id != null))
                .ThenByDescending(d => d.Slots.Count(id => id != null)).First();
            var price = pricedActions?.GetValueOrDefault(group.Key, -1);
            // A replay of an input is not an extra shop. Never join slots from
            // different chapters or resolve contradictory observations by order.
            var slots = best.Slots.Select((id, i) => copies.Any(d => d.Slots[i] != null && id != d.Slots[i])
                ? null : id).ToArray();
            return best with
            {
                Price = price is 0 or 2 ? price : null,
                Level = copies.Any(d => d.Level.HasValue && d.Level != best.Level) ? null : best.Level,
                Slots = slots, PassedSlots = null, NextInput = null
            };
        }

        void AddCompleteSample(TftShopReviewer.ObservedSlot[] slots, int? level)
        {
            sampled++;
            if (level is >= 1 and <= 11) sampleLevels[level.Value - 1]++;
            foreach (var card in slots)
            {
                offers[card.ExactChampionId!] = offers.GetValueOrDefault(card.ExactChampionId!) + 1;
                var tier = verifiedSet19 ? TftShopSet19Reference.OrdinaryTier(card.ExactChampionId!) : 0;
                if (tier > 0 && tier == card.Cost) ordinaryTierSlots[tier]++;
            }
        }

        TwoStarReroll SummarizeBefore(Milestone observation, Target target)
        {
            var milestone = observation.Event;
            var start = observation.Start;
            // The feed/log timestamp is when it was seen, not a backdated game
            // clock. Exclude the immediate boundary and any interval crossing it.
            var end = Math.Max(start, milestone.OffsetSeconds - UpgradeBoundarySeconds);
            var firstButton = start + FpsWindowTolerance;
            var available = 0;
            var paid = 0;
            var free = 0;
            var sampleCount = 0;
            var offered = 0;
            var referenceCounts = new int[6];
            foreach (var roll in timeline)
            {
                if (!(roll.Button.Offset >= firstButton && roll.ConfirmedAt + FpsWindowTolerance <= end))
                    continue;
                available++;
                if (roll.Price == 2) paid++;
                if (roll.Price == 0) free++;
                if (roll.Sample.Count != SlotsPerShop) continue;
                sampleCount++;
                foreach (var card in roll.Sample)
                {
                    if (string.Equals(card.ExactChampionId, target.ChampionId, StringComparison.OrdinalIgnoreCase))
                        offered++;
                    var tier = verifiedSet19 ? TftShopSet19Reference.OrdinaryTier(card.ExactChampionId!) : 0;
                    if (tier > 0 && tier == card.Cost) referenceCounts[tier]++;
                }
            }
            var stageEvent = (clip.Events ?? []).Where(item => TftShopReviewer.IsShopStageEvent(item) &&
                    item.OffsetSeconds >= start && item.OffsetSeconds <= end && item.OffsetSeconds + StageMarkerDelaySeconds < milestone.OffsetSeconds)
                .MaxBy(item => item.OffsetSeconds);
            var attempted = LowerBound(buttons, milestone.OffsetSeconds) - LowerBound(buttons, start);
            return new(milestone.OffsetSeconds, start, stageEvent is null ? null : TftShopReviewer.ShopStageName(stageEvent),
                available, paid, free, available - paid - free, attempted - available,
                paid * 2, sampleCount, sampleCount * SlotsPerShop, sampleCount == 0 ? null : offered,
                BuildEqualTierReference(target, sampleCount, referenceCounts));
        }

        EqualTierReference? BuildEqualTierReference(Target target, int sampleCount, int[] tierSlots)
        {
            if (!verifiedSet19 || sampleCount == 0) return null;
            var tier = TftShopSet19Reference.OrdinaryTier(target.ChampionId);
            if (tier == 0 || tier != target.Cost) return null;
            var cohort = TftShopSet19Reference.OrdinaryChampionCount(tier);
            var slots = tierSlots[tier];
            if (cohort == 0 || slots == 0) return null;

            // Conditional scenario only: among the observed *ordinary* same-tier
            // slots, assume an initial equal-weight ordinary roster. No odds table,
            // current pool contents, unlocks or changes in actual play are inferred.
            return new(slots / (double)cohort, slots, cohort, TftShopSet19Reference.CatalogVersion);
        }
    }

    internal static double? LastObservedTwoStar(ClipRecord clip) => clip.Metadata?.HasRebasedChapters == true ? null :
        (clip.Events ?? []).Where(item => double.IsFinite(item.OffsetSeconds) && item.OffsetSeconds > 0 &&
            item.OffsetSeconds < clip.DurationSeconds && TftOwnedUpgradeInterop.ReadNamedTwoStar(item) is not null)
            .Select(item => (double?)item.OffsetSeconds).DefaultIfEmpty(null).Max();

    private static Dictionary<string, Milestone> ReadTwoStarMilestones(ClipRecord clip,
        IReadOnlyList<TftChampionInfo> catalog, Dictionary<string, Target> units)
    {
        var found = new Dictionary<string, Milestone>(StringComparer.OrdinalIgnoreCase);
        if (LastObservedTwoStar(clip) is null || !double.IsFinite(clip.DurationSeconds)) return found;

        var aliases = catalog.Where(row => units.ContainsKey(row.Id) && !string.IsNullOrWhiteSpace(row.Name))
            .GroupBy(row => TftAugmentText.Normalize(row.Name), StringComparer.Ordinal)
            .Where(group => group.Key.Length > 0)
            .ToDictionary(group => group.Key,
                group => group.Select(row => row.Id).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray(),
                StringComparer.Ordinal);
        var chapters = clip.Metadata?.Chapters ?? [];
        var earliest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in (clip.Events ?? []).Where(item => double.IsFinite(item.OffsetSeconds) &&
                     item.OffsetSeconds > 0 && item.OffsetSeconds < clip.DurationSeconds).OrderBy(item => item.OffsetSeconds))
        {
            if (TftOwnedUpgradeInterop.ReadNamedTwoStar(item) is not { } name) continue;
            var id = units.TryGetValue(name.Trim(), out var direct) ? direct.ChampionId :
                aliases.GetValueOrDefault(TftAugmentText.Normalize(name)) is [var unique] ? unique : null;
            if (id is null || !earliest.Add(id)) continue;
            var start = 0d;
            if (chapters.Count > 0)
            {
                var covering = chapters.Where(chapter => double.IsFinite(chapter.StartSeconds) &&
                    double.IsFinite(chapter.EndSeconds) && chapter.StartSeconds >= 0 &&
                    chapter.StartSeconds < item.OffsetSeconds && item.OffsetSeconds < chapter.EndSeconds)
                    .Take(2).ToArray();
                if (covering.Length != 1 || item.OffsetSeconds - covering[0].StartSeconds <= FpsWindowTolerance ||
                    covering[0].EndSeconds - item.OffsetSeconds <= FpsWindowTolerance)
                    continue;
                start = covering[0].StartSeconds;
            }
            found.Add(id, new(item, start));
        }
        return found;
    }

    private static int? VerifyPrice(ButtonEvidence input, TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after, Lazy<PriceEvidenceIndex> evidence,
        double[] stages, double[] edits, ButtonPrice price)
    {
        if (price.Gold is not (0 or 2) || !double.IsFinite(price.ObservedAtSeconds) ||
            price.ObservedAtSeconds >= input.Offset || input.Offset - price.ObservedAtSeconds > .55 ||
            before.LastMatchingVisualOffset is not double last || price.ObservedAtSeconds < before.OffsetSeconds ||
            price.ObservedAtSeconds > last + .001)
            return null;
        // Use the changed shop's own fresh post-action HUD; no missing
        // balance/XP is imputed. An exact button frame can prove the prior HUD.
        if (!after.GoldIsFresh || after.Gold is not int afterGold || !after.XpIsFresh) return null;
        // A zero can already describe the NEXT roll when the HUD has
        // debited this one before the input timestamp. Reject a recent
        // independent balance change, even if the last two readings agree.
        if (price.Gold == 0 && before.GoldIsFresh && before.Gold is int earlier &&
            input.Offset - before.OffsetSeconds <= 1.25 && earlier != afterGold)
            return null;
        double from;
        if (price is { GoldBalance: int preGold, Level: int preLevel, XpCur: int preXp, XpMax: int preMax })
        {
            if (preGold - afterGold != price.Gold || after.Level != preLevel || after.XpCur != preXp || after.XpMax != preMax)
                return null;
            from = price.ObservedAtSeconds;
        }
        else
        {
            var hudBefore = evidence.Value.LastFreshHud(before.OffsetSeconds, input.Offset);
            if (hudBefore is null || input.Offset - hudBefore.OffsetSeconds > .75 ||
                hudBefore.Gold!.Value - afterGold != price.Gold || !hudBefore.XpIsFresh ||
                hudBefore.Level is not int level || after.Level != level || hudBefore.XpCur is not int xp ||
                after.XpCur != xp || hudBefore.XpMax is not int max || after.XpMax != max)
                return null;
            from = Math.Min(hudBefore.OffsetSeconds, price.ObservedAtSeconds);
        }
        var until = after.OffsetSeconds;
        // Only two distinct burst frames justify narrowing the post-input
        // guard. Sparse samples and all chapter boundaries retain 260 ms.
        var hintGuard = after.HasFocusedRerollFrames && after.HasDistinctBurstPair &&
            after.FirstMatchingVisualOffset is double first && first > input.Offset &&
            until > first && until - first <= TftShopReviewer.ShopRerollSampling.BurstSpacing
                ? TftShopReviewer.ShopRerollSampling.FocusTolerance : FpsWindowTolerance;
        // A matching priced button is necessary even with identical gold.
        // Overlapping hints, purchases, phase/cut boundaries all make price unknown.
        if (HasBoundary(stages, from, until + StageMarkerDelaySeconds) ||
            HasBoundary(edits, from, until + FpsWindowTolerance) ||
            !evidence.Value.HasExactlyOneHint(from, until + hintGuard) ||
            evidence.Value.HasPurchase(from, until))
            return null;
        return price.Gold;
    }

    // Built once, on demand, so price checks query only the small relevant
    // intervals instead of rescanning every hint and every slot for each D.
    internal sealed class PriceEvidenceIndex
    {
        private readonly double[] _hints;
        private readonly double[] _purchases;
        private readonly bool _hasUnlocatedPurchase;
        private readonly TftShopReviewer.ObservedShopFrame[] _freshHud;
        private readonly double[]? _orderedHudOffsets;

        internal PriceEvidenceIndex(IReadOnlyList<TftShopReviewer.ObservedShopFrame> frames,
            IReadOnlyList<TftShopActionHint> hints)
        {
            _hints = hints.Select(hint => hint.OffsetSeconds).Where(double.IsFinite).Order().ToArray();
            var purchases = new List<double>();
            var freshHud = new List<TftShopReviewer.ObservedShopFrame>();
            var ordered = true;
            foreach (var frame in frames)
            {
                if (frame.GoldIsFresh && frame.Gold.HasValue && !double.IsNaN(frame.OffsetSeconds))
                {
                    if (freshHud.Count > 0 && freshHud[^1].OffsetSeconds > frame.OffsetSeconds) ordered = false;
                    freshHud.Add(frame);
                }
                foreach (var slot in frame.Slots)
                {
                    if (!slot.Purchased) continue;
                    if (slot.PurchasedAt is not double time) _hasUnlocatedPurchase = true;
                    else if (!double.IsNaN(time)) purchases.Add(time);
                }
            }
            purchases.Sort();
            _purchases = purchases.ToArray();
            _freshHud = freshHud.ToArray();
            _orderedHudOffsets = ordered ? _freshHud.Select(frame => frame.OffsetSeconds).ToArray() : null;
        }

        internal TftShopReviewer.ObservedShopFrame? LastFreshHud(double start, double end)
        {
            if (!(start < end)) return null;
            // The old scan chose last in input order, not maximum time. Keep
            // that behavior for out-of-order feeds and for timestamps that tie.
            if (_orderedHudOffsets is not { } offsets)
                return _freshHud.LastOrDefault(frame => frame.OffsetSeconds >= start && frame.OffsetSeconds < end);
            var last = LowerBound(offsets, end) - 1;
            return last >= 0 && offsets[last] >= start ? _freshHud[last] : null;
        }

        internal bool HasExactlyOneHint(double start, double end)
        {
            if (!(start <= end)) return false;
            var first = LowerBound(_hints, start);
            return first < _hints.Length && _hints[first] <= end &&
                (first + 1 >= _hints.Length || _hints[first + 1] > end);
        }

        internal bool HasPurchase(double start, double end)
        {
            // Missing purchase timestamps previously blocked every interval;
            // a present-but-NaN timestamp never matched a real interval.
            if (_hasUnlocatedPurchase) return true;
            if (!(start <= end)) return false;
            var first = LowerBound(_purchases, start);
            return first < _purchases.Length && _purchases[first] <= end;
        }

        private static int LowerBound(double[] offsets, double value)
        {
            var left = 0;
            var right = offsets.Length;
            while (left < right)
            {
                var center = left + (right - left) / 2;
                if (offsets[center] < value) left = center + 1;
                else right = center;
            }
            return left;
        }
    }

    private static ButtonEvidence? TryMatchButton(TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after, IReadOnlyList<ButtonEvidence> buttons,
        double[] stages, double[] edits)
    {
        var end = after.OffsetSeconds;
        if (!double.IsFinite(end) || before.LastMatchingVisualOffset is not double lastBefore ||
            !double.IsFinite(lastBefore) || lastBefore < before.OffsetSeconds || lastBefore >= end ||
            after.FirstMatchingVisualOffset is not double firstAfter || !double.IsFinite(firstAfter) ||
            firstAfter <= lastBefore || firstAfter >= end ||
            end - lastBefore > MaxGapBetweenVisualsSeconds || stages.Length == 0)
            return null;

        // A denser timestamp window can separate nearby inputs only if both
        // changed-shop frames were actually sampled inside it, with a nearby
        // stable pre-input observation. Fall back to the ordinary 2-fps guard.
        var focused = after.HasFocusedRerollFrames && firstAfter - lastBefore <= .35;
        var tolerance = focused ? TftShopReviewer.ShopRerollSampling.FocusTolerance : FpsWindowTolerance;
        var corroborated = focused && HasCorroboratedChangedCards(before, after);
        // Only the 30 fps retry can supply a distinct pair this close.
        // Require three direct replacements before using its finer clock.
        var dense = corroborated && after.HasDistinctBurstPair && end - firstAfter <= .04 &&
            CompareCorroboratedCards(before, after).Changed >= 3;
        var response = dense ? .50 : FocusedShopResponseSeconds;
        var from = corroborated
            ? Math.Min(lastBefore - tolerance, firstAfter - response) : lastBefore - tolerance;
        var trailingGuard = corroborated && after.HasDistinctBurstPair && end - firstAfter <= TftShopReviewer.ShopRerollSampling.BurstSpacing
            ? TftShopReviewer.ShopRerollSampling.BurstTrailingGuard : tolerance;
        // 25 ms input poll + 17 ms half-frame + timestamp rounding.
        if (dense) trailingGuard = .055;
        var start = Math.Max(before.OffsetSeconds, from);
        var i = LowerBound(buttons, start);
        if (i >= buttons.Count) return null;
        var candidate = buttons[i];
        if (candidate.Offset <= before.OffsetSeconds || candidate.Offset > firstAfter ||
            end - candidate.Offset > MaxInputToVisualSeconds ||
            i + 1 < buttons.Count && buttons[i + 1].Offset <= end + trailingGuard)
            return null;

        // A new round can mimic a manual refresh. Live stage markers may arrive
        // late; never credit a D near that transition or across a stitched cut.
        var stageIndex = Array.BinarySearch(stages, start);
        if (stageIndex >= 0) return null;
        var nextStage = ~stageIndex;
        // A stable post-opening shop must already exist before D and
        // remain visible after it. Never bridge a stage or an edit.
        var anchoredOpening = dense && nextStage > 0 && before.OffsetSeconds >= stages[nextStage - 1] &&
            candidate.Offset - before.OffsetSeconds >= .10 && lastBefore - candidate.Offset >= .15;
        if (nextStage == 0 ||
            (nextStage < stages.Length && stages[nextStage] <= end + StageMarkerDelaySeconds) ||
            (candidate.Offset < lastBefore - tolerance && candidate.Offset - stages[nextStage - 1] <= (anchoredOpening ? .35 : FocusedStageOpeningGuard)) ||
            HasBoundary(edits, start, end + (dense ? trailingGuard : FpsWindowTolerance)))
            return null;

        return candidate;
    }

    private static bool IsFocusedPartialReappearance(TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after)
    {
        if (!after.HasFocusedRerollFrames || after.StartsNewShopObservation ||
            before.LastMatchingVisualOffset is not double last || after.FirstMatchingVisualOffset is not double first ||
            after.LastMatchingVisualOffset is not double end || !(last < first && first < after.OffsetSeconds) ||
            !(first - last <= .21 && end >= after.OffsetSeconds))
            return false;
        var (same, changed) = CompareCorroboratedCards(before, after);
        var complete = after.Slots.Count(card => card.ExactChampionId is not null) >= SlotsPerShop;
        return changed == 0 && same >= (complete ? 4 : 2);
    }

    private static bool HasCorroboratedChangedCards(TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after) => !after.StartsNewShopObservation &&
        CompareCorroboratedCards(before, after).Changed >= 2;

    private static (int Same, int Changed) CompareCorroboratedCards(TftShopReviewer.ObservedShopFrame before,
        TftShopReviewer.ObservedShopFrame after)
    {
        if (before.Slots.Select(card => card.Slot).Distinct().Count() != before.Slots.Count ||
            after.Slots.Select(card => card.Slot).Distinct().Count() != after.Slots.Count) return default;
        // Fuzzy matches, purchased/hidden gaps or a different slot can't establish
        // that the same position kept (or replaced) its prior offer.
        var (same, changed) = (0, 0);
        for (var slot = 1; slot <= SlotsPerShop; slot++)
        {
            if (before.Slots.FirstOrDefault(card => card.Slot == slot) is { ExactChampionId: { } a } &&
                after.Slots.FirstOrDefault(card => card.Slot == slot) is { ExactChampionId: { } b })
            {
                if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) same++;
                else changed++;
            }
        }
        return (same, changed);
    }

    private static bool HasBoundary(double[] boundaries, double start, double end)
    {
        var index = Array.BinarySearch(boundaries, start);
        if (index < 0) index = ~index;
        return index < boundaries.Length && boundaries[index] <= end;
    }

    private static int LowerBound(IReadOnlyList<ButtonEvidence> buttons, double offset)
    {
        var left = 0;
        var right = buttons.Count;
        while (left < right)
        {
            var center = left + (right - left) / 2;
            if (buttons[center].Offset < offset) left = center + 1;
            else right = center;
        }
        return left;
    }

    internal static Draw ImproveDraw(Draw saved, Draw fresh)
    {
        if (saved.Input != fresh.Input || saved.Level.HasValue && fresh.Level.HasValue && saved.Level != fresh.Level ||
            saved.Slots.Length != 5 || fresh.Slots.Length != 5 ||
            saved.Slots.Where((id, i) => id is not null && id != fresh.Slots[i]).Any()) return saved;
        if (saved.Level.HasValue && !fresh.Level.HasValue) return saved;
        if (saved.Level == fresh.Level && saved.Slots.SequenceEqual(fresh.Slots) &&
            (saved.Price.HasValue || !fresh.Price.HasValue) &&
            (saved.Gold.HasValue || !fresh.Gold.HasValue)) return saved;
        return fresh with
        {
            Price = saved.Price ?? fresh.Price, Gold = saved.Gold ?? fresh.Gold,
            PassedSlots = saved.PassedSlots, NextInput = saved.NextInput,
            Stage = saved.Stage, Segment = saved.Segment, Source = "refined"
        };
    }

    // Only bridge one unreadable level between two identical, fresh XP readings.
    // Never borrow the stage-end level or reconstruct a card from the next draw.
    private static int? BracketedLevel(IReadOnlyList<TftShopReviewer.ObservedShopFrame> frames, int index,
        double[] stages, double[] edits)
    {
        if (index == 0 || index + 1 >= frames.Count) return null;
        var left = frames[index - 1];
        var current = frames[index];
        var right = frames[index + 1];
        if (!(left.OffsetSeconds < current.OffsetSeconds && current.OffsetSeconds < right.OffsetSeconds &&
              right.OffsetSeconds - left.OffsetSeconds <= MaxGapBetweenVisualsSeconds) ||
            current.StartsNewShopObservation || right.StartsNewShopObservation ||
            !left.XpIsFresh || !right.XpIsFresh || left.Level is not (>= 1 and <= 11) ||
            left.Level != right.Level || left.XpCur is not >= 0 || left.XpMax is not > 0 ||
            left.XpCur >= left.XpMax || left.XpCur != right.XpCur || left.XpMax != right.XpMax ||
            current.XpCur is not null && current.XpCur != left.XpCur ||
            current.XpMax is not null && current.XpMax != left.XpMax) return null;
        bool Crosses(double time) => time >= left.OffsetSeconds && time <= right.OffsetSeconds;
        return stages.Any(Crosses) || edits.Any(Crosses) ? null : left.Level;
    }

    private static TftShopReviewer.ObservedSlot[] ReadVerifiedSlots(TftShopReviewer.ObservedShopFrame shop,
        IReadOnlyDictionary<string, Target> units)
    {
        bool HasIdentity(TftShopReviewer.ObservedSlot card) => card.Slot is >= 1 and <= SlotsPerShop &&
            card.ExactChampionId is { } id && units.GetValueOrDefault(id)?.Cost == card.Cost;

        if (shop.Slots.Any(card => card.Slot is < 1 or > SlotsPerShop) ||
            shop.Slots.Select(card => card.Slot).Distinct().Count() != shop.Slots.Count)
            return [];
        var exact = shop.Slots.Where(HasIdentity).ToArray();
        if (shop.RecoveredDisplaySlots is not { Count: > 0 } && shop.OriginalOffers is not { Count: > 0 })
            return exact;
        var supplemental = (shop.RecoveredDisplaySlots ?? []).Concat(shop.OriginalOffers ?? []);
        return exact.Concat(supplemental.Where(card => (card.SameShopOcrConfirmed || card.PortraitConfirmed) && !card.Purchased &&
                card.PurchasedAt is null && card.VerifiedBuyClick is null && HasIdentity(card) &&
                exact.All(original => original.Slot != card.Slot))
            .GroupBy(card => card.Slot)
            .Where(group => group.Count() == 1)
            .Select(group => group.First())).ToArray();
    }

    private static Dictionary<string, Target> BuildIdentities(IReadOnlyList<TftChampionInfo> fullCatalog)
    {
        var targets = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in fullCatalog.Where(champion => !string.IsNullOrWhiteSpace(champion.Id))
                     .GroupBy(champion => champion.Id, StringComparer.OrdinalIgnoreCase))
        {
            var costs = family.Select(champion => champion.Cost).Distinct().ToArray();
            if (costs.Length != 1 || costs[0] is < 1 or > 7) continue;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in family.Where(champion => !string.IsNullOrWhiteSpace(champion.Name) &&
                         champion.Locale is "zh_TW" or "zh_CN" or "en_US"))
                names.TryAdd(name.Locale, name.Name);
            var preferred = names.GetValueOrDefault("en_US") ?? names.Values.FirstOrDefault();
            if (preferred is null) continue;
            targets.Add(family.Key, new(family.Key, preferred, names, costs[0], null));
        }
        return targets;
    }
}
