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
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeAsync(clip, ffmpegPath, cards, [], [], iconsDirectory, ct, onProgress);

    public Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeAsync(clip, ffmpegPath, cards, champions, [], iconsDirectory, ct, onProgress);

    public async Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null)
    {
        var internalCards = cards
            .Select(c => new TftAugmentCatalog.Card(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category))
            .ToArray();

        var hasShopPass = champions.Count > 0;
        var hasTraitsPass = traits.Count > 0;
        var augWeight = hasShopPass && hasTraitsPass ? 0.50 : hasShopPass ? 0.60 : 1.0;

        var augmentReview = await TftAugmentReviewer.AnalyzeAsync(
            clip,
            ffmpegPath,
            internalCards,
            ct,
            progress =>
            {
                if (!hasShopPass && !hasTraitsPass)
                {
                    onProgress?.Invoke(progress);
                    return;
                }
                if (progress.Phase == "Done") return;
                var scaledPct = (int)Math.Clamp(Math.Round(progress.Percent * augWeight), 2, (int)(augWeight * 100));
                onProgress?.Invoke(progress with { Percent = scaledPct });
            },
            iconsDirectory);

        IReadOnlyList<TftShopRound> shopRounds = [];
        if (hasShopPass)
        {
            var shopBase = (int)(augWeight * 100) + 2;
            var shopSpan = hasTraitsPass ? 33 : 36;
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", shopBase, null, 0, 0));
            try
            {
                shopRounds = await TftShopReviewer.AnalyzeAsync(
                    clip,
                    ffmpegPath,
                    champions,
                    ct,
                    pct =>
                    {
                        var scaledPct = shopBase + (int)Math.Clamp(Math.Round(pct * (shopSpan / 100.0)), 0, shopSpan);
                        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", scaledPct, null, 0, 0));
                    });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT shop review failed: {ex}");
            }
        }

        IReadOnlyList<TftFinalTrait> finalTraits = [];
        if (hasTraitsPass)
        {
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingTraits", 88, null, 0, 0));
            try
            {
                finalTraits = await TftTraitsReviewer.AnalyzeAsync(
                    clip,
                    ffmpegPath,
                    champions,
                    traits,
                    augmentReview.Rounds,
                    shopRounds,
                    ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT traits review failed: {ex}");
            }
        }

        if (hasShopPass || hasTraitsPass)
        {
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "Done", 100, null, 0, 0));
        }

        var finalState = augmentReview.State == "OcrUnavailable" && shopRounds.Count == 0 && finalTraits.Count == 0
            ? "OcrUnavailable"
            : "Ready";
        return augmentReview with
        {
            State = finalState,
            ShopRounds = hasShopPass ? shopRounds : null,
            FinalTraits = hasTraitsPass ? finalTraits : null
        };
    }
}
