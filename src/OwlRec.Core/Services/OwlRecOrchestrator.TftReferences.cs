using OwlRec.Core.Models;

namespace OwlRec.Core.Services;

public sealed partial class OwlRecOrchestrator
{
    private readonly TftReferenceStore _tftReferences;
    private readonly object _referenceGate = new();
    private readonly Dictionary<(int, string), DateTimeOffset> _referenceChecks = [];
    private readonly Queue<(int, string)> _viewedReferenceScopes = [];
    private Task _referenceWork = Task.CompletedTask;
    private DateTimeOffset _nextReferenceDiscovery;
    public event Action<int, string, int>? TftReferenceChanged;

    /// <summary>Cache-only read for a trusted optional page; a supplied scope cannot trigger network IO.</summary>
    public Task<TftReferencePack?> GetTftReferenceAsync(int setNumber, string? gamePatch) =>
        TftPluginFeaturesAvailable && TftReferenceProtocol.IsScope(setNumber, gamePatch)
            ? Task.Run(() => _tftReferences.Get(setNumber, gamePatch)) : Task.FromResult<TftReferencePack?>(null);

    private void RememberViewedReferenceScope(int set, string patch)
    {
        lock (_referenceGate)
        {
            if (_viewedReferenceScopes.Contains((set, patch))) return;
            if (_viewedReferenceScopes.Count == 4) _viewedReferenceScopes.Dequeue();
            _viewedReferenceScopes.Enqueue((set, patch));
            _nextReferenceDiscovery = default;
        }
    }

    // Run outside the capture gate. Only check scopes *observed by this recorder*, never infer
    // them from wall time, the running client's version, guide metadata or the release name.
    private void StartReferenceDiscovery(CancellationToken shutdown, bool manual = false)
    {
        if (!_tftAugmentCatalog.HostRefreshMayUseUserCache || GetTftPluginLifetime() is not { } plugin) return;
        var now = DateTimeOffset.UtcNow;
        lock (_referenceGate)
        {
            if (!_referenceWork.IsCompleted || (!manual && now < _nextReferenceDiscovery)) return;
            _nextReferenceDiscovery = now.AddMinutes(2);
            var viewed = _viewedReferenceScopes.ToArray();
            _referenceWork = Task.Run(async () =>
            {
                using var lease = plugin.TryAcquire();
                if (lease is null) return;
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(shutdown, plugin.Token);
                var ct = cancel.Token;
                bool Idle() => !ct.IsCancellationRequested && ReferenceEquals(GetTftPluginLifetime(), plugin) &&
                    GetSignedTftUpdateBlocker() is null;
                try
                {
                    if (!Idle()) return;
                    var recent = await _clipRepo.GetRecentTftReferenceScopesAsync(ct);
                    foreach (var (set, patch) in viewed.Concat(recent).Distinct().Take(8))
                    {
                        if (!Idle()) break;
                        var key = (set, patch);
                        if (!manual && _referenceChecks.TryGetValue(key, out var next) && now < next) continue;
                        var outcome = await _tftReferences.RefreshAsync(set, patch, Idle, ct);
                        if (_referenceChecks.Count >= 32 && !_referenceChecks.ContainsKey(key))
                            _referenceChecks.Remove(_referenceChecks.MinBy(x => x.Value).Key);
                        _referenceChecks[key] = now.AddMinutes(outcome == TftReferenceUpdate.Deferred ? 2 :
                            outcome == TftReferenceUpdate.Rejected ? 30 : 360);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                { /* Missing/offline sources do not touch recording, saved evidence or packaged data. */ }
            });
        }
    }

    internal Task ReferenceWork { get { lock (_referenceGate) return _referenceWork; } }

    internal static IReadOnlyList<TftAugmentRound> ReferenceAugmentDisplay(IReadOnlyList<TftAugmentRound> rounds,
        TftReferencePack reference, string language)
    {
        var byId = reference.Augments.ToDictionary(a => a.Id, StringComparer.Ordinal);
        TftAugmentChoice? Project(TftAugmentChoice? choice) =>
            choice?.CatalogId is { Length: > 0 } id && byId.TryGetValue(id, out var row) &&
            row.Locales.TryGetValue(language, out var entry)
                ? choice with { Name = entry.Name, Description = entry.Description } : choice;
        return rounds.Select(r => r with
        {
            Selected = Project(r.Selected),
            Slots = r.Slots.Select(s => s with
            {
                Initial = Project(s.Initial), Replacements = s.Replacements.Select(c => Project(c)!).ToArray()
            }).ToArray()
        }).ToArray();
    }
}
