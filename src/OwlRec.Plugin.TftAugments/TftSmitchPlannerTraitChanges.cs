namespace OwlRec.Plugin.TftAugments;

internal static class TftSmitchPlannerTraitChanges
{
    internal static TftPlanTraitChange[] Read(TftPlanCatalog catalog, IReadOnlyList<TftPlanUnit> original,
        IReadOnlyList<TftPlanUnit> result, IReadOnlyList<TftPlanUnit> added, IReadOnlyList<TftPlanUnit> removed)
    {
        // This is the pasted planning roster, not a claim about the live board or its highest tier.
        // The unlock target cannot contribute before unlock. Ambiguous simultaneous Akali forms
        // or an unsupported Sona choice cannot establish a reliable baseline.
        var beforeKnown = !original.Any(u => u.Key == "Sona") &&
            original.Count(u => u.Key is "AkaliKDA" or "AkaliTrueDamage") <= 1;
        var before = beforeKnown ? Count(original.Where(u => u.Key != "Smeech"), catalog.Traits.Length) : null;
        var after = Count(result, catalog.Traits.Length);
        var incoming = Count(added, catalog.Traits.Length);
        var outgoing = Count(removed.Where(u => u.Key is not ("Sona" or "Smeech")), catalog.Traits.Length);
        return catalog.Traits.Select((trait, i) => new TftPlanTraitChange(trait, before?[i], after[i],
                incoming[i] > 0 && outgoing[i] > 0))
            .Where(c => c.AfterCount >= c.Trait.MinUnits || c.Lost || c.SharedBySwaps)
            .ToArray();
    }

    private static int[] Count(IEnumerable<TftPlanUnit> units, int length)
    {
        var counts = new int[length];
        foreach (var unit in units)
            foreach (var trait in unit.Traits) counts[trait]++;
        return counts;
    }
}
