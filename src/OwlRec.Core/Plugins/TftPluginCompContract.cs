using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

internal interface ITftPluginCompAnalysis
{
    TftAugmentReview Analyze(TftAugmentReview review, IReadOnlyList<TftCompCatalogResult> catalogs,
        IReadOnlyList<TftTraitCatalogItem> traits, IReadOnlyList<TftChampionInfo> champions,
        double anchor, TftFinalBoard? finalBoard);
    string? TryBuildAutoTitle(ClipRecord clip, TftDetectedComp? comp, IReadOnlyList<TftFinalTrait>? evidence);
}
