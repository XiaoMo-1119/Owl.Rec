using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftPluginCompAnalysis : ITftPluginCompAnalysis, ITftPluginBoardPreview
{

    public TftAugmentReview Analyze(
        TftAugmentReview review, IReadOnlyList<TftCompCatalogResult> catalogs, IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions, double anchor, TftFinalBoard? finalBoard)
    {
        var observed = TftCompMatcher.SupplementDeducedTraits(review.FinalTraits, review.Rounds, review.ShopRounds,
            champions, traits, anchor, review.TraitOverflowCount, finalBoard);
        return MatchReview(review with { FinalTraits = observed }, catalogs, traits, champions, finalBoard);
    }

    public string? TryBuildAutoTitle(ClipRecord clip, TftDetectedComp? comp, IReadOnlyList<TftFinalTrait>? evidence) =>
        TftCompMatcher.TryBuildAutoCompTitle(clip, comp, evidence);

    public IReadOnlyList<TftFinalTrait>? ReadBoardTraits(TftFinalBoard board, IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits, double anchor) =>
        TftFinalBoardTraits.Resolve(board, champions, traits, anchor);

    public IReadOnlyList<TftFinalTrait>? ReadPartialBoardTraits(TftFinalBoard board, IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits, double anchor) =>
        TftFinalBoardTraits.Resolve(board, champions, traits, anchor, previewWithSona: true);

    public TftDetectedComp? MatchForAutoTitle(IReadOnlyList<TftFinalTrait> observed, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions, TftFinalBoard finalBoard)
    {
        var proposals = catalogs.Select(catalog => new TftCompProviderReview(catalog.Provider, catalog.Status,
            TftCompMatcher.MatchBestComp(observed, null, null, catalog.Entries, traits, champions, finalBoard)))
            .Where(p => p.Match?.Source == p.Provider && p.Match is not null).ToArray();
        if (HasCoreDisagreement(proposals, catalogs, champions, finalBoard) ||
            proposals.MaxBy(proposal => proposal.Match!.Confidence) is not { Status: "live" or "cached" } chosen)
            return null;
        var selectedCatalog = catalogs.First(c => c.Provider == chosen.Provider);
        // Don't title with another provider when the guide shown as the primary
        // result is itself uncertain. Use the same tie-breaking order as display.
        var strict = TftCompMatcher.MatchBestComp(observed, null, null, selectedCatalog.Entries,
            traits, champions, finalBoard, requireConfidentTitle: true);
        return strict?.CompId == chosen.Match?.CompId ? strict : null;
    }

    internal static TftAugmentReview MatchReview(
        TftAugmentReview review,
        IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions,
        TftFinalBoard? finalBoard = null)
    {
        var providerResults = catalogs.Select(c =>
        {
            var matched = TftCompMatcher.MatchBestComp(review.FinalTraits, review.ShopRounds, review.Rounds, c.Entries, traits, champions, finalBoard);
            return new TftCompProviderReview(c.Provider, c.Status, matched?.Source == c.Provider ? matched : null);
        }).ToArray();
        // Guide names vary by provider. Compare their declared cores on the actual
        // board, not names or cross-provider score scales. Keep both cards if
        // incompatible, but don't designate either as the played composition.
        var candidates = providerResults.Where(r => r.Match is not null).ToArray();
        var primary = HasCoreDisagreement(candidates, catalogs, champions, finalBoard)
            ? null
            : candidates.OrderByDescending(r => r.Match!.Confidence).FirstOrDefault();
        return review with
        {
            CompProviderReviews = providerResults,
            DetectedComp = primary?.Match ?? TftCompMatcher.MatchBestComp(review.FinalTraits, review.ShopRounds, review.Rounds, [], traits, champions, finalBoard),
            CompCatalogProvider = primary?.Provider ?? providerResults.FirstOrDefault()?.Provider,
            CompCatalogStatus = primary?.Status ?? providerResults.FirstOrDefault()?.Status
        };
    }

    private static bool HasCoreDisagreement(
        TftCompProviderReview[] matches,
        IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftChampionInfo> champions,
        TftFinalBoard? board)
    {
        if (matches.Length < 2 || board?.Units is not { Count: > 0 }) return false;
        var aliases = TftCompBoardEvidence.BuildAliases(champions);
        var played = TftCompBoardEvidence.UnitSet(board.Units.Select(u => u.ChampionId), aliases);
        var supportedCores = new List<HashSet<string>>();
        foreach (var source in matches)
        {
            var guide = catalogs.FirstOrDefault(c => c.Provider == source.Provider)?.Entries
                .FirstOrDefault(e => e.Id == source.Match?.CompId);
            if (guide is null) continue;
            var core = TftCompBoardEvidence.UnitSet(guide.CoreUnits, aliases);
            core.IntersectWith(played);
            if (core.Count == 0) continue;
            if (supportedCores.Any(previous => !previous.Overlaps(core))) return true;
            supportedCores.Add(core);
        }
        return false;
    }

}
