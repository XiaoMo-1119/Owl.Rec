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

    public Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeAsync(clip, ffmpegPath, cards, champions, traits, iconsDirectory, TftReviewScope.All, null, ct, onProgress);

    public async Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory,
        TftReviewScope scope,
        Action<TftAugmentReview>? onPartialResult,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null)
    {
        scope ??= TftReviewScope.All;

        var runTraits = scope.IncludeTraits && traits.Count > 0;
        var runAugments = scope.IncludeAugments;
        var runShop = scope.IncludeShop && champions.Count > 0;

        // Compute progress bands dynamically based on selected passes
        var traitsSpan = runTraits ? (runAugments || runShop ? 8 : 95) : 0;
        var remaining = 96 - traitsSpan;
        var augSpan = runAugments && runShop ? (int)Math.Round(remaining * 0.56) : runAugments ? remaining : 0;
        var shopSpan = runShop ? remaining - augSpan : 0;
        var cursor = 2;

        // Pass 1 (Instant, ~1-2s): Scan final screenshot left trait bar FIRST so Final Traits appear immediately!
        List<TftTraitsReviewer.LeftBarTraitObservation> leftBarObs = [];
        double traitsEndAnchor = clip.DurationSeconds;
        IReadOnlyList<TftFinalTrait>? finalTraits = null;

        if (runTraits)
        {
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingTraits", cursor, null, 0, 0));
            try
            {
                (leftBarObs, traitsEndAnchor) = await TftTraitsReviewer.ScanFinalLeftBarAsync(clip, ffmpegPath, traits, ct);
                finalTraits = TftTraitsReviewer.CombineFinalTraits(leftBarObs, [], [], champions, traits, traitsEndAnchor);
                if (runAugments || runShop)
                {
                    onPartialResult?.Invoke(new TftAugmentReview("Queued", [], null, finalTraits));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT traits fast-scan failed: {ex}");
                finalTraits = [];
            }
            cursor += traitsSpan;
        }

        // Pass 2: Augment rounds
        TftAugmentReview augmentReview = new("Ready", []);
        if (runAugments)
        {
            var internalCards = cards
                .Select(c => new TftAugmentCatalog.Card(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category))
                .ToArray();
            var augBase = cursor;
            augmentReview = await TftAugmentReviewer.AnalyzeAsync(
                clip,
                ffmpegPath,
                internalCards,
                ct,
                progress =>
                {
                    if (progress.Phase == "Done") return;
                    var scaledPct = augBase + (int)Math.Clamp(Math.Round(progress.Percent * (augSpan / 100.0)), 0, augSpan);
                    onProgress?.Invoke(progress with { Percent = Math.Clamp(scaledPct, 2, 98) });
                },
                iconsDirectory);

            if (runShop)
            {
                var interimTraits = runTraits
                    ? TftTraitsReviewer.CombineFinalTraits(leftBarObs, augmentReview.Rounds, [], champions, traits, traitsEndAnchor)
                    : finalTraits;
                onPartialResult?.Invoke(new TftAugmentReview("Queued", augmentReview.Rounds, null, interimTraits));
            }
            cursor += augSpan;
        }

        // Pass 3: Per-round Shop / Roll-Down / Buy XP
        IReadOnlyList<TftShopRound>? shopRounds = null;
        if (runShop)
        {
            var shopBase = cursor;
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", Math.Clamp(shopBase, 2, 98), null, 0, 0));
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
                        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", Math.Clamp(scaledPct, 2, 98), null, 0, 0));
                    });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT shop review failed: {ex}");
                shopRounds = [];
            }
        }

        // Pass 4 (<1ms, zero video decode): Refine final traits with newly deduced emblems + late-game units
        if (runTraits && (runAugments || runShop))
        {
            finalTraits = TftTraitsReviewer.CombineFinalTraits(
                leftBarObs,
                augmentReview.Rounds,
                shopRounds ?? [],
                champions,
                traits,
                traitsEndAnchor);
        }

        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "Done", 100, null, 0, 0));

        var finalState = runAugments && augmentReview.State == "OcrUnavailable" &&
                         (shopRounds is null or { Count: 0 }) && (finalTraits is null or { Count: 0 })
            ? "OcrUnavailable"
            : "Ready";

        return new TftAugmentReview(
            finalState,
            augmentReview.Rounds,
            runShop ? shopRounds : null,
            runTraits ? finalTraits : null);
    }
}
