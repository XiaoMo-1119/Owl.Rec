using System.Numerics;

namespace OwlRec.Plugin.TftAugments;

/// <summary>Deterministic exact search of legal boards within the supported edit radius.</summary>
internal sealed class TftSmitchPlannerExactSearch
{
    private readonly record struct Additions(
        ulong One = 0, ulong Two = 0, ulong Three = 0, int Slots = 0, int Cost = 0, int Akali = 0,
        int First = -1, int Second = -1, int Third = -1, int Fourth = -1)
    {
        internal Additions Append(int index, ulong traits, TftPlanUnit unit) =>
            new(One | traits, Two | (One & traits), Three | (Two & traits), Slots + unit.Slots,
                Cost + unit.Cost, Akali + (IsAkali(unit) ? 1 : 0),
                First < 0 ? index : First, First >= 0 && Second < 0 ? index : Second, Second >= 0 ? index : -1);

        internal Additions JoinPairs(Additions tail) => new(Slots: Slots + tail.Slots, Cost: Cost + tail.Cost,
            Akali: Akali + tail.Akali, First: First, Second: Second, Third: tail.First, Fourth: tail.Second);

        internal int IndexAt(int i) => i switch { 0 => First, 1 => Second, 2 => Third, 3 => Fourth, _ => -1 };
    }

    private readonly record struct Match(int RemovedMask, Additions Added, ulong Active);
    private readonly TftPlanCatalog _catalog;
    private readonly TftPlanUnit[] _original, _stock;
    private readonly ulong[] _stockTraits, _suffixOne, _suffixTwo;
    private int[]? _firstPairAtOrAfter;
    private readonly List<Additions>?[] _allAdditions = new List<Additions>?[4];
    private readonly List<Match> _best = new(4);
    private readonly int[] _counts;
    private readonly int _required, _level, _radius;
    private readonly int? _diagnosticBudget;
    private readonly CancellationToken _ct;
    private readonly bool _removedTarget;
    private int _slots, _akali, _sona, _smeech, _steps;
    private bool _incomplete;

    internal static TftPlanSearch Run(TftPlanCatalog catalog, IReadOnlyList<TftPlanUnit> imported, CancellationToken ct,
        int? budget, int required, int level, int maxChanges)
    {
        ct.ThrowIfCancellationRequested();
        // The game code contains at most ten champions and the current facts use 27 normal traits.
        // Reject unsupported facts rather than silently truncate a bitmask or promise exhaustiveness.
        if (catalog.Traits.Length > 64 || catalog.Units.Length > 128 ||
            imported.Count is < 1 or > 10 || required < 1 || level is < 1 or > 9 || maxChanges < 0 ||
            catalog.Traits.Any(t => t.MinUnits is < 1 or > 9) ||
            !ValidUnits(catalog.Units, catalog.Traits.Length) || !ValidUnits(imported, catalog.Traits.Length))
            return new([], false, false) { Unsupported = true };
        var search = new TftSmitchPlannerExactSearch(catalog, imported, ct, budget, required, level,
            Math.Min(TftSmitchPlannerLogic.MaxChanges, maxChanges));
        return search.Solve();
    }

