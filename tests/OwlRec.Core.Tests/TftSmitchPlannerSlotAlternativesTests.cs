using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerSlotAlternativesTests
{
    private static readonly TftPlanTrait[] Traits =
    [
        new("Heartsteel", "Heartsteel", 3) { Key = "Heartsteel" },
        new("Frontman", "Frontman", 2) { Key = "Frontman" },
        .. Enumerable.Range(2, 7).Select(i => Trait($"Base{i}")),
        Trait("UnrelatedUnlock")
    ];

    [Fact]
    public void PinnedSet19LineupCanFillOneOpenSlotWithAllFiveObtainableHeartsteelUnits()
    {
        var now = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        var catalog = TftSmitchPlannerBundledRules.At(now)!;
        string[] keys = ["Annie", "Ekko", "Galio", "Lucian", "Mel", "Neeko", "Shyvana", "Yunara"];
        var ids = keys.Select(key => catalog.Codes.OrderBy(entry => entry.Key)
            .First(pair => pair.Value.Length == 1 && pair.Value[0].Key == key).Key);
        var code = $"02{string.Concat(ids.Select(id => id.ToString("x3")))}000000TFTSet19";
        var initial = TftSmitchPlannerLocalInput.ReadBundledHotkey(() => code, () => true,
            new TftSmitchPlannerClipboardSession(), false, now);
        var input = Assert.IsType<TftSmitchPlannerLocalInput.PlanInput>(initial.Input);
        var plan = TftSmitchPlannerLogic.Find(input.Catalog, input.Units, default);
        var options = plan.DisplayOptions;
        var group = Assert.Single(TftSmitchPlannerDisplayGroups.Build(options),
            g => g.OptionIndices.Any(i => options[i].TraitChanges.Any(change => change.NewlyActive && change.Trait.Key == "Heartsteel")));
        Assert.Empty(group.Removed);
        Assert.Equal(new[] { "Ezreal", "KSante", "Kayn", "Sett", "Yone" },
            group.OptionIndices.Select(i => Added(options[i]).Key).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { 1, 1, 2, 3, 4 }, group.OptionIndices.Select(i => Added(options[i]).Cost));
        Assert.All(group.OptionIndices, i =>
        {
            Assert.Equal(1, options[i].ChangeCount);
            Assert.Equal(9, options[i].Units.Sum(unit => unit.Slots));
            Assert.Equal(9, CountActive(options[i].Units, input.Catalog.Traits));
        });
    }

    [Fact]
    public void MakesAllFiveVerifiedHeartsteelSwapsVisibleWithoutChangingTopThree()
    {
        var original = FullBoard();
        var cheap = Unit("Cheap", [0]);
        var cheaperSecondary = Unit("CheapSecondary", [0, 1]);
        var middle = Unit("Middle", [0], cost: 2);
        var expensive = Unit("Expensive", [0], cost: 4);
        var expensiveSecondary = Unit("ExpensiveSecondary", [0, 1], cost: 5);
        var plan = Search(original, cheap, cheaperSecondary, middle, expensive, expensiveSecondary);

        Assert.Equal(TftPlanOutcome.Solved, plan.Outcome);
        Assert.Equal(new[] { cheap, cheaperSecondary, middle }, plan.Options.Select(Added));
        Assert.Equal(new[] { expensive, expensiveSecondary }, plan.VerifiedSlotAlternatives.Select(Added));
        Assert.Equal(5, plan.DisplayOptions.Length);
        for (var i = 0; i < plan.Options.Length; i++) Assert.Same(plan.Options[i], plan.DisplayOptions[i]);
        Assert.Equal(5, plan.DisplayOptions.Select(Added).Select(unit => unit.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.All(plan.DisplayOptions, option =>
        {
            Assert.Equal("Out", Assert.Single(option.Removed).Key);
            Assert.Equal(5, option.Units.Sum(unit => unit.Slots));
            Assert.Equal(9, CountActive(option.Units, Traits));
            Assert.Equal("Heartsteel", Assert.Single(option.TraitChanges, c => c.NewlyActive).Trait.Key);
            Assert.Equal(9, option.Traits.Length);
        });

        var group = Assert.Single(TftSmitchPlannerDisplayGroups.Build(plan.DisplayOptions));
        Assert.Equal(Enumerable.Range(0, 5), group.OptionIndices);
        Assert.Equal(new[] { 2, 3, 2, 2, 3 }, group.OptionIndices
            .Select(i => Frontman(plan.DisplayOptions[i]).AfterCount));
    }

    [Fact]
    public void NeverShowsUnbuyableExistingBannedOverCapacityOrAlternateAkali()
    {
        var original = FullBoard(firstFrontmanKey: "AkaliKDA");
        var legal = Enumerable.Range(1, 5).Select(i => Unit($"Legal{i}", [0], cost: i + 1)).ToArray();
        TftPlanUnit[] excluded =
        [
            Unit("Locked", [0], locked: true), Unit("Sona", [0]), Unit("Smeech", [0]),
            Unit("AkaliTrueDamage", [0]), Unit("TwoSlots", [0], slots: 2)
        ];
        // Every excluded piece would otherwise activate Heartsteel on the remaining board.
        var remaining = original.Where(unit => unit.Key != "Out").ToArray();
        Assert.All(excluded, unit => Assert.Equal(9, CountActive([.. remaining, unit], Traits)));

        var result = Search(original, [..legal, ..excluded]);

        Assert.Equal(5, result.DisplayOptions.Length);
        Assert.Equal(2, result.VerifiedSlotAlternatives.Length);
        Assert.Equal(legal.Select(unit => unit.Key), result.DisplayOptions.Select(Added).Select(unit => unit.Key));
        Assert.All(result.DisplayOptions, option =>
        {
            Assert.All(original.Where(unit => unit.Key != "Out"),
                unit => Assert.Single(option.Units, actual => actual.Key == unit.Key));
            Assert.DoesNotContain(Added(option).Key, original.Select(unit => unit.Key));
            Assert.Single(option.Units, unit => unit.Key is "AkaliKDA" or "AkaliTrueDamage");
            Assert.Equal(5, option.Units.Sum(unit => unit.Slots));
        });
    }

    [Fact]
    public void DoesNotAppendADifferentUnlockOrAnAlreadyActiveTraitReduction()
    {
        var original = FullBoard(outgoingTraits: [1]);
        var sameGoal = new[]
        {
            Unit("A", [0, 1]), Unit("B", [0, 1]), Unit("C", [0, 1]), Unit("VerifiedFourth", [0, 1], cost: 2)
        };
        var reducesStillActive = Unit("KeepsFrontmanButDropsThreeToTwo", [0], cost: 3);
        var differentGain = Unit("UnlocksExtraTrait", [0, 1, 9], cost: 4);
        var remaining = original.Where(unit => unit.Key != "Out").ToArray();
        Assert.Equal(9, CountActive([.. remaining, reducesStillActive], Traits));
        Assert.Equal(10, CountActive([.. remaining, differentGain], Traits));

        var plan = Search(original, [..sameGoal, reducesStillActive, differentGain]);

        Assert.Equal(TftPlanOutcome.Solved, plan.Outcome);
        Assert.Equal(sameGoal, plan.DisplayOptions.Select(Added));
        Assert.Same(sameGoal[^1], Added(Assert.Single(plan.VerifiedSlotAlternatives)));
        Assert.All(plan.DisplayOptions, option =>
        {
            Assert.Equal(3, Frontman(option).BeforeCount);
            Assert.Equal(3, Frontman(option).AfterCount);
        });
    }

    [Fact]
    public void LeavesMultiEditAndIncompletePlansUnexpanded()
    {
        var original = new[] { Unit("Base", [0]), Unit("Fill", []), Unit("Flex", []) };
        var pool = new[]
        {
            Unit("A", [1]), Unit("B", [1]), Unit("C", [1]),
            Unit("D", [2]), Unit("E", [2]), Unit("F", [2])
        };
        var catalog = new TftPlanCatalog([..original, ..pool], [Trait("Base"), Trait("First"), Trait("Second")], []);
        var multi = TftSmitchPlannerLogic.Find(catalog, original, default, required: 3, level: 3);
        Assert.Equal(TftPlanOutcome.Solved, multi.Outcome);
        Assert.Equal(3, multi.Options.Length);
        Assert.All(multi.Options, option => Assert.Equal(2, option.ChangeCount));
        Assert.Empty(multi.VerifiedSlotAlternatives);
        Assert.Equal(multi.Options, multi.DisplayOptions);

        var oneOriginal = FullBoard()[..4]; // A vacancy yields feasible additions before complete enumeration.
        var onePool = Enumerable.Range(0, 8).Select(i => Unit($"Candidate{i}", [0])).ToArray();
        var oneCatalog = new TftPlanCatalog([..oneOriginal, ..onePool], Traits, []);
        var incomplete = Enumerable.Range(1, 128)
            .Select(budget => TftSmitchPlannerLogic.Find(oneCatalog, oneOriginal, default, budget: budget, level: 5))
            .FirstOrDefault(plan => plan.Outcome == TftPlanOutcome.Incomplete && plan.Options.Length > 0);
        Assert.NotNull(incomplete);
        Assert.All(incomplete.Options, option => Assert.Equal(1, option.ChangeCount));
        Assert.Empty(incomplete.VerifiedSlotAlternatives);
        Assert.Equal(incomplete.Options, incomplete.DisplayOptions);
    }

    [Fact]
    public void RejectsDuplicateRosterKeysWithoutPublishingAnyAlternatives()
    {
        var original = FullBoard();
        var duplicateA = Unit("SharedIdentity", [0]);
        var duplicateB = Unit("SharedIdentity", [0, 1], cost: 2);
        var plan = Search(original, duplicateA, duplicateB);
        Assert.Equal(TftPlanOutcome.Unsupported, plan.Outcome);
        Assert.Empty(plan.Options);
        Assert.Empty(plan.VerifiedSlotAlternatives);
        Assert.Empty(plan.DisplayOptions);
    }

    private static TftPlanUnit[] FullBoard(string firstFrontmanKey = "FirstFrontman", int[]? outgoingTraits = null) =>
        [
            Unit("HeartOne", [0]), Unit("HeartTwo", [0]), Unit(firstFrontmanKey, [1, 2, 3, 4, 5]),
            Unit("SecondFrontman", [1, 6, 7, 8]), Unit("Out", outgoingTraits ?? [])
        ];

    private static TftPlanSearch Search(TftPlanUnit[] original, params TftPlanUnit[] pool) =>
        TftSmitchPlannerLogic.Find(new TftPlanCatalog([..original, ..pool], Traits, []), original, default, level: 5);

    private static TftPlanUnit Added(TftPlanOption option) => Assert.Single(option.Added);
    private static TftPlanTraitChange Frontman(TftPlanOption option) =>
        Assert.Single(option.TraitChanges, c => c.Trait.Key == "Frontman");
    private static TftPlanTrait Trait(string key) => new(key, key, 1) { Key = key };
    private static TftPlanUnit Unit(string key, int[] traits, int cost = 1, int slots = 1, bool locked = false) =>
        new(key, key, key, cost, slots, locked, traits);
    private static int CountActive(TftPlanUnit[] board, TftPlanTrait[] traits) =>
        traits.Where((trait, i) => board.Count(unit => unit.Traits.Contains(i)) >= trait.MinUnits).Count();
}
