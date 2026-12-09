using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerDisplayGroupsTests
{
    // Eight active traits on the synthetic starting board. Each Heartsteel
    // choice activates the same ninth trait; only Sett adds a Frontman.
    private static readonly TftPlanTrait[] Traits =
    [
        new("Heartsteel", "心鋼之聲", 3) { Key = "Heartsteel" },
        new("Frontman", "主唱", 2) { Key = "Frontman" },
        .. Enumerable.Range(2, 8).Select(i => new TftPlanTrait($"Trait{i}", $"羈絆{i}", 1) { Key = $"Trait{i}" })
    ];
    private static readonly TftPlanUnit Kayn = Unit("Kayn", 0), Ezreal = Unit("Ezreal", 0), Sett = Unit("Sett", 0, 1);
    private static readonly TftPlanUnit[] Starting =
        [Unit("H1", 0), Unit("H2", 0), Unit("F1", 1, 2, 3, 4), Unit("F2", 1, 5, 6, 7, 8)];

    private static TftPlanUnit Unit(string key, params int[] traits) => new(key, key, key, 1, 1, false, traits);

    private static TftPlanOption Plan(TftPlanUnit[] original, TftPlanUnit[] add, params TftPlanUnit[] remove)
    {
        var result = original.Except(remove).Concat(add).ToArray();
        var catalog = new TftPlanCatalog(original.Concat(add).ToArray(), Traits, []);
        var changes = TftSmitchPlannerTraitChanges.Read(catalog, original, result, add, remove);
        return new(result, add, remove, changes.Where(c => c.AfterCount >= c.Trait.MinUnits).Select(c => c.Trait).ToArray())
        {
            TraitChanges = changes
        };
    }

    [Fact]
    public void SingleHeartsteelSlotIsOneGroupButSettStillOwnsHisSecondaryFrontmanGain()
    {
        TftPlanOption[] options = [Plan(Starting, [Kayn]), Plan(Starting, [Sett]), Plan(Starting, [Ezreal])];
        var originals = options.ToArray();
        var originalAdds = options.Select(o => o.Added).ToArray();
        var evidence = options.Select(o => o.TraitChanges).ToArray();

        var group = Assert.Single(TftSmitchPlannerDisplayGroups.Build(options));

        Assert.Equal(new[] { 0, 1, 2 }, group.OptionIndices);
        Assert.Empty(group.FixedAdded);
        Assert.Empty(group.Removed);
        Assert.Equal(new[] { "Kayn", "Sett", "Ezreal" }, group.OptionIndices.Select(i => Assert.Single(options[i].Added).Key));
        Assert.Equal(new[] { 2, 3, 2 }, group.OptionIndices.Select(i => options[i].TraitChanges.Single(c => c.Trait.Key == "Frontman").AfterCount));
        for (var i = 0; i < options.Length; i++)
        {
            Assert.Same(originals[i], options[i]);
            Assert.Same(originalAdds[i], options[i].Added);
            Assert.Same(evidence[i], options[i].TraitChanges);
            var gain = Assert.Single(options[i].TraitChanges, c => c.NewlyActive);
            Assert.Equal("Heartsteel", gain.Trait.Key);
            Assert.Equal(9, options[i].Traits.Length);
        }
    }

    [Theory]
    [InlineData(false)] // Frontman falls below its threshold.
    [InlineData(true)]  // Still active in both results, but dropped 3 -> 2 in only one.
    public void LossOrReductionIsNotAdvertisedAsAnInterchangeableChoice(bool retained)
    {
        var outgoing = Unit("Out", 1);
        TftPlanUnit[] initial = retained ? [.. Starting, outgoing]
            : [.. Starting.Where(u => u.Key != "F1"), Unit("Other", 2, 3, 4, 9), outgoing];
        var kayn = Plan(initial, [Kayn], outgoing);
        var sett = Plan(initial, [Sett], outgoing);
        var change = kayn.TraitChanges.Single(c => c.Trait.Key == "Frontman");
        Assert.Equal(!retained, change.Lost);
        Assert.True(change.AfterCount < change.BeforeCount);
        Assert.True(sett.TraitChanges.Single(c => c.Trait.Key == "Frontman").ActiveOnBoth);

        var groups = TftSmitchPlannerDisplayGroups.Build([kayn, sett]);
        Assert.Equal(2, groups.Length);
        Assert.All(groups, g => Assert.Single(g.OptionIndices));
    }

    [Fact]
    public void SharesOnlyTheSameProvenSlotAndNeverInventsIndependentCombinations()
    {
        TftPlanUnit a = Unit("A"), b = Unit("B", 0), c = Unit("C", 0), d = Unit("D");
        TftPlanUnit outgoing1 = Unit("Out1"), outgoing2 = Unit("Out2");
        TftPlanUnit[] initial = [.. Starting, outgoing1, outgoing2];
        var options = new[]
        {
            Plan(initial, [a, b], outgoing1, outgoing2),
            Plan(initial, [c, a], outgoing1, outgoing2),
            Plan(initial, [d, b], outgoing1, outgoing2)
        };
        var groups = TftSmitchPlannerDisplayGroups.Build(options);
        Assert.Equal(2, groups.Length);
        var pair = Assert.Single(groups, g => g.OptionIndices.Length == 2);
        Assert.Contains(0, pair.OptionIndices);
        var fixedUnit = Assert.Single(pair.FixedAdded);
        Assert.All(pair.OptionIndices, i => Assert.Contains(fixedUnit, options[i].Added));
        Assert.Equal(new[] { "Out1", "Out2" }, pair.Removed.Select(u => u.Key).Order());
        Assert.Equal(new[] { 0, 1, 2 }, groups.SelectMany(g => g.OptionIndices).Order());
        Assert.DoesNotContain(groups, g => g.OptionIndices.Contains(1) && g.OptionIndices.Contains(2));
    }

    [Fact]
    public void NeverMergesDifferentRemovalsOrIncompleteEvidenceAndKeepsOriginalRankIndices()
    {
        TftPlanUnit outA = Unit("OutA"), outB = Unit("OutB");
        TftPlanUnit[] initial = [.. Starting, outA, outB];
        var anchor = Plan(initial, [Kayn], outA);
        var differentRemoval = Plan(initial, [Sett], outB);
        var later = Plan(initial, [Ezreal], outA);
        var absent = later with { TraitChanges = [] };
        var missingActiveRow = later with { TraitChanges = later.TraitChanges.Where(c => c.Trait.Key != "Frontman").ToArray() };
        var unknown = later with { TraitChanges = later.TraitChanges.Select(c => c with { BeforeCount = null }).ToArray() };
        var groups = TftSmitchPlannerDisplayGroups.Build([anchor, differentRemoval, later, absent, missingActiveRow, unknown]);

        Assert.Equal(5, groups.Length);
        var pair = Assert.Single(groups, g => g.OptionIndices.Length > 1);
        Assert.Equal(new[] { 0, 2 }, pair.OptionIndices);
        Assert.Same(outA, Assert.Single(pair.Removed));
        Assert.Equal(Enumerable.Range(0, 6), groups.SelectMany(g => g.OptionIndices).Order());
    }
}
