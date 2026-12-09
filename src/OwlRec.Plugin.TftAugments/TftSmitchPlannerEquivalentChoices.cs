namespace OwlRec.Plugin.TftAugments;

internal static class TftSmitchPlannerEquivalentChoices
{
    internal sealed record Alternative(int OptionNumber, TftPlanUnit Unit);
    internal sealed record Group(TftPlanUnit Replace, Alternative[] Alternatives);

    internal static Group? Find(IReadOnlyList<TftPlanOption> options, int selectedIndex)
    {
        var selected = options[selectedIndex];
        var matching = new List<(TftPlanUnit Replace, Alternative Alternative)>();
        for (var i = 0; i < options.Count; i++)
        {
            var alternative = options[i];
            if (i == selectedIndex || !SameResultTraits(selected, alternative) ||
                !selected.Removed.Select(u => u.Key).SequenceEqual(alternative.Removed.Select(u => u.Key)) ||
                selected.Added.Length != alternative.Added.Length) continue;

            var onlySelected = selected.Added.Where(u => !alternative.Added.Any(a => a.Key == u.Key)).ToArray();
            var onlyAlternative = alternative.Added.Where(u => !selected.Added.Any(a => a.Key == u.Key)).ToArray();
            if (onlySelected.Length == 1 && onlyAlternative.Length == 1)
                matching.Add((onlySelected[0], new(i + 1, onlyAlternative[0])));
        }
        var largest = matching.GroupBy(m => m.Replace.Key, StringComparer.Ordinal).OrderByDescending(g => g.Count()).FirstOrDefault();
        return largest is null ? null : new(largest.First().Replace, largest.Select(m => m.Alternative).ToArray());
    }

    private static bool SameResultTraits(TftPlanOption a, TftPlanOption b)
    {
        var first = a.TraitChanges.Where(t => t.AfterCount >= t.Trait.MinUnits).Select(t => (t.Trait, t.AfterCount)).ToArray();
        var second = b.TraitChanges.Where(t => t.AfterCount >= t.Trait.MinUnits).Select(t => (t.Trait, t.AfterCount)).ToArray();
        // Equal numeric members for each active trait guarantee equal supported thresholds;
        // simply sharing a trait or reaching the same number of traits is not sufficient.
        return first.Length > 0 && first.Length == a.Traits.Length && second.Length == b.Traits.Length &&
            first.SequenceEqual(second);
    }
}
