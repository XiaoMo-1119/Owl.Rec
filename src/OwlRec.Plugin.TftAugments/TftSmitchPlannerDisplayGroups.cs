namespace OwlRec.Plugin.TftAugments;

/// <summary>Present already-enumerated solutions together, never synthesize a combination.</summary>
internal static class TftSmitchPlannerDisplayGroups
{
    internal sealed record Group(int[] OptionIndices, TftPlanUnit[] FixedAdded, TftPlanUnit[] Removed);

    internal static Group[] Build(IReadOnlyList<TftPlanOption> options)
    {
        var groups = new List<Group>();
        var evidence = options.Select(BuildEvidence).ToArray();
        for (var i = 0; i < options.Count; i++)
        {
            var joined = false;
            for (var g = 0; g < groups.Count && !joined; g++)
            {
                var group = groups[g];
                var anchor = group.OptionIndices[0];
                if (evidence[anchor] is not { } a || evidence[i] is not { } b || !EquivalentPurpose(a, b)) continue;
                var first = options[anchor];
                var next = options[i];
                if (first.ChangeCount != next.ChangeCount || first.Added.Length != next.Added.Length ||
                    !SetEquals(first.Removed.Select(u => u.Key), next.Removed.Select(u => u.Key))) continue;
                var fixedAdded = first.Added.Where(u => next.Added.Any(n => n.Key == u.Key)).ToArray();
                if (fixedAdded.Length != first.Added.Length - 1 ||
                    (group.OptionIndices.Length > 1 && !SetEquals(group.FixedAdded.Select(u => u.Key), fixedAdded.Select(u => u.Key)))) continue;
                var alternative = next.Added.Single(u => fixedAdded.All(f => f.Key != u.Key));
                if (group.OptionIndices.Any(original => options[original].Added.Any(u => u.Key == alternative.Key))) continue;
                groups[g] = new([..group.OptionIndices, i], fixedAdded, group.Removed);
                joined = true;
            }
            if (!joined) groups.Add(new([i], options[i].Added, options[i].Removed));
        }
        return [..groups];
    }

    internal static bool SameUnlockPurpose(TftPlanOption anchor, TftPlanOption alternative) =>
        BuildEvidence(anchor) is { } a && BuildEvidence(alternative) is { } b && EquivalentPurpose(a, b);

    private sealed record Evidence(HashSet<string> Active, HashSet<string> Gained,
        Dictionary<string, int> ActiveBefore, HashSet<(string Key, int Remaining)> Reduced);

    private static Evidence? BuildEvidence(TftPlanOption option)
    {
        if (option.Added.Length == 0 || option.TraitChanges.Length == 0 ||
            option.Added.Select(u => u.Key).Distinct(StringComparer.Ordinal).Count() != option.Added.Length) return null;
        var active = new HashSet<string>(StringComparer.Ordinal);
        var gained = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var before = new Dictionary<string, int>(StringComparer.Ordinal);
        var reduced = new HashSet<(string, int)>();
        foreach (var change in option.TraitChanges)
        {
            var key = Key(change.Trait);
            if (!seen.Add(key) || change.BeforeCount is not { } count) return null;
            if (count >= change.Trait.MinUnits) before.Add(key, count);
            if (change.AfterCount >= change.Trait.MinUnits) active.Add(key);
            if (change.NewlyActive) gained.Add(key);
            // Conservative without complete breakpoints: any decrease must agree,
            // even if both plans still show the trait as active.
            if (count >= change.Trait.MinUnits && change.AfterCount < count) reduced.Add((key, change.AfterCount));
        }
        return active.SetEquals(option.Traits.Select(Key)) ? new(active, gained, before, reduced) : null;
    }

    private static string Key(TftPlanTrait trait) => trait.Key.Length > 0 ? trait.Key :
        $"{trait.English}\0{trait.Chinese}\0{trait.MinUnits}";

    private static bool EquivalentPurpose(Evidence a, Evidence b) =>
        a.Active.SetEquals(b.Active) && a.Gained.SetEquals(b.Gained) && a.Reduced.SetEquals(b.Reduced) &&
        a.ActiveBefore.Count == b.ActiveBefore.Count && a.ActiveBefore.All(pair => b.ActiveBefore.GetValueOrDefault(pair.Key) == pair.Value);

    private static bool SetEquals(IEnumerable<string> first, IEnumerable<string> second) =>
        first.ToHashSet(StringComparer.Ordinal).SetEquals(second);
}