    private static bool ValidUnits(IReadOnlyList<TftPlanUnit> units, int traits)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            if (!keys.Add(unit.Key) || unit.Slots is < 1 or > 2 || unit.Cost is < 1 or > 7) return false;
            var seen = 0UL;
            foreach (var trait in unit.Traits)
            {
                if (trait < 0 || trait >= traits) return false;
                var bit = 1UL << trait;
                if ((seen & bit) != 0) return false;
                seen |= bit;
            }
        }
        return true;
    }

    private TftSmitchPlannerExactSearch(TftPlanCatalog catalog, IReadOnlyList<TftPlanUnit> imported,
        CancellationToken ct, int? budget, int required, int level, int radius)
    {
        _catalog = catalog;
        _ct = ct;
        _diagnosticBudget = budget;
        _required = required;
        _level = level;
        _radius = radius;
        _original = imported.ToArray();
        _removedTarget = _original.Any(u => u.Key == "Smeech");
        var planned = _original.Select(u => u.Key).ToHashSet(StringComparer.Ordinal);
        // An addition that contributes zero supported traits can never turn a losing legal board
        // into a winning one. Omitting it cannot increase the edit count or the purchase cost.
        _stock = catalog.Units.Where(u => !u.Locked && u.Key is not ("Smeech" or "Sona") &&
            !planned.Contains(u.Key) && u.Traits.Length > 0)
            .OrderBy(u => u.Cost).ThenBy(u => u.Key, StringComparer.Ordinal).ToArray();
        _stockTraits = _stock.Select(u => u.Traits.Aggregate(0UL, (mask, trait) => mask | (1UL << trait))).ToArray();
        _suffixOne = new ulong[_stock.Length + 1];
        _suffixTwo = new ulong[_stock.Length + 1];
        for (var i = _stock.Length - 1; i >= 0; i--)
        {
            _suffixOne[i] = _suffixOne[i + 1] | _stockTraits[i];
            _suffixTwo[i] = _suffixTwo[i + 1] | (_suffixOne[i + 1] & _stockTraits[i]);
        }
        _counts = new int[catalog.Traits.Length];
        foreach (var unit in _original) Apply(unit, 1);
    }

    private TftPlanSearch Solve()
    {
        for (var edits = 0; edits <= _radius && _best.Count == 0 && !_incomplete; edits++)
        {
            // Exchanging one champion counts as one edit. For each distance, visit every
            // (removed subset, added subset) at max(removed, added) == that distance.
            // Finish the first feasible tier before returning its three highest-ranked options.
            for (var removed = 0; removed <= Math.Min(edits, _original.Length) && !_incomplete; removed++)
                for (var added = 0; added <= edits && !_incomplete; added++)
                    if (Math.Max(removed, added) == edits && added <= _stock.Length)
                        VisitRemovals(0, removed, added, 0);
        }
        _ct.ThrowIfCancellationRequested();
        var ranked = _best.Select(Build).ToArray();
        return new(ranked, _incomplete, _removedTarget)
        {
            VerifiedSlotAlternatives = !_incomplete && ranked.Length > 0 && ranked[0].ChangeCount == 1
                ? FindSingleSlotAlternatives(ranked) : []
        };
    }

    private TftPlanOption[] FindSingleSlotAlternatives(TftPlanOption[] ranked)
    {
        // At most three fixed boards × the bounded local roster. Keep Rank(), the
        // exact minimum proof, and the ranked three distinct from display choices.
        var found = new List<(Match Match, TftPlanOption Option)>();
        var shown = _best.Select(best => (best.RemovedMask, best.Added.First)).ToHashSet();
        for (var anchorIndex = 0; anchorIndex < ranked.Length; anchorIndex++)
        {
            var anchor = _best[anchorIndex];
            if (anchor.Added.First < 0 || anchor.Added.Second >= 0) continue;
            if (Enumerable.Range(0, anchorIndex).Any(index =>
                _best[index].RemovedMask == anchor.RemovedMask && _best[index].Active == anchor.Active &&
                TftSmitchPlannerDisplayGroups.SameUnlockPurpose(ranked[index], ranked[anchorIndex]))) continue;
            var removed = anchor.RemovedMask == 0 ? null : _original[BitOperations.TrailingZeroCount((uint)anchor.RemovedMask)];
            if (removed is not null) Apply(removed, -1);
            try
            {
                var free = _level - _slots;
                if (free < 1 || _smeech != 0 || _sona != 0 || _akali > 1) continue;
                ulong active = 0, needOne = 0;
                for (var i = 0; i < _counts.Length; i++)
                {
                    var deficit = _catalog.Traits[i].MinUnits - _counts[i];
                    if (deficit <= 0) active |= 1UL << i;
                    else if (deficit == 1) needOne |= 1UL << i;
                }
                for (var i = 0; i < _stock.Length; i++)
                {
                    _ct.ThrowIfCancellationRequested();
                    var unit = _stock[i];
                    if (shown.Contains((anchor.RemovedMask, i)) || unit.Slots > free || _akali + (IsAkali(unit) ? 1 : 0) > 1) continue;
                    var final = active | (needOne & _stockTraits[i]);
                    if (final != anchor.Active || BitOperations.PopCount(final) < _required) continue;
                    var match = new Match(anchor.RemovedMask,
                        new Additions(First: -1, Second: -1, Third: -1, Fourth: -1).Append(i, _stockTraits[i], unit), final);
                    var option = Build(match);
                    if (!TftSmitchPlannerDisplayGroups.SameUnlockPurpose(ranked[anchorIndex], option)) continue;
                    shown.Add((anchor.RemovedMask, i));
                    found.Add((match, option));
                }
            }
            finally { if (removed is not null) Apply(removed, 1); }
        }
        found.Sort((a, b) => Compare(a.Match, b.Match));
        return found.Select(candidate => candidate.Option).ToArray();
    }

    private void VisitRemovals(int start, int left, int addCount, int removedMask)
    {
        if (!Continue()) return;
        if (left != 0)
        {
            for (var i = start; i <= _original.Length - left && !_incomplete; i++)
            {
                Apply(_original[i], -1);
                VisitRemovals(i + 1, left - 1, addCount, removedMask | 1 << i);
                Apply(_original[i], 1);
            }
            return;
        }

        var free = _level - _slots;
        // The target cannot count toward its own unlock. If present in the pasted board,
        // dropping it is still an edit, and can be paired with an addition like any exchange.
        if (free < addCount || _sona != 0 || _smeech != 0 || _akali > 1) return;
        // Each added unit contributes at most one to a trait. For this exact remaining
        // board, the only possible new activations are deficits within addCount.
        ulong active = 0, needOne = 0, needTwo = 0, needThree = 0, needFour = 0;
        for (var i = 0; i < _counts.Length; i++)
        {
            var bit = 1UL << i;
            var deficit = _catalog.Traits[i].MinUnits - _counts[i];
            if (deficit <= 0) active |= bit;
            else if (deficit <= addCount)
            {
                if (deficit == 1) needOne |= bit;
                else if (deficit == 2) needTwo |= bit;
                else if (deficit == 3) needThree |= bit;
                else needFour |= bit;
            }
        }
        if (BitOperations.PopCount(active | needOne | needTwo | needThree | needFour) < _required) return;
        if (addCount == 4)
        {
            VisitFourAdditions(removedMask, free, active, needOne, needTwo, needThree, needFour);
            return;
        }
        foreach (var added in GetAdditions(addCount))
        {
            if (!Continue()) return;
            if (added.Slots > free || _akali + added.Akali > 1) continue;
            var final = active | (needOne & added.One) | (needTwo & added.Two) | (needThree & added.Three);
            if (BitOperations.PopCount(final) >= _required) Rank(new(removedMask, added, final));
        }
    }

    // Every sorted four-unit selection is exactly one ordered, disjoint pair of
    // pairs. Cache O(n²) pairs, not O(n⁴) four-tuples. After the first two members,
    // eligible missing traits must need at most two more contributors. The suffix
    // masks are upper bounds (ignore slot/Akali restrictions), so pruning cannot
    // remove a legal completion.
    private void VisitFourAdditions(int removedMask, int free, ulong active, ulong needOne, ulong needTwo, ulong needThree, ulong needFour)
    {
        var pairs = GetAdditions(2);
        if (_incomplete) return;
        if (_firstPairAtOrAfter is null)
        {
            _firstPairAtOrAfter = new int[_stock.Length + 1];
            for (int i = 0, p = 0; i < _firstPairAtOrAfter.Length; i++)
            {
                while (p < pairs.Count && pairs[p].First < i) p++;
                _firstPairAtOrAfter[i] = p;
            }
        }
        foreach (var head in pairs)
        {
            if (!Continue()) return;
            var remainingSlots = free - head.Slots;
            var remainingAkali = 1 - _akali - head.Akali;
            if (remainingSlots < 2 || remainingAkali < 0) continue;
            var start = head.Second + 1;
            var afterHead = active | (needOne & head.One) | (needTwo & head.Two);
            var exactlyOne = head.One & ~head.Two;
            var moreOne = ((needOne & ~head.One) | (needTwo & exactlyOne) | (needThree & head.Two)) & _suffixOne[start];
            var moreTwo = ((needTwo & ~head.One) | (needThree & exactlyOne) | (needFour & head.Two)) & _suffixTwo[start];
            if (BitOperations.PopCount(afterHead | moreOne | moreTwo) < _required) continue;
            for (var i = _firstPairAtOrAfter[start]; i < pairs.Count; i++)
            {
                if (!Continue()) return;
                var tail = pairs[i];
                if (tail.Slots > remainingSlots || tail.Akali > remainingAkali) continue;
                var final = afterHead | (moreOne & tail.One) | (moreTwo & tail.Two);
                if (BitOperations.PopCount(final) >= _required) Rank(new(removedMask, head.JoinPairs(tail), final));
            }
        }
    }

    // Reuse each addition tuple's exact contribution vector across all removal subsets.
    // Masks separately store traits with at least one, two, and three added members.
    private List<Additions> GetAdditions(int count)
    {
        if (_allAdditions[count] is { } cached) return cached;
        var list = new List<Additions>();
        Fill(0, count, new(First: -1, Second: -1, Third: -1));
        _allAdditions[count] = list;
        return list;

        void Fill(int start, int left, Additions current)
        {
            if (!Continue()) return;
            if (left == 0) { list.Add(current); return; }
            for (var i = start; i <= _stock.Length - left && !_incomplete; i++)
            {
                var next = current.Append(i, _stockTraits[i], _stock[i]);
                if (next.Slots + left - 1 <= _level && next.Akali <= 1) Fill(i + 1, left - 1, next);
            }
        }
    }

    private void Rank(Match candidate)
    {
        if (_best.Count == 3 && Compare(candidate, _best[2]) >= 0) return;
        var index = _best.FindIndex(other => Compare(candidate, other) < 0);
        if (index >= 0) _best.Insert(index, candidate);
        else _best.Add(candidate);
        if (_best.Count > 3) _best.RemoveAt(3);
    }

    private int Compare(Match a, Match b)
    {
        var cost = a.Added.Cost.CompareTo(b.Added.Cost);
        if (cost != 0) return cost;
        var traits = BitOperations.PopCount(b.Active).CompareTo(BitOperations.PopCount(a.Active));
        if (traits != 0) return traits;
        int originalA = 0, addedA = 0, originalB = 0, addedB = 0;
        while (true)
        {
            var keyA = NextKey(a, ref originalA, ref addedA);
            var keyB = NextKey(b, ref originalB, ref addedB);
            if (keyA is null || keyB is null) return keyA is null ? keyB is null ? 0 : -1 : 1;
            var order = string.CompareOrdinal(keyA, keyB);
            if (order != 0) return order;
        }
    }

    private string? NextKey(Match match, ref int original, ref int added)
    {
        for (; original < _original.Length; original++)
            if ((match.RemovedMask & (1 << original)) == 0) return _original[original++].Key;
        var next = match.Added.IndexAt(added++);
        return next < 0 ? null : _stock[next].Key;
    }

    private TftPlanOption Build(Match match)
    {
        var removed = new List<TftPlanUnit>(TftSmitchPlannerLogic.MaxChanges);
        var added = new List<TftPlanUnit>(TftSmitchPlannerLogic.MaxChanges);
        var board = new List<TftPlanUnit>(9);
        for (var i = 0; i < _original.Length; i++)
        {
            if ((match.RemovedMask & (1 << i)) != 0) removed.Add(_original[i]);
            else board.Add(_original[i]);
        }
        for (var i = 0; match.Added.IndexAt(i) >= 0; i++)
        {
            var unit = _stock[match.Added.IndexAt(i)];
            added.Add(unit);
            board.Add(unit);
        }
        return new(board.ToArray(), added.ToArray(), removed.ToArray(),
            _catalog.Traits.Where((_, i) => (match.Active & (1UL << i)) != 0).ToArray())
        {
            TraitChanges = TftSmitchPlannerTraitChanges.Read(_catalog, _original, board, added, removed)
        };
    }

    private bool Continue()
    {
        if (_incomplete) return false;
        if ((_steps & 511) == 0) _ct.ThrowIfCancellationRequested();
        if (_diagnosticBudget is { } budget && _steps >= budget) { _incomplete = true; return false; }
        _steps++;
        return true;
    }

    private void Apply(TftPlanUnit unit, int delta)
    {
        _slots += delta * unit.Slots;
        if (IsAkali(unit)) _akali += delta;
        if (unit.Key == "Sona") _sona += delta;
        if (unit.Key == "Smeech") _smeech += delta;
        foreach (var i in unit.Traits) _counts[i] += delta;
    }

    private static bool IsAkali(TftPlanUnit unit) => unit.Key is "AkaliKDA" or "AkaliTrueDamage";
}
