using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

internal interface ITftPluginCompAnalysis
{
    TftAugmentReview Analyze(TftAugmentReview review, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions,
        double anchor, TftFinalBoard? finalBoard);
    string? TryBuildAutoTitle(ClipRecord clip, TftDetectedComp? comp, IReadOnlyList<TftFinalTrait>? evidence);

    // This is data-only; null leaves the existing video evidence intact.
    IReadOnlyList<TftFinalTrait>? ReadBoardTraits(TftFinalBoard board, IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits, double anchor) => null;

    // Independently updated older helpers don't authorize a speculative title.
    TftDetectedComp? MatchForAutoTitle(IReadOnlyList<TftFinalTrait> observed, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions, TftFinalBoard finalBoard) => null;
}

internal interface ITftPluginLocalizedTitles
{
    TftDetectedComp? MatchForPreferredAutoTitle(IReadOnlyList<TftFinalTrait> observed, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions, TftFinalBoard finalBoard, string language);
}
