using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

// Display-only evidence. Never used as proof that the entire board was resolved.
internal interface ITftPluginBoardPreview
{
    IReadOnlyList<TftFinalTrait>? ReadPartialBoardTraits(TftFinalBoard board, IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits, double anchor);
}
