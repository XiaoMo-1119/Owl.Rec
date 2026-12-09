using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerTraitChangesTests
{
    private static TftPlanUnit U(string key, params int[] traits) => new(key, key, key, 1, 1, false, traits);
    private static TftPlanTrait T(string name, int threshold) => new(name, name, threshold);

    [Fact]
    public void SameTraitMembershipIsDistinctFromActivationAndCountsCanFall()
    {
        var stable = U("Stable", 0, 1);
        var other = U("Other", 0, 1, 2);
        var swapOut = U("Out", 0, 1, 2);
        var swapIn = U("In", 0, 2);
        var filler = U("Filler", 3);
        var activate = U("New", 3);
        var catalog = new TftPlanCatalog([stable, other, swapOut, swapIn, filler, activate],
            [T("Retained", 2), T("Lost", 3), T("OnlyMembership", 4), T("New", 2)], []);
        var changes = TftSmitchPlannerTraitChanges.Read(catalog, [stable, other, swapOut, filler], [stable, swapIn, filler, activate],
            [swapIn, activate], [swapOut, other]);
        var retained = Assert.Single(changes, x => x.Trait.English == "Retained");
        Assert.True(retained.ActiveOnBoth);
        Assert.True(retained.SharedBySwaps);
        Assert.Equal(3, retained.BeforeCount);
        Assert.Equal(2, retained.AfterCount);
        Assert.True(Assert.Single(changes, x => x.Trait.English == "Lost").Lost);
        Assert.True(Assert.Single(changes, x => x.Trait.English == "New").NewlyActive);
        var membership = Assert.Single(changes, x => x.Trait.English == "OnlyMembership");
        Assert.True(membership.SharedBySwaps);
        Assert.False(membership.ActiveOnBoth);
        Assert.False(membership.NewlyActive);
    }

    [Fact]
    public void UncertainBaselineDoesNotManufactureAComparisonAndTargetIsExcluded()
    {
        var sona = U("Sona", 0); var sm = U("Smeech", 0); var replacement = U("Replacement", 0);
        var catalog = new TftPlanCatalog([sona, sm, replacement], [T("A", 1)], []);
        var uncertain = Assert.Single(TftSmitchPlannerTraitChanges.Read(catalog, [sona], [replacement], [replacement], [sona]));
        Assert.Null(uncertain.BeforeCount);
        Assert.False(uncertain.ActiveOnBoth);
        Assert.False(uncertain.SharedBySwaps);
        var target = Assert.Single(TftSmitchPlannerTraitChanges.Read(catalog, [sm], [replacement], [replacement], [sm]));
        Assert.Equal(0, target.BeforeCount);
        Assert.True(target.NewlyActive);
        Assert.False(target.SharedBySwaps);
    }

    [Fact]
    public void OnlySameRemovalsOneIncomingDifferenceAndExactActiveCountsAreInterchangeable()
    {
        var a = U("A", 0); var b = U("B", 0); var c = U("C", 0);
        var different = U("Different", 0, 1); var fixedUnit = U("Fixed", 0);
        var out1 = U("Out1", 1); var out2 = U("Out2", 1);
        var catalog = new TftPlanCatalog([a, b, c, different, fixedUnit, out1, out2], [T("A", 1), T("B", 1)], []);
        TftPlanOption Build(TftPlanUnit[] units, TftPlanUnit[] incoming, TftPlanUnit[] outgoing)
        {
            var change = TftSmitchPlannerTraitChanges.Read(catalog, [out1, out2], units, incoming, outgoing);
            return new(units, incoming, outgoing, change.Where(t => t.AfterCount >= t.Trait.MinUnits).Select(t => t.Trait).ToArray())
            {
                TraitChanges = change
            };
        }
        var current = Build([a, fixedUnit], [a, fixedUnit], [out1, out2]);
        var alternative = Build([b, fixedUnit], [b, fixedUnit], [out1, out2]);
        var changedCounts = Build([different, fixedUnit], [different, fixedUnit], [out1, out2]);
        var differentRemoval = Build([b, fixedUnit], [b, fixedUnit], [out1]);
        var twoChoices = Build([b, c], [b, c], [out1, out2]);
        var fakeSameActiveNamesDifferentCount = alternative with
        {
            TraitChanges = alternative.TraitChanges.Select(t => t.Trait.English == "A" ? t with { AfterCount = 1 } : t).ToArray()
        };
        var grouped = TftSmitchPlannerEquivalentChoices.Find([current, alternative, changedCounts, differentRemoval, twoChoices, fakeSameActiveNamesDifferentCount], 0);
        Assert.NotNull(grouped);
        Assert.Equal(a, grouped.Replace);
        var only = Assert.Single(grouped.Alternatives);
        Assert.Equal(2, only.OptionNumber);
        Assert.Equal(b, only.Unit);
        Assert.Null(TftSmitchPlannerEquivalentChoices.Find([current with { TraitChanges = [] }, alternative], 0));
    }
}
