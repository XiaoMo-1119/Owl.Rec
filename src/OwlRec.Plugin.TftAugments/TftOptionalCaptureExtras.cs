using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Plugin.TftAugments;

internal sealed class TftOptionalCaptureExtras : ITftCaptureExtras
{
    private readonly TftAugmentClickTracker _tracker = new();

    public void Start(int processId, Func<DateTimeOffset, double?> gameClock, CancellationToken ct,
        Func<(string RerollKey, string BuyXpKey)>? hotkeys) => _tracker.Start(processId, gameClock, ct, hotkeys);
    public Task StopAsync() => _tracker.StopAsync();
    public void Reset() => _tracker.Reset();

    public IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
        double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents) => chapterOffset is { } offset
        ? TftAugmentClickTracker.MapToChapter(_tracker.GetSnapshot(), start, duration, offset)
        : TftAugmentClickTracker.MapToSingleRange(_tracker.GetSnapshot(), start, duration, clipEvents);
    public IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset) =>
        chapterOffset is { } offset
            ? TftAugmentClickTracker.MapShopActionsToChapter(_tracker.GetShopActionHintsSnapshot(), start, duration, offset)
            : TftAugmentClickTracker.MapShopActionsToSingleRange(_tracker.GetShopActionHintsSnapshot(), start, duration);

    public TftFinalBoard? ReadFinalBoard(JsonElement player, string? setCoreName) => TftFinalBoardReader.Read(player, setCoreName);
    public int? ReadSetNumber(string? setCoreName) => TftFinalBoardReader.ReadSetNumber(setCoreName);
    public void WriteOwnedUpgrade(DetectedGameEvent ev, string name, int stars, string source) =>
        TftOwnedUpgradeInterop.Write(ev, name, stars, source);
    public ValueTask DisposeAsync() => _tracker.DisposeAsync();
}
