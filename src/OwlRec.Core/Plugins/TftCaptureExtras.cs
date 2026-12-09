using System.Text.Json;
using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

// The recorder can mark highlights with no add-on. Enrichment owned by the
// verified Helper never starts or survives without this optional attachment.
internal interface ITftCaptureExtras : IAsyncDisposable
{
    void Start(int processId, Func<DateTimeOffset, double?> gameClock, CancellationToken ct,
        Func<(string RerollKey, string BuyXpKey)>? hotkeys);
    Task StopAsync();
    void Reset();
    IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
        double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents);
    IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset);
    TftFinalBoard? ReadFinalBoard(JsonElement player, string? setCoreName);
    int? ReadSetNumber(string? setCoreName);
    void WriteOwnedUpgrade(DetectedGameEvent ev, string name, int stars, string source);
}
