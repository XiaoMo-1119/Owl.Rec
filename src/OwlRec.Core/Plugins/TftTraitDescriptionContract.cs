using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

internal interface ITftTraitDescriptionProvider
{
    Task<IReadOnlyList<TftFinalTrait>> AddDescriptionsAsync(IReadOnlyList<TftFinalTrait> rows,
        IReadOnlyList<TftTraitCatalogItem> catalog, int? recordedSet, CancellationToken ct);
}
