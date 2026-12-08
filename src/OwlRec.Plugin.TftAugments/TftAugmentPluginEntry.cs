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
        AnalyzeAsync(clip, ffmpegPath, cards, [], iconsDirectory, ct, onProgress);

    public async Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null)
    {
        var internalCards = cards
            .Select(c => new TftAugmentCatalog.Card(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category))
            .ToArray();

        var hasShopPass = champions.Count > 0;
        var augmentReview = await TftAugmentReviewer.AnalyzeAsync(
            clip,
            ffmpegPath,
            internalCards,
            ct,
            progress =>
            {
                if (!hasShopPass)
                {
                    onProgress?.Invoke(progress);
                    return;
                }
                if (progress.Phase == "Done") return;
                var scaledPct = (int)Math.Clamp(Math.Round(progress.Percent * 0.60), 2, 60);
                onProgress?.Invoke(progress with { Percent = scaledPct });
            },
            iconsDirectory);

        if (!hasShopPass)
        {
            return augmentReview;
        }

        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", 62, null, 0, 0));
        IReadOnlyList<TftShopRound> shopRounds = [];
        try
        {
            shopRounds = await TftShopReviewer.AnalyzeAsync(
                clip,
                ffmpegPath,
                champions,
                ct,
                pct =>
                {
                    var scaledPct = 62 + (int)Math.Clamp(Math.Round(pct * 0.36), 0, 36);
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

        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "Done", 100, null, 0, 0));
        var finalState = augmentReview.State == "OcrUnavailable" && shopRounds.Count == 0
            ? "OcrUnavailable"
            : "Ready";
        return augmentReview with { State = finalState, ShopRounds = shopRounds };
    }
}
