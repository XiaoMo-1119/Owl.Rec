using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Games;

internal sealed partial class TftAugmentCatalog
{
    // Riot Data Dragon's live Set 19 item index. Do not map a renamed/old ID by
    // display name or assume art has the same meaning in another set.
    internal const string BoardItemArtBuild = "16.24.1";
    private const string ItemArtRoot = "https://ddragon.leagueoflegends.com/cdn/" + BoardItemArtBuild;
    private const string ItemIndexFile = "tft-item.json";
    private const int MaxItemIndexBytes = 512 * 1024;
    private const int MaxItemPngBytes = 256 * 1024;
    private static readonly HttpClient BoardItemHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = Timeout.InfiniteTimeSpan };

    // A cold connection to Riot can take more than five seconds to deliver a
    // perfectly valid PNG. The per-attempt deadline is still enforced below.
    private static readonly TimeSpan ItemArtRequestTimeout = TimeSpan.FromSeconds(12);

    private readonly SemaphoreSlim _itemArtWarmGate = new(1, 1);
    private readonly object _itemArtIndexGate = new();
    private (long Length, long Ticks)? _itemArtIndexStamp;
    private HashSet<string> _itemArtIndex = new(StringComparer.Ordinal);
    private string ItemArtDir => Path.Combine(UserCacheRoot, "item-icons-" + BoardItemArtBuild);
    private string ItemArtIndexPath => Path.Combine(ItemArtDir, ItemIndexFile);

    private static bool IsItemArtId(string? id) => id is { Length: > 0 and <= 100 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static IEnumerable<string> TrustedSet19BoardItemIds(TftFinalBoard board)
    {
        if (board.Units.Count is 0 or > 40 || board.SetNumber is not (null or 19)) yield break;
        var hasSet = board.SetNumber == 19;
        foreach (var unit in board.Units)
        {
            // Missing set metadata may be recovered from this unit's Set 19 Riot champion ID.
            if (unit is null || (!hasSet && !IsBoardId(unit.ChampionId)) ||
                unit.ItemIds is not { Count: > 0 and <= 20 }) continue;
            foreach (var id in unit.ItemIds)
                if (IsItemArtId(id)) yield return id;
        }
    }

    private static HashSet<string> ParseBoardItemArtIndex(byte[] data)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(data);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
            type.GetString() != "tft-item" ||
            !doc.RootElement.TryGetProperty("data", out var items) || items.ValueKind != JsonValueKind.Object) return ids;
        foreach (var item in items.EnumerateObject())
        {
            var node = item.Value;
            if (node.ValueKind != JsonValueKind.Object || !IsItemArtId(item.Name) ||
                !node.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() != item.Name ||
                !node.TryGetProperty("image", out var img) || img.ValueKind != JsonValueKind.Object ||
                !img.TryGetProperty("group", out var group) || group.ValueKind != JsonValueKind.String ||
                group.GetString() != "tft-item" ||
                !img.TryGetProperty("full", out var file) || file.ValueKind != JsonValueKind.String ||
                file.GetString() != item.Name + ".png") continue;
            ids.Add(item.Name);
            if (ids.Count > 1024) return new(StringComparer.Ordinal);
        }
        return ids;
    }

    private HashSet<string> ReadLocalBoardItemArtIndex()
    {
        lock (_itemArtIndexGate)
        {
            var indexPath = ItemArtIndexPath;
            if (!PlainFile(indexPath, MaxItemIndexBytes, out var info))
            {
                _itemArtIndexStamp = null;
                _itemArtIndex = new(StringComparer.Ordinal);
                return _itemArtIndex;
            }
            var stamp = (info!.Length, info.LastWriteTimeUtc.Ticks);
            if (_itemArtIndexStamp == stamp) return _itemArtIndex;
            try
            {
                using var stream = File.OpenRead(indexPath);
                if (stream.Length is <= 0 or > MaxItemIndexBytes) return new(StringComparer.Ordinal);
                var data = new byte[(int)stream.Length];
                stream.ReadExactly(data);
                _itemArtIndex = ParseBoardItemArtIndex(data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _itemArtIndex = new(StringComparer.Ordinal);
            }
            _itemArtIndexStamp = stamp;
            return _itemArtIndex;
        }
    }

    internal async Task<byte[]?> CachedBoardItemAsync(string id, int? set, CancellationToken ct)
    {
        if (!MayUseUserCache || !IsExplicitlyInstalled || set != 19 || !IsItemArtId(id) ||
            !ReadLocalBoardItemArtIndex().Contains(id)) return null;
        var art = await ReadArtAsync(ItemArtDir, id + ".png", ct, square: true, maxBytes: MaxItemPngBytes);
        return IsVerifiedItemIcon(art) ? art : null;
    }

    private static bool IsVerifiedItemIcon(byte[]? data)
    {
        if (data is not { Length: >= 33 and <= MaxItemPngBytes } ||
            !data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !data.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return false;
        var w = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
        var h = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
        return w == h && w is > 0 and <= 512;
    }

    // This is called off the UI/HTTP path. Only public CDN asset paths are requested:
    // no clips, identifiers for a player or match, cookies, or upload.
    internal async Task<bool> WarmBoardItemArtAsync(IEnumerable<string> itemIds, Func<bool> isIdle, CancellationToken ct,
        HttpClient? testingHttp = null, Action<string>? onCommitted = null, bool requestedByReview = false)
    {
        if (!MayUseUserCache || !IsExplicitlyInstalled || !isIdle()) return false;
        var ids = itemIds.Where(IsItemArtId).Distinct(StringComparer.Ordinal).Take(64).ToArray();
        if (ids.Length == 0) return false;
        var written = 0;
        await _itemArtWarmGate.WaitAsync(ct);
        try
        {
            if (!CanWarm()) return false;
            for (var folder = new DirectoryInfo(ItemArtDir); folder is not null; folder = folder.Parent)
                if (IsLinked(folder.FullName)) return false;

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(requestedByReview ? 75 : 40));
            var token = budget.Token;
            var http = testingHttp ?? BoardItemHttp;
            var known = ReadLocalBoardItemArtIndex();
            if (known.Count == 0)
            {
                var data = await DownloadLimitedAsync(http, "data/en_US/" + ItemIndexFile, MaxItemIndexBytes, token, ItemArtRequestTimeout, retryTransient: true);
                if (data is null || (known = ParseBoardItemArtIndex(data)).Count == 0 || !CanWarm()) return false;
                Directory.CreateDirectory(ItemArtDir);
                await WriteBytesAtomicAsync(ItemArtIndexPath, data, token);
                lock (_itemArtIndexGate) _itemArtIndexStamp = null;
            }

            var paths = ids.Where(known.Contains);
            await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token },
                async (id, cancellation) =>
                {
                    if (!CanWarm() || await CachedBoardItemAsync(id, 19, cancellation) is not null) return;
                    var file = id + ".png";
                    var data = await DownloadLimitedAsync(http, "img/tft-item/" + file, MaxItemPngBytes, cancellation, ItemArtRequestTimeout, retryTransient: true);
                    if (IsVerifiedItemIcon(data) && CanWarm())
                    {
                        await WriteBytesAtomicAsync(Path.Combine(ItemArtDir, file), data!, cancellation);
                        Interlocked.Increment(ref written);
                        // The cache file is visible before readiness; unrelated
                        // thumbnails can stay idle even while more icons download.
                        onCommitted?.Invoke(id);
                    }
                });
        }
        catch (OperationCanceledException) { } // Notify views of any icons committed before the pause.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException) { }
        finally { _itemArtWarmGate.Release(); }
        return written > 0;

        bool CanWarm() => IsExplicitlyInstalled && isIdle() && !IsLinked(ItemArtDir) && !IsLinked(UserCacheRoot);
    }

    private static async Task<byte[]?> DownloadLimitedAsync(HttpClient http, string relative, int max, CancellationToken ct,
        TimeSpan? deadline = null, bool retryTransient = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(deadline ?? TimeSpan.FromSeconds(5));
            try
            {
                using var response = await http.GetAsync(ItemArtRoot + "/" + relative, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    if (response.Content.Headers.ContentLength > max) return null;
                    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                    using var buffer = new MemoryStream();
                    var chunk = new byte[8192];
                    for (int n; (n = await stream.ReadAsync(chunk, timeout.Token)) != 0;)
                    {
                        if (buffer.Length + n > max) return null;
                        buffer.Write(chunk, 0, n);
                    }
                    return buffer.ToArray();
                }

                // A missing path, rate-limited CDN, redirect, or invalid body
                // isn't a reason to repeatedly request the same asset.
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or
                    HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)) return null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is HttpRequestException or IOException) { }
            if (!retryTransient || attempt > 0) return null;
            await Task.Delay(250, ct);
        }
    }
}
