using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

// Keep the legacy live factory contract for compatible add-ons. The Core
// recorder does not require a plug-in to monitor match boundaries or save highlights.
public interface ITftLiveGameIntegration : IGameIntegration
{
    MatchResultInfo? LastMatchResult { get; }
    Task StartMonitoringAsync(int processId, string? executablePath, bool standaloneClient,
        Func<(string RerollKey, string BuyXpKey)> hotkeys, CancellationToken cancellationToken);
    IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
        double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents);
    IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset);
}
