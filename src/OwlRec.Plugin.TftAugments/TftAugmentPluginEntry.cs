using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Plugin.TftAugments;

public sealed partial class TftAugmentPluginEntry : ITftAugmentAnalyzer
{
    // Older hosts still load this class as an analysis-only plugin. Only hosts
    // that understand the optional live integration factory will invoke it.
    public IGameIntegration CreateLiveGameIntegration() => new TeamfightTacticsIntegration(new TftOptionalCaptureExtras());

    public object CreateCaptureExtras() => new TftOptionalCaptureExtras();

    // Object keeps the optional method discoverable on legacy hosts without
    // imposing a new type reference on their existing analyzer entry point.
    public object CreateCompositionAnalysis() => new TftPluginCompAnalysis();

    // Bound separately by newer hosts so older DLLs cannot accidentally run a full scan.
    public async Task<TftAugmentReview> RefineShopWaveAsync(ClipRecord clip, string ffmpeg,
        IReadOnlyList<TftChampionInfo> champions, TftAugmentReview previous, double start, double end,
        CancellationToken ct, Action<int> progress)
    {
        var value = ShopLuckProperty?.GetValue(previous) ?? throw new InvalidOperationException();
        var prior = JsonSerializer.SerializeToElement(value, ShopLuckJson)
            .Deserialize<TftShopLuckAnalyzer.Result>(ShopLuckJson);
        if (prior?.Draws is not { Length: > 0 } || clip.Metadata?.HasRebasedChapters == true)
            throw new InvalidOperationException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var scan = await TftShopReviewer.AnalyzeAsync(clip, ffmpeg, champions, timeout.Token,
            progress, true, prior, start, end);
        timeout.Token.ThrowIfCancellationRequested();
        if (scan.Luck is not { Draws: { } refined } updated ||
            updated.SampledRerolls < prior.SampledRerolls || updated.ConfirmedRerolls < prior.ConfirmedRerolls ||
            prior.Targets.Any(t => (t.OfferedCopies > 0 || t.AcquiredCopies > 0) &&
                !updated.Targets.Any(n => n.ChampionId == t.ChampionId &&
                    (n.OfferedCopies ?? 0) >= (t.OfferedCopies ?? 0) && (n.AcquiredCopies ?? 0) >= (t.AcquiredCopies ?? 0))))
            throw new InvalidOperationException("A wave scan cannot discard previously verified evidence.");
        if (!refined.Any(d => d.Input >= start && d.Input <= end && !prior.Draws.Contains(d)))
            return previous;
        return WithShopLuck(previous with { }, updated);
    }

    // Plugin DLLs update independently. A host without the optional property can
    // still run the plugin and receive OCR-visible traits, with no new ABI reference.
    private static readonly System.Reflection.PropertyInfo? TraitOverflowProperty =
        typeof(TftAugmentReview).GetProperty("TraitOverflowCount");
    private static readonly System.Reflection.PropertyInfo? ShopLuckProperty =
        typeof(TftAugmentReview).GetProperty("ShopLuck");
    private static readonly JsonSerializerOptions ShopLuckJson = new(JsonSerializerDefaults.Web);

    private static TftAugmentReview WithTraitOverflow(TftAugmentReview review, int? hiddenCount)
    {
        if (hiddenCount is >= 1 and <= 15 && TraitOverflowProperty?.PropertyType == typeof(int?))
            TraitOverflowProperty.SetValue(review, hiddenCount);
        return review;
    }

    internal static TftAugmentReview WithShopLuck(TftAugmentReview review, TftShopLuckAnalyzer.Result? luck)
    {
        if (luck is not null && ShopLuckProperty is { CanWrite: true } property)
        {
            // Keep the independently loaded analyzer usable on older host DLLs.
            var evidence = JsonSerializer.SerializeToElement(luck, ShopLuckJson);
            property.SetValue(review, evidence.Deserialize(property.PropertyType, ShopLuckJson));
        }
        return review;
    }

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

    public Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory,
        TftReviewScope scope,
        Action<TftAugmentReview>? onPartialResult,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeCoreAsync(clip, ffmpegPath, cards, champions, traits, iconsDirectory, scope,
            onPartialResult, null, ct, onProgress);

    // Optional host entry point; the original analyzer ABI and single-pass path stay intact.
    public Task<TftAugmentReview> AnalyzeWithTraitCheckpointAsync(
        ClipRecord clip, string ffmpegPath, IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory, TftReviewScope scope, Action<TftAugmentReview>? onPartialResult,
        Func<TftAugmentReview, CancellationToken, Task> onTraitsComplete, CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress) =>
        AnalyzeCoreAsync(clip, ffmpegPath, cards, champions, traits, iconsDirectory, scope,
            onPartialResult, onTraitsComplete, ct, onProgress);

