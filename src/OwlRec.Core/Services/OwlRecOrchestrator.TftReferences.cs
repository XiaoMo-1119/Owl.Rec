using OwlRec.Core.Models;

namespace OwlRec.Core.Services;

public sealed record TftReferenceDataRevision(int SetNumber, string GamePatch, int Revision);
public sealed record TftReferenceDataStatus(string State, IReadOnlyList<TftReferenceDataRevision> Revisions, bool HasFallbackScopes);

public sealed partial class OwlRecOrchestrator
{
    private readonly TftReferenceStore _tftReferences;
    private readonly object _referenceGate = new();
    private readonly Dictionary<(int, string), DateTimeOffset> _referenceChecks = [];
    private readonly Queue<(int, string)> _viewedReferenceScopes = [];
    private Task _referenceWork = Task.CompletedTask;
    private DateTimeOffset _nextReferenceDiscovery;
    private string _referencePhase = "idle";
    private bool _retryManualReference;
    private bool _runningManualReference;
    public event Action<int, string, int>? TftReferenceChanged;
    public event Action? TftReferenceStatusChanged;

    /// <summary>Cache-only read for a trusted optional page; a supplied scope cannot trigger network IO.</summary>
    public Task<TftReferencePack?> GetTftReferenceAsync(int setNumber, string? gamePatch) =>
        TftPluginFeaturesAvailable && TftReferenceProtocol.IsScope(setNumber, gamePatch)
            ? Task.Run(() => _tftReferences.Get(setNumber, gamePatch)) : Task.FromResult<TftReferencePack?>(null);

    /// <summary>Projection for the installed Helper card; never requests data from the feed.</summary>
    public Task<TftReferenceDataStatus?> GetTftReferenceDataStatusAsync() =>
        GetTftPluginLifetime() is { } plugin ? Task.Run<TftReferenceDataStatus?>(async () =>
        {
            using var lease = plugin.TryAcquire();
            if (lease is null) return null;
            try
            {
                if (!_tftReferences.CanUseCache) return new("unavailable", [], false);
                (int, string)[] viewed;
                lock (_referenceGate) viewed = _viewedReferenceScopes.ToArray();
                var scopes = await ReadKnownReferenceScopesAsync(viewed, plugin.Token);
                var revisions = new List<TftReferenceDataRevision>(scopes.Length);
                foreach (var (set, patch) in scopes)
                {
                    plugin.Token.ThrowIfCancellationRequested();
                    if (_tftReferences.Get(set, patch) is { } pack)
                        revisions.Add(new(pack.SetNumber, pack.GamePatch, pack.Revision));
                }
                if (!ReferenceEquals(GetTftPluginLifetime(), plugin) || plugin.Token.IsCancellationRequested) return null;
                string phase;
                lock (_referenceGate) phase = _referencePhase;
                var state = scopes.Length == 0 ? "noScope" : phase switch
                {
                    "checking" or "deferred" or "unavailable" => phase,
                    "updated" when revisions.Count != 0 => phase,
                    _ => revisions.Count == 0 ? "missing" : "verified"
                };
                return new(state, revisions, revisions.Count > 0 && revisions.Count < scopes.Length);
            }
            catch (OperationCanceledException) when (plugin.Token.IsCancellationRequested) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                return ReferenceEquals(GetTftPluginLifetime(), plugin) ? new("unavailable", [], false) : null;
            }
        }) : Task.FromResult<TftReferenceDataStatus?>(null);

    private async Task<(int, string)[]> ReadKnownReferenceScopesAsync((int, string)[] viewed, CancellationToken ct) =>
        viewed.Concat(await _clipRepo.GetRecentTftReferenceScopesAsync(ct)).Distinct().Take(8).ToArray();

    private void ReportReferencePhase(TftPluginLifetime plugin, string phase, bool retryManual = false)
    {
        bool changed;
        lock (_referenceGate)
        {
            if (!ReferenceEquals(GetTftPluginLifetime(), plugin) || plugin.Token.IsCancellationRequested) return;
            changed = _referencePhase != phase;
            _referencePhase = phase;
            if (retryManual)
            {
                _retryManualReference = true;
                _nextReferenceDiscovery = DateTimeOffset.UtcNow.Add(TftPluginIdleRecheck);
            }
        }
        if (changed) TftReferenceStatusChanged?.Invoke();
    }

    private void ResetReferencePhase()
    {
        lock (_referenceGate)
        {
            _referencePhase = "idle";
            _retryManualReference = false;
            _nextReferenceDiscovery = default;
        }
    }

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
            if (!_referenceWork.IsCompleted)
            {
                // A forced check joining an ordinary tick must not be lost
                // if that tick skips scopes that were checked recently.
                if (manual && !_runningManualReference)
                {
                    _retryManualReference = true;
                    _nextReferenceDiscovery = now;
                }
                return;
            }
            if (!manual && now < _nextReferenceDiscovery) return;
            _nextReferenceDiscovery = now.AddMinutes(2);
            var force = manual || _retryManualReference;
            _retryManualReference = false;
            _runningManualReference = force;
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
                    if (!_tftReferences.CanUseCache) { ReportReferencePhase(plugin, "unavailable"); return; }
                    if (!Idle())
                    {
                        if (force && !ct.IsCancellationRequested) ReportReferencePhase(plugin, "deferred", retryManual: true);
                        return;
                    }
                    var scopes = await ReadKnownReferenceScopesAsync(viewed, ct);
                    var due = scopes.Where(scope => force || !_referenceChecks.TryGetValue(scope, out var next) || now >= next).ToArray();
                    if (due.Length == 0)
                    {
                        if (force) ReportReferencePhase(plugin, "idle");
                        return;
                    }
                    bool updated = false, rejected = false, deferred = false;
                    foreach (var key in due)
                    {
                        if (!Idle()) { deferred = true; break; }
                        ReportReferencePhase(plugin, "checking");
                        var (set, patch) = key;
                        var outcome = await _tftReferences.RefreshAsync(set, patch, Idle, ct);
                        updated |= outcome == TftReferenceUpdate.Updated;
                        rejected |= outcome == TftReferenceUpdate.Rejected;
                        deferred |= outcome == TftReferenceUpdate.Deferred;
                        if (_referenceChecks.Count >= 32 && !_referenceChecks.ContainsKey(key))
                            _referenceChecks.Remove(_referenceChecks.MinBy(x => x.Value).Key);
                        _referenceChecks[key] = now.AddMinutes(outcome == TftReferenceUpdate.Deferred ? 2 :
                            outcome == TftReferenceUpdate.Rejected ? 30 : 360);
                    }
                    if (ct.IsCancellationRequested) return;
                    var waiting = deferred && !Idle();
                    ReportReferencePhase(plugin, waiting ? "deferred" : updated ? "updated" : rejected || deferred ? "unavailable" : "idle",
                        retryManual: waiting && force);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                { ReportReferencePhase(plugin, "unavailable"); }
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
