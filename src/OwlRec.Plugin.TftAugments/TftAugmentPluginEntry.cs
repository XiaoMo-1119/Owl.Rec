using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Plugin.TftAugments;

public sealed class TftAugmentPluginEntry : ITftAugmentAnalyzer
{
    public Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null)
    {
        var internalCards = cards
            .Select(c => new TftAugmentCatalog.Card(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category))
            .ToArray();

        return TftAugmentReviewer.AnalyzeAsync(clip, ffmpegPath, internalCards, ct, onProgress, iconsDirectory);
    }
}
