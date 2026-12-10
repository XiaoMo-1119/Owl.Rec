using System.Reflection;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

internal static class TftPostgameTitlePhase
{
    internal delegate Task<TftAugmentReview> AnalyzeWithCheckpoint(
        ClipRecord clip, string ffmpegPath, IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions, IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory, TftReviewScope scope, Action<TftAugmentReview>? onPartialResult,
        Func<TftAugmentReview, CancellationToken, Task> onTraitsComplete, CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress);

    internal static AnalyzeWithCheckpoint? Bind(ITftAugmentAnalyzer analyzer)
    {
        try
        {
            var parameters = typeof(AnalyzeWithCheckpoint).GetMethod("Invoke")!.GetParameters()
                .Select(p => p.ParameterType).ToArray();
            var method = analyzer.GetType().GetMethod("AnalyzeWithTraitCheckpointAsync", parameters);
            return method is { IsStatic: false, ContainsGenericParameters: false }
                ? method.CreateDelegate<AnalyzeWithCheckpoint>(analyzer)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or AmbiguousMatchException) { return null; }
    }

    internal static TftFinalTrait[] MeasuredTraits(IReadOnlyList<TftFinalTrait>? traits) =>
        traits?.Where(t => t.Source == "left_bar" && t.Count is >= 1 and <= 15 &&
                              t.ActiveStyle is >= 1 and <= 5 &&
                              !string.IsNullOrWhiteSpace(t.ApiName)).ToArray() ?? [];

    // At completion the actual Riot final roster can corroborate traits without OCR.
    // Never promote shop inferences or an ambiguous provider suggestion into a title.
    internal static TftFinalTrait[] CompletedTraits(IReadOnlyList<TftFinalTrait>? traits)
    {
        var boardTraits = traits?.Where(t => t.Source == "final_board" && t.Count > 0 &&
            t.ActiveStyle is >= 1 and <= 5 && !string.IsNullOrWhiteSpace(t.ApiName)).ToArray() ?? [];
        return boardTraits.Length > 0 ? boardTraits : MeasuredTraits(traits);
    }
}
