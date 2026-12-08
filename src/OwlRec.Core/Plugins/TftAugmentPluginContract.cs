using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

public sealed record TftAugmentCardInfo(
    string Id,
    string Name,
    string? Description,
    string Locale,
    string? ImageFile = null,
    string? Category = null);

public sealed record TftTraitBreakpoint(int MinUnits, int Style);

public sealed record TftTraitCatalogItem(
    string ApiName,
    string Name,
    string Locale,
    string? IconFile = null,
    string? IconUrl = null,
    IReadOnlyList<TftTraitBreakpoint>? Breakpoints = null);

public sealed record TftChampionInfo(
    string Id,
    string Name,
    int Cost,
    string Locale,
    string? ImageFile = null,
    IReadOnlyList<string>? Traits = null,
    string? IconUrl = null);

public sealed record TftPluginInstallProgress(
    string Phase,
    int Percent,
    int CompletedItems,
    int TotalItems);

public sealed record TftPluginManifest(
    string Version,
    string FileName,
    long Size,
    string Sha256,
    string? DownloadUrl = null);

public interface ITftAugmentAnalyzer
{
    Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null);

    Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeAsync(clip, ffmpegPath, cards, iconsDirectory, ct, onProgress);

    Task<TftAugmentReview> AnalyzeAsync(
        ClipRecord clip,
        string ffmpegPath,
        IReadOnlyList<TftAugmentCardInfo> cards,
        IReadOnlyList<TftChampionInfo> champions,
        IReadOnlyList<TftTraitCatalogItem> traits,
        string? iconsDirectory,
        CancellationToken ct,
        Action<TftAugmentReviewProgress>? onProgress = null) =>
        AnalyzeAsync(clip, ffmpegPath, cards, champions, iconsDirectory, ct, onProgress);
}

public static class TftAugmentEvents
{
    public const int PreRollSeconds = 25;
    public const int PostRollSeconds = 70;
    private static readonly string[] Stages = ["2-1", "3-2", "4-2"];

    public static string? StageOf(string label)
    {
        foreach (var stage in Stages)
        {
            if (label == $"增幅裝置 (Stage {stage})" || label == $"Stage {stage}")
                return stage;
        }
        return null;
    }

    public static bool IsAugmentEvent(string label) => StageOf(label) is not null || label == "增幅裝置";
}

public static class TftAugmentText
{
    public static string Normalize(string text) =>
        string.Concat(text.Normalize(System.Text.NormalizationForm.FormKC)
            .Where(character => char.IsLetterOrDigit(character) || character == '+')).ToLowerInvariant();
}
