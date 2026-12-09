using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerExactSearchTests
{
    [Fact]
    public void RanksLateThreeChangeSolutionsWithoutTheOldCutoff()
    {
        var original = Enumerable.Range(0, 9).Select(i => Unit($"A{i}", [0, 1, 2, 3, 4, 5])).ToArray();
        var distractors = Enumerable.Range(0, 76).Select(i => Unit($"Decoy{i:D2}", [0])).ToArray();
        var needed = new[] { Unit("ZZ6", [6], 7), Unit("ZZ7", [7], 7), Unit("ZZ8", [8], 7) };
        var catalog = new TftPlanCatalog([.. original, .. distractors, .. needed], Traits(9), []);

        var provisional = TftSmitchPlannerLogic.Find(catalog, original, default, budget: 400_000);
        Assert.Equal(TftPlanOutcome.Incomplete, provisional.Outcome);
        Assert.Equal("budget", TftSmitchPlannerExtension.ResultState(provisional, live: true));
        var complete = TftSmitchPlannerLogic.Find(catalog, original, default);
        Assert.Equal(TftPlanOutcome.Solved, complete.Outcome);
        Assert.Equal(3, complete.Options.Length);
        Assert.All(complete.Options, option =>
        {
            Assert.Equal(needed, option.Added);
            Assert.Equal(3, option.Removed.Length);
            Assert.Equal(9, option.Traits.Length);
        });
    }

    [Fact]
    public void FourChangesAreNowSearchedAndFiveChangesAreNot()
    {
        var original = Enumerable.Range(0, 9).Select(i => Unit($"A{i}", [0, 1, 2, 3, 4])).ToArray();
        var needed = Enumerable.Range(5, 4).Select(i => Unit($"Z{i}", [i])).ToArray();
        var catalog = new TftPlanCatalog([.. original, .. needed], Traits(9), []);
        var three = TftSmitchPlannerLogic.Find(catalog, original, default, maxChanges: 3);
        Assert.Equal(TftPlanOutcome.NoSolution, three.Outcome);
        var four = TftSmitchPlannerLogic.Find(catalog, original, default);
        Assert.Equal(TftPlanOutcome.Solved, four.Outcome);
        Assert.All(four.Options, o => { Assert.Equal(4, o.ChangeCount); Assert.Equal(needed, o.Added); });

        original = original.Select(u => u with { Traits = [0, 1, 2, 3] }).ToArray();
        needed = [Unit("Z4", [4]), .. needed];
        catalog = catalog with { Units = [.. original, .. needed] };
        var five = TftSmitchPlannerLogic.Find(catalog, original, default, maxChanges: 9);
        Assert.Equal(TftPlanOutcome.NoSolution, five.Outcome);
        Assert.Empty(five.Options);
        Assert.Equal("none", TftSmitchPlannerExtension.ResultState(five, live: true));
        var witnessBeyondCap = original[..4].Concat(needed).ToArray();
        Assert.Equal(9, Active(witnessBeyondCap, catalog));
        Assert.Equal(5, Changes(original, witnessBeyondCap));
    }

    [Fact]
    public void ZeroChangesUnsupportedRulesCanceledAndTargetRemovalHaveDifferentOutcomes()
    {
        var lucky = Unit("A", [0, 1, 2, 3, 4, 5, 6, 7, 8]);
        var target = Unit("Smeech", [0], 7);
        var catalog = new TftPlanCatalog([lucky, target], Traits(9), []);
        var already = TftSmitchPlannerLogic.Find(catalog, [lucky], default);
        Assert.Equal(TftPlanOutcome.AlreadyQualifies, already.Outcome);
        Assert.Equal("already", TftSmitchPlannerExtension.ResultState(already, live: true));
        var targetRemoved = TftSmitchPlannerLogic.Find(catalog, [lucky, target], default);
        Assert.Equal(TftPlanOutcome.Solved, targetRemoved.Outcome);
        Assert.Equal(target, Assert.Single(Assert.Single(targetRemoved.Options).Removed));
        Assert.Equal(TftPlanOutcome.NoSolution, TftSmitchPlannerLogic.Find(catalog, [lucky, target], default, maxChanges: 0).Outcome);

        var unsupported = TftSmitchPlannerLogic.Find(catalog with { Traits = Traits(65) }, [lucky], default);
        Assert.Equal(TftPlanOutcome.Unsupported, unsupported.Outcome);
        Assert.Equal("invalidFacts", TftSmitchPlannerExtension.ResultState(unsupported, live: true));
        var invalidTraitIndex = Unit("Oversized", [9]);
        Assert.Equal(TftPlanOutcome.Unsupported, TftSmitchPlannerLogic.Find(catalog, [invalidTraitIndex], default).Outcome);
        Assert.Throws<OperationCanceledException>(() =>
            TftSmitchPlannerLogic.Find(catalog, [lucky], new CancellationToken(canceled: true)));
    }

    [Fact]
    public void DistinguishesOneTwoAndThreeContributorBreakpoints()
    {
        TftPlanUnit anchor = Unit("Anchor", [2]);
        TftPlanUnit a = Unit("A", [0, 1, 2]);
        TftPlanUnit b = Unit("B", [1, 2]);
        TftPlanUnit c = Unit("C", [2]);
        var catalog = new TftPlanCatalog([anchor, a, b, c],
            [new("One", "One", 1), new("Two", "Two", 2), new("Three", "Three", 4)], []);
        var two = TftSmitchPlannerLogic.Find(catalog, [anchor], default, required: 3, level: 4, maxChanges: 2);
        Assert.Equal(TftPlanOutcome.NoSolution, two.Outcome);
        var three = TftSmitchPlannerLogic.Find(catalog, [anchor], default, required: 3, level: 4);
        Assert.Equal(new[] { a, b, c }, Assert.Single(three.Options).Added);
    }

    [Fact]
    public void MeetInTheMiddleFindsFourLateStockMembersAndRespectsASingleFourthContributor()
    {
        var original = Enumerable.Range(0, 9).Select(i => Unit($"A{i:D2}", [0, 1, 2, 3, 4])).ToArray();
        var distractors = Enumerable.Range(0, 76).Select(i => Unit($"Decoy{i:D2}", [0])).ToArray();
        var needed = Enumerable.Range(5, 4).Select(i => Unit($"ZZ{i}", [i, 9], 7)).ToArray();
        var traits = Traits(10);
        traits[9] = traits[9] with { MinUnits = 4 };
        var catalog = new TftPlanCatalog([.. original, .. distractors, .. needed], traits, []);
        var incomplete = TftSmitchPlannerLogic.Find(catalog, original, default, budget: 400_000, required: 10);
        Assert.Equal(TftPlanOutcome.Incomplete, incomplete.Outcome);
        var result = TftSmitchPlannerLogic.Find(catalog, original, default, required: 10);
        Assert.Equal(TftPlanOutcome.Solved, result.Outcome);
        Assert.All(result.Options, o =>
        {
            Assert.Equal(4, o.ChangeCount);
            Assert.Equal(needed, o.Added);
            Assert.Equal(10, o.Traits.Length);
        });
        Assert.Throws<OperationCanceledException>(() => TftSmitchPlannerLogic.Find(catalog, original, new(true), required: 10));
    }

    [Fact]
    public void BundledRosterProducesAnActualFourChangePlanWithVerifiedComparisons()
    {
        var now = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        var catalog = TftSmitchPlannerBundledRules.At(now)!;
        const string synthetic = "024414124474354154224303f743f000TFTSet19";
        var input = TftSmitchPlannerLocalInput.ReadBundledHotkey(() => synthetic, () => true,
            new TftSmitchPlannerClipboardSession(), false, now).Input!;
        Assert.Same(catalog, input.Catalog);
        Assert.Equal(TftPlanOutcome.NoSolution, TftSmitchPlannerLogic.Find(catalog, input.Units, default, maxChanges: 3).Outcome);
        var exact = TftSmitchPlannerLogic.Find(catalog, input.Units, default);
        Assert.Equal(TftPlanOutcome.Solved, exact.Outcome);
        Assert.All(exact.Options, o => Assert.Equal(4, o.ChangeCount));
        Assert.Contains(exact.Options[0].TraitChanges, c => c.ActiveOnBoth);
        Assert.Contains(exact.Options[0].TraitChanges, c => c.SharedBySwaps);
    }

    [Fact]
    public void MatchesAnIndependentWholeBoardOracleAcrossRandomThresholdsAndSlotConstraints()
    {
        // The oracle enumerates whole final boards, not removal/addition combinations or bitsets.
        var rng = new Random(69713);
        for (var i = 0; i < 350; i++)
        {
            var traitCount = rng.Next(1, 9);
            var traits = Traits(traitCount).Select(t => t with { MinUnits = rng.Next(1, 5) }).ToArray();
            var keys = new[] { "A", "B", "C", "D", "E", "F", "G", "AkaliKDA", "AkaliTrueDamage", "Sona", "Smeech" };
            var all = keys.Select(k => Unit(k, Enumerable.Range(0, traitCount).Where(_ => rng.Next(3) == 0).ToArray(),
                rng.Next(1, 6), rng.Next(4) == 0 ? 2 : 1, rng.Next(6) == 0)).ToArray();
            var original = all.OrderBy(_ => rng.Next()).Take(rng.Next(1, 10)).ToArray();
            var level = rng.Next(3, 10);
            var required = rng.Next(1, traitCount + 1);
            var catalog = new TftPlanCatalog(all, traits, []);
            var (distance, price) = Oracle(all, original, catalog, level, required);
            var actual = TftSmitchPlannerLogic.Find(catalog, original, default, required: required, level: level);
            Assert.Equal(distance switch
            {
                0 => TftPlanOutcome.AlreadyQualifies,
                < int.MaxValue => TftPlanOutcome.Solved,
                _ => TftPlanOutcome.NoSolution,
            }, actual.Outcome);
            if (distance == int.MaxValue) { Assert.Empty(actual.Options); continue; }
            Assert.InRange(actual.Options.Length, 1, 3);
            Assert.Equal(price, actual.Options[0].Added.Sum(a => a.Cost));
            Assert.All(actual.Options, option =>
            {
                Assert.Equal(distance, Changes(original, option.Units));
                Assert.Equal(distance, Math.Max(option.Added.Length, option.Removed.Length));
                Assert.InRange(option.Units.Sum(u => u.Slots), 1, level);
                Assert.Equal(Active(option.Units, catalog), option.Traits.Length);
                Assert.True(option.Traits.Length >= required);
                Assert.DoesNotContain(option.Units, u => u.Key is "Sona" or "Smeech");
                Assert.True(option.Units.Count(u => u.Key is "AkaliKDA" or "AkaliTrueDamage") <= 1);
                Assert.DoesNotContain(option.Added, u => u.Locked);
            });
        }
    }

    private static (int Distance, int Price) Oracle(TftPlanUnit[] pool, TftPlanUnit[] original, TftPlanCatalog catalog, int level, int goal)
    {
        var distance = int.MaxValue;
        var price = int.MaxValue;
        for (var subset = 1; subset < (1 << pool.Length); subset++)
        {
            var board = pool.Where((u, i) => (subset & (1 << i)) != 0).ToArray();
            if (board.Any(u => u.Key is "Smeech" or "Sona") || board.Sum(u => u.Slots) > level ||
                board.Count(u => u.Key is "AkaliKDA" or "AkaliTrueDamage") > 1 ||
                board.Any(u => u.Locked && !original.Contains(u))) continue;
            var edits = Changes(original, board);
            if (edits > 4 || edits > distance || Active(board, catalog) < goal) continue;
            var cost = board.Except(original).Sum(u => u.Cost);
            if (edits < distance || cost < price) { distance = edits; price = cost; }
        }
        return (distance, price);
    }

    private static int Active(TftPlanUnit[] board, TftPlanCatalog catalog) =>
        catalog.Traits.Where((trait, i) => board.Count(u => u.Traits.Contains(i)) >= trait.MinUnits).Count();
    private static int Changes(TftPlanUnit[] old, TftPlanUnit[] next) => Math.Max(old.Except(next).Count(), next.Except(old).Count());
    private static TftPlanTrait[] Traits(int count) =>
        Enumerable.Range(0, count).Select(i => new TftPlanTrait($"Trait {i}", $"Trait {i}", 1)).ToArray();
    private static TftPlanUnit Unit(string name, int[] traits, int cost = 1, int slots = 1, bool locked = false) =>
        new(name, name, name, cost, slots, locked, traits);
}
