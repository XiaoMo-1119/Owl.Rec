using OwlRec.Core.Games;
using OwlRec.Core.Models;

namespace OwlRec.Core.Plugins;

// Native monitoring is an optional capability, not a requirement for existing analysis-only DLLs.
public interface ITftLiveGameIntegration : IGameIntegration
{
    MatchResultInfo? LastMatchResult { get; }
    Task StartMonitoringAsync(int processId, string? executablePath, bool standaloneClient,
        Func<(string RerollKey, string BuyXpKey)> hotkeys, CancellationToken cancellationToken);
    IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
        double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents);
    IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset);
}
