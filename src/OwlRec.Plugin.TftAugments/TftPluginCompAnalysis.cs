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
        return SelectConfidentPrimary(proposals, observed, catalogs, traits, champions, finalBoard);
    }

    private static TftDetectedComp? SelectConfidentPrimary(
        TftCompProviderReview[] proposals, IReadOnlyList<TftFinalTrait>? observed,
        IReadOnlyList<TftCompCatalogResult> catalogs, IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions, TftFinalBoard? board)
    {
        if (board is null || proposals.MaxBy(p => p.Match!.Confidence) is not
            { Status: "live" or "cached", Match: { } best } chosen) return null;

        TftDetectedComp? StrictMatch(TftCompProviderReview proposal)
        {
            var catalog = catalogs.First(c => c.Provider == proposal.Provider);
            var strict = TftCompMatcher.MatchBestComp(observed, null, null, catalog.Entries,
                traits, champions, board, requireConfidentTitle: true);
            return strict?.CompId == proposal.Match?.CompId ? strict : null;
        }

        if (StrictMatch(chosen) is not { } winner) return null;
        foreach (var other in proposals)
        {
            if (other.Provider == chosen.Provider ||
                !HasCoreDisagreement([chosen, other], catalogs, champions, board)) continue;

            // A loose preview from another source cannot veto a very strong,
            // unambiguous match. Keep the veto if either score is close or the
            // conflicting guide also passes the independent title threshold.
            if (best.Confidence < 0.90 || best.Confidence < other.Match!.Confidence + 0.10 ||
                StrictMatch(other) is not null) return null;
        }
        return winner;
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
        // board, not names. Keep both cards when the cores disagree; only
        // designate a primary if the stronger match meets the title safeguards.
        var candidates = providerResults.Where(r => r.Match is not null).ToArray();
        var disagreement = HasCoreDisagreement(candidates, catalogs, champions, finalBoard);
        var strongWinner = disagreement
            ? SelectConfidentPrimary(candidates, review.FinalTraits, catalogs, traits, champions, finalBoard)
            : null;
        var primary = strongWinner is not null
            ? candidates.First(r => r.Provider == strongWinner.Source)
            : disagreement
                ? null : candidates.MaxBy(r => r.Match!.Confidence);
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