    private async Task<TftAugmentReview> AnalyzeCoreAsync(
        ClipRecord clip, string ffmpegPath, IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory, TftReviewScope scope, Action<TftAugmentReview>? onPartialResult,
        Func<TftAugmentReview, CancellationToken, Task>? onTraitsComplete, CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress)
    {
        scope ??= TftReviewScope.All;

        var runTraits = scope.IncludeTraits && traits.Count > 0;
        var runAugments = scope.IncludeAugments;
        var runShop = scope.IncludeShop &&
            (champions.Count > 0 || clip.Metadata?.TftShopActionHints is { Count: > 0 });

        // Compute progress bands dynamically based on selected passes
        var traitsSpan = runTraits ? (runAugments || runShop ? 8 : 95) : 0;
        var remaining = 96 - traitsSpan;
        var augSpan = runAugments && runShop ? (int)Math.Round(remaining * 0.56) : runAugments ? remaining : 0;
        var shopSpan = runShop ? remaining - augSpan : 0;
        var cursor = 2;

        // Pass 1: prefer the verified postgame roster over reading video pixels.
        int? traitOverflow = null;
        IReadOnlyList<TftFinalTrait>? finalTraits = null;

        if (runTraits)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                finalTraits = TftFinalBoardTraits.Resolve(clip.Metadata?.TftFinalBoard, champions, traits,
                    PluginTraitEvidence.FinalBoardAnchor(clip));
                if (finalTraits is null)
                {
                    onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingTraits", cursor, null, 0, 0));
                    var (leftBarObs, overflowCount) = await TftTraitsReviewer.ScanFinalLeftBarAsync(clip, ffmpegPath, traits, ct);
                    finalTraits = TftTraitsReviewer.CombineFinalTraits(leftBarObs, traits);
                    traitOverflow = overflowCount;
                }
                else onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "ReadingFinalBoard", cursor, null, 0, 0));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TFT traits fast-scan failed: {ex}");
                finalTraits = [];
                traitOverflow = null;
            }
            cursor += traitsSpan;
        }

        if (runTraits)
        {
            var checkpoint = WithTraitOverflow(new TftAugmentReview("Queued", [], null, finalTraits), traitOverflow);
            if (runAugments || runShop) onPartialResult?.Invoke(checkpoint);
            if (onTraitsComplete is not null) await onTraitsComplete(checkpoint, ct);
            ct.ThrowIfCancellationRequested();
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
                onPartialResult?.Invoke(WithTraitOverflow(
                    new TftAugmentReview("Queued", augmentReview.Rounds, null, finalTraits), traitOverflow));
            }
            cursor += augSpan;
        }

        // Pass 3: Per-round Shop / Roll-Down / Buy XP
        IReadOnlyList<TftShopRound>? shopRounds = null;
        TftShopLuckAnalyzer.Result? shopLuck = null;
        if (runShop)
        {
            var shopBase = cursor;
            onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", Math.Clamp(shopBase, 2, 98), null, 0, 0));
            try
            {
                var analysis = await TftShopReviewer.AnalyzeAsync(
                    clip,
                    ffmpegPath,
                    champions,
                    ct,
                    pct =>
                    {
                        var scaledPct = shopBase + (int)Math.Clamp(Math.Round(pct * (shopSpan / 100.0)), 0, shopSpan);
                        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "AnalyzingShop", Math.Clamp(scaledPct, 2, 98), null, 0, 0));
                    },
                    collectLuck: ShopLuckProperty is { CanWrite: true });
                shopRounds = analysis.Rounds;
                shopLuck = analysis.Luck;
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

        var replayLosses = runAugments || runShop ? await TftReplayLossReviewer.AnalyzeAsync(clip, ffmpegPath, ct) : null;
        onProgress?.Invoke(new TftAugmentReviewProgress(clip.Id, "Done", 100, null, 0, 0));

        var finalState = runAugments && augmentReview.State == "OcrUnavailable" &&
                         (shopRounds is null or { Count: 0 }) && (finalTraits is null or { Count: 0 }) && (replayLosses is null or { Length: 0 })
            ? "OcrUnavailable"
            : "Ready";

        return WithShopLuck(WithTraitOverflow(new TftAugmentReview(
            finalState,
            augmentReview.Rounds,
            runShop ? shopRounds : null,
            runTraits ? finalTraits : null) { ReplayLosses = replayLosses }, traitOverflow), shopLuck);
    }
}
