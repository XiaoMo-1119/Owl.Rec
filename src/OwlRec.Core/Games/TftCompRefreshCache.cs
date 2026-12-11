using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

/// <summary>Demand-driven provider revalidation; no background jobs and no review/clip access.</summary>
internal sealed class TftCompRefreshCache(HttpClient http, Func<DateTimeOffset>? clock = null)
{
    private const int MaxBodyBytes = 8 * 1024 * 1024;
    private const int AcademyParserRevision = 1;
    private static readonly TimeSpan ManualInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AutomaticInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(2);
    private readonly Slot _academy = new();
    private readonly Slot _choko = new();

    private sealed class Slot
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly Dictionary<string, Snapshot?> ByPath = new(StringComparer.Ordinal);
    }

    private sealed record Snapshot(string Provider, int Set, TftCompCatalogEntry[] Entries,
        DateTimeOffset? CheckedAtUtc = null, DateTimeOffset? VerifiedAtUtc = null, DateTimeOffset? RetryAtUtc = null,
        string? ETag = null, DateTimeOffset? LastModifiedUtc = null, bool Failed = false, int FailureCount = 0,
        DateTimeOffset? PublishedAtUtc = null, int ParserRevision = 0);

    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    public async Task<TftCompCatalogResult> LoadAsync(
        string root, string? selected, Func<string, TftCompCatalogEntry[]> parse, bool forceRefresh, CancellationToken ct)
    {
        var provider = TftCompSources.Select(selected);
        var endpoint = provider == TftCompSources.Academy ? TftCompSources.AcademyFeed : "https://www.chokomkp.com/data/s19/site-data.json";
        var slot = provider == TftCompSources.Academy ? _academy : _choko;
        var path = Path.Combine(root, $"comps-s{TftCompSources.Set}-{provider}-v3.json");
        await slot.Gate.WaitAsync(ct);
        try
        {
            if (!slot.ByPath.TryGetValue(path, out var previous))
            {
                previous = await LoadSnapshotAsync(path, provider, ct);
                // Old parsed Academy boards may be missing guides. Keep their
                // offline fallback, but fetch the body once, not another 304.
                if (provider == TftCompSources.Academy && previous is { ParserRevision: < AcademyParserRevision })
                    previous = previous with { ParserRevision = AcademyParserRevision, RetryAtUtc = null,
                        ETag = null, LastModifiedUtc = null, Failed = true, FailureCount = 0 };
                slot.ByPath[path] = previous;
            }

            var now = Now;
            if (previous is not null &&
                (previous.RetryAtUtc > now ||
                 (!forceRefresh && !previous.Failed && previous.VerifiedAtUtc is { } verified &&
                  now >= verified && now - verified < AutomaticInterval)))
                return Result(previous, live: false);

            var retryAt = now + FailureBackoff;
            var failures = Math.Clamp(previous?.FailureCount ?? 0, 0, 4);
            if (failures > 0)
                retryAt = now + TimeSpan.FromMinutes(FailureBackoff.TotalMinutes * (1 << failures));

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                if (previous is { Entries.Length: > 0, VerifiedAtUtc: not null })
                {
                    if (EntityTagHeaderValue.TryParse(previous.ETag, out var tag) && tag.Tag != "*")
                        request.Headers.IfNoneMatch.Add(tag);
                    if (previous.LastModifiedUtc is { } modified)
                        request.Headers.IfModifiedSince = modified;
                }

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var checkedAt = Now;
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var advised = response.Headers.RetryAfter?.Date;
                    if (advised is null && response.Headers.RetryAfter?.Delta is { } delay && delay > TimeSpan.Zero)
                        advised = delay < DateTimeOffset.MaxValue - checkedAt ? checkedAt + delay : DateTimeOffset.MaxValue;
                    if (advised > retryAt) retryAt = advised.Value;
                }
                else if (response.StatusCode == HttpStatusCode.NotModified &&
                         previous is { Entries.Length: > 0, VerifiedAtUtc: not null } &&
                         (request.Headers.IfNoneMatch.Count > 0 || request.Headers.IfModifiedSince is not null))
                {
                    var fresh = previous with
                    {
                        CheckedAtUtc = checkedAt, VerifiedAtUtc = checkedAt, RetryAtUtc = checkedAt + ManualInterval,
                        ETag = response.Headers.ETag?.ToString() ?? previous.ETag,
                        LastModifiedUtc = response.Content.Headers.LastModified ?? previous.LastModifiedUtc,
                        Failed = false, FailureCount = 0
                    };
                    return await SaveResultAsync(fresh, live: true);
                }
                else if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentRange is null)
                {
                    var json = await ReadBoundedAsync(response.Content, timeout.Token);
                    using var document = JsonDocument.Parse(json);
                    var payload = document.RootElement;
                    if (!DeclaresPartialResult(payload))
                    {
                        var freshEntries = TftCompSources.Valid(parse(json), provider)
                            .DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToArray();
                        DateTimeOffset? publishedAt = null;
                        // Choko publishes a versioned, self-contained bundle. Check that bundle instead of
                        // comparing its size to the old meta. Academy does not have the same contract.
                        if (freshEntries.Length > 0 &&
                            (provider == TftCompSources.Choko
                                ? IsCompleteChokoBundle(payload, freshEntries, out publishedAt) &&
                                  (previous?.PublishedAtUtc is not { } priorPublication ||
                                   publishedAt > priorPublication ||
                                   (publishedAt == priorPublication && freshEntries.Length >= previous.Entries.Length))
                                : previous is null || freshEntries.Length * 4 >= previous.Entries.Length * 3))
                        {
                            checkedAt = Now;
                            var fresh = new Snapshot(provider, TftCompSources.Set, freshEntries,
                                checkedAt, checkedAt, checkedAt + ManualInterval, response.Headers.ETag?.ToString(),
                                response.Content.Headers.LastModified, PublishedAtUtc: publishedAt,
                                ParserRevision: provider == TftCompSources.Academy ? AcademyParserRevision : 0);
                            return await SaveResultAsync(fresh, live: true);
                        }
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is
                HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or
                InvalidOperationException or FormatException or ArgumentException)
            {
                // Departure from the expected feed shape is an offline result, not a valid refresh.
            }

            ct.ThrowIfCancellationRequested();
            return await SaveResultAsync((previous ?? new Snapshot(provider, TftCompSources.Set, [],
                ParserRevision: provider == TftCompSources.Academy ? AcademyParserRevision : 0)) with
            {
                CheckedAtUtc = Now, RetryAtUtc = retryAt, Failed = true, FailureCount = failures + 1
            }, live: false);

            async Task<TftCompCatalogResult> SaveResultAsync(Snapshot snapshot, bool live)
            {
                ct.ThrowIfCancellationRequested();
                slot.ByPath[path] = snapshot;
                await WriteSnapshotAsync(path, snapshot, ct);
                return Result(snapshot, live);
            }
        }
        finally { slot.Gate.Release(); }
    }

    private static TftCompCatalogResult Result(Snapshot snapshot, bool live) => new(snapshot.Provider,
        live ? "live" : snapshot.Entries.Length == 0 ? "unavailable" : snapshot.Failed ? "stale" : "cached",
        snapshot.Entries)
    {
        CheckedAtUtc = snapshot.CheckedAtUtc,
        VerifiedAtUtc = snapshot.VerifiedAtUtc
    };

    private static async Task<Snapshot?> LoadSnapshotAsync(string path, string provider, CancellationToken ct)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxBodyBytes)
            {
                var current = JsonSerializer.Deserialize<Snapshot>(await File.ReadAllTextAsync(path, ct), OwlJsonOptions.Default);
                if (current is { } snapshot && snapshot.Provider == provider && snapshot.Set == TftCompSources.Set)
                {
                    var valid = TftCompSources.Valid(snapshot.Entries, provider);
                    if (valid.Length > 0 || snapshot is { Failed: true, Entries.Length: 0 })
                        return snapshot with { Entries = valid };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }

        // Migrate old boards without inventing a timestamp or pretending they came from an HTTP check.
        var dir = Path.GetDirectoryName(path)!;
        foreach (var older in new[] { Path.Combine(dir, $"comps-s{TftCompSources.Set}-{provider}-v2.json"), Path.Combine(dir, "comps-v1.json") })
        {
            try
            {
                if (!File.Exists(older) || new FileInfo(older).Length > MaxBodyBytes) continue;
                var entries = TftCompSources.Valid(JsonSerializer.Deserialize<TftCompCatalogEntry[]>(
                    await File.ReadAllTextAsync(older, ct), OwlJsonOptions.Default), provider);
                if (entries.Length > 0) return new(provider, TftCompSources.Set, entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }

    private static async Task WriteSnapshotAsync(string path, Snapshot snapshot, CancellationToken ct)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.Serialize(snapshot, OwlJsonOptions.Default);
            if (Encoding.UTF8.GetByteCount(json) > MaxBodyBytes) return;
            await File.WriteAllTextAsync(temporary, json, ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxBodyBytes) throw new InvalidDataException("Catalog too large.");
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[32768];
        for (int n; (n = await stream.ReadAsync(chunk, ct)) != 0;)
        {
            if (buffer.Length + n > MaxBodyBytes) throw new InvalidDataException("Catalog too large.");
            buffer.Write(chunk, 0, n);
        }
        if (content.Headers.ContentEncoding.Count == 0 && content.Headers.ContentLength is long declared &&
            buffer.Length != declared)
            throw new InvalidDataException("Incomplete catalog body.");
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static bool IsCompleteChokoBundle(JsonElement root, TftCompCatalogEntry[] entries, out DateTimeOffset? publishedAt)
    {
        publishedAt = null;
        if (String(root, "schema") != "choko-lab/site@1" ||
            !Property(root, "patch", JsonValueKind.Object, out var patch) ||
            !Property(patch, "set", JsonValueKind.Number, out var set) || !set.TryGetInt32(out var setNumber) ||
            setNumber != TftCompSources.Set ||
            !Property(root, "times", JsonValueKind.Object, out var times) ||
            !Property(times, "publishedAt", JsonValueKind.String, out var stamp) ||
            !stamp.TryGetDateTimeOffset(out var publication) ||
            !Property(root, "gamedata", JsonValueKind.Object, out var gameData) ||
            !Property(gameData, "champions", JsonValueKind.Array, out var champions) ||
            !Property(gameData, "traits", JsonValueKind.Array, out var traits) ||
            !Property(root, "comps", JsonValueKind.Array, out var comps) ||
            comps.GetArrayLength() != entries.Length)
            return false;

        var traitKeys = traits.EnumerateArray().Select(t => String(t, "key")).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var championKeys = champions.EnumerateArray().Where(c =>
                Property(c, "traits", JsonValueKind.Array, out var unitTraits) && unitTraits.GetArrayLength() > 0 &&
                unitTraits.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String && traitKeys.Contains(t.GetString()!)))
            .Select(c => String(c, "key")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = entries.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in comps.EnumerateArray())
        {
            if (String(comp, "id") is not { } id || !remaining.Remove(id) ||
                !Property(comp, "boards", JsonValueKind.Object, out var boards))
                return false;
            var hasBoard = false;
            foreach (var board in boards.EnumerateObject())
            {
                if (!Property(board.Value, "units", JsonValueKind.Array, out var units))
                    return false;
                var hasChampion = false;
                foreach (var unit in units.EnumerateArray())
                {
                    if (String(unit, "key") is { } key && championKeys.Contains(key))
                        hasChampion = true;
                    // Choko includes non-champion plant tiles without a key in these boards.
                    else if (unit.ValueKind != JsonValueKind.Object || unit.TryGetProperty("key", out _) ||
                             String(unit, "plant") is null)
                        return false;
                }
                if (!hasChampion) return false;
                hasBoard = true;
            }
            if (!hasBoard) return false;
        }
        if (remaining.Count != 0) return false;
        publishedAt = publication.ToUniversalTime();
        return true;

        static string? String(JsonElement element, string name) =>
            Property(element, name, JsonValueKind.String, out var value) &&
            value.GetString()?.Trim() is { Length: > 0 } text ? text : null;

        static bool Property(JsonElement element, string name, JsonValueKind kind, out JsonElement value)
        {
            value = default;
            return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value) &&
                value.ValueKind == kind;
        }
    }

    private static bool DeclaresPartialResult(JsonElement root) =>
        root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("partial", out var partial) && partial.ValueKind == JsonValueKind.True) ||
            (root.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True) ||
            (root.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(cursor.GetString()));
}
