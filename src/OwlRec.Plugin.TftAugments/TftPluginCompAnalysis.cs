using System.Text;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed class TftPluginCompAnalysis : ITftPluginCompAnalysis, ITftPluginBoardPreview, ITftPluginLocalizedTitles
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

    public TftDetectedComp? MatchForPreferredAutoTitle(IReadOnlyList<TftFinalTrait> observed,
        IReadOnlyList<TftCompCatalogResult> catalogs, IReadOnlyList<TftTraitCatalogItem> traits,
        IReadOnlyList<TftChampionInfo> champions, TftFinalBoard finalBoard, string language)
    {
        // Titles use the language of the actual guide name, not the origin of
        // the guide (a Chinese provider can still publish an English title).
        var candidates = catalogs.Where(c => c.Status is "live" or "cached")
            .Select(c => new TftCompProviderReview(c.Provider, c.Status,
                TftCompMatcher.MatchBestComp(observed, null, null, c.Entries, traits, champions, finalBoard,
                    requireConfidentTitle: true)))
            .Where(p => p.Match is { } match && match.Source == p.Provider && TitleLanguage(match.Name) is not null)
            .ToArray();
        // A language choice must not turn conflicting compositions into aliases.
        if (HasCoreDisagreement(candidates, catalogs, champions, finalBoard)) return null;
        var preferred = candidates.Where(p => TitleLanguage(p.Match!.Name) == language);
        return (preferred.Any() ? preferred : candidates).MaxBy(p => p.Match!.Confidence)?.Match;
    }

    private static string? TitleLanguage(string name)
    {
        if (name.EnumerateRunes().Any(r => r.Value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
            or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF)) return "zh";
        return name.Any(char.IsAsciiLetter) ? "en" : null;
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
