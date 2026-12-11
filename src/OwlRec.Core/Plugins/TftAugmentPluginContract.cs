using System.Text.Json.Serialization;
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

public sealed record TftTraitCatalogItem
{
    [JsonConstructor]
    public TftTraitCatalogItem(
        string ApiName,
        string Name,
        string Locale,
        string? IconFile = null,
        string? IconUrl = null,
        IReadOnlyList<TftTraitBreakpoint>? Breakpoints = null,
        IReadOnlyList<string>? Aliases = null)
    {
        this.ApiName = ApiName;
        this.Name = Name;
        this.Locale = Locale;
        this.IconFile = IconFile;
        this.IconUrl = IconUrl;
        this.Breakpoints = Breakpoints;
        this.Aliases = Aliases;
    }

    // Binary-compatible overload for older TFT plugin DLLs
    public TftTraitCatalogItem(
        string ApiName,
        string Name,
        string Locale,
        string? IconFile,
        string? IconUrl,
        IReadOnlyList<TftTraitBreakpoint>? Breakpoints)
        : this(ApiName, Name, Locale, IconFile, IconUrl, Breakpoints, null) { }

    public string ApiName { get; init; }
    public string Name { get; init; }
    public string Locale { get; init; }
    public string? IconFile { get; init; }
    public string? IconUrl { get; init; }
    public IReadOnlyList<TftTraitBreakpoint>? Breakpoints { get; init; }
    public IReadOnlyList<string>? Aliases { get; init; }
}

public sealed record TftChampionInfo
{
    [JsonConstructor]
    public TftChampionInfo(
        string Id,
        string Name,
        int Cost,
        string Locale,
        string? ImageFile = null,
        IReadOnlyList<string>? Traits = null,
        string? IconUrl = null)
    {
        this.Id = Id;
        this.Name = Name;
        this.Cost = Cost;
        this.Locale = Locale;
        this.ImageFile = ImageFile;
        this.Traits = Traits;
        this.IconUrl = IconUrl;
    }

    // Binary-compatible overload for older TFT plugin DLLs
    public TftChampionInfo(string Id, string Name, int Cost, string Locale, string? ImageFile)
        : this(Id, Name, Cost, Locale, ImageFile, null, null) { }

    public string Id { get; init; }
    public string Name { get; init; }
    public int Cost { get; init; }
    public string Locale { get; init; }
    public string? ImageFile { get; init; }
    public IReadOnlyList<string>? Traits { get; init; }
    public string? IconUrl { get; init; }
}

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

public sealed record TftReviewScope(
    bool IncludeAugments = true,
    bool IncludeShop = true,
    bool IncludeTraits = true)
{
    public static TftReviewScope All { get; } = new(true, true, true);
    public bool HasAny => IncludeAugments || IncludeShop || IncludeTraits;
    public double? WaveStart { get; init; }
    public double? WaveEnd { get; init; }
}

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

    Task<TftAugmentReview> AnalyzeAsync(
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
        AnalyzeAsync(clip, ffmpegPath, cards, champions, traits, iconsDirectory, ct, onProgress);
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
