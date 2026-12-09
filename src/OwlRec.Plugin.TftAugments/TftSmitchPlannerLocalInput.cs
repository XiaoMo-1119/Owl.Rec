namespace OwlRec.Plugin.TftAugments;

// The solver only receives one manually imported Team Planner roster and
// version-pinned static game facts. No published roster or live game state is read.
internal static class TftSmitchPlannerLocalInput
{
    internal sealed record PlanInput(TftPlanCatalog Catalog, TftPlanUnit[] Units, int[] Codes, DateTimeOffset ExpiresAt);
    internal sealed record Selection(string State, PlanInput? Input = null);

    internal static Selection ReadBundledHotkey(Func<string?> read, Func<bool> mayContinue, TftSmitchPlannerClipboardSession clipboard,
        bool hasSavedPlan, DateTimeOffset now) =>
        SelectForHotkey(read, mayContinue, clipboard, hasSavedPlan, TftSmitchPlannerBundledRules.At(now),
            TftSmitchPlannerBundledRules.ExpiresAt, now);

    internal static Selection SelectForHotkey(Func<string?> read, Func<bool> mayContinue, TftSmitchPlannerClipboardSession clipboard,
        bool hasSavedPlan, TftPlanCatalog? catalog, DateTimeOffset catalogUntil, DateTimeOffset now)
    {
        if (!mayContinue()) return new("blocked");
        var (state, codes) = clipboard.ForLocalCalculation(read, hasSavedPlan && catalog is not null && now < catalogUntil);
        if (!mayContinue()) return new("blocked");
        if (codes is null) return new(state);
        if (codes.Distinct().Count() != codes.Length) return new("duplicateUnit");
        if (catalog is null || now >= catalogUntil)
        {
            var known = TftSmitchPlannerClipboardSession.ValidatePinnedSet19(codes);
            return new(known == TftPlanImportError.None ? (now >= catalogUntil ? "rulesExpired" : "liveCatalogMissing") : TftSmitchPlannerClipboardSession.ErrorKey(known));
        }

        var (error, units) = TftSmitchPlannerLogic.Resolve(codes, catalog);
        if (error != TftPlanImportError.None) return new(TftSmitchPlannerClipboardSession.ErrorKey(error));
        // Do not silently interpret two IDs for one champion as two trait contributors.
        if (units.Length != codes.Length) return new("duplicateUnit");
        var roster = units.OrderBy(u => u.Key, StringComparer.Ordinal).ToArray();
        return new("workingLocal", new(catalog, roster, codes.Order().ToArray(), catalogUntil));
    }
}
