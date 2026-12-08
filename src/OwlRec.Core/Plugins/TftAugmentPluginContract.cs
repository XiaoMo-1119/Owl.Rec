using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

public sealed record TftAugmentCardInfo(
    string Id,
    string Name,
    string? Description,
    string Locale,
    string? ImageFile = null,
    string? Category = null);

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
