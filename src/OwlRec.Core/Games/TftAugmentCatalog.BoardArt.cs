using System.Buffers.Binary;
using System.Text.Json;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Games;

internal sealed partial class TftAugmentCatalog
{
    // Art is resolved from a completed install and its existing local catalog only.
    // Browsing a list (including cold-cache misses) must never resolve a patch or call an external service.
    private readonly object _boardArtIndexGate = new();
    private (long, long, long, long)? _boardArtCatalogStamp;
    private Dictionary<string, string[]> _boardArtIndex = new(StringComparer.Ordinal);
    private const int MaxArtBytes = 4 * 1024 * 1024;
    private const int MaxBoardPortraitIndexBytes = 512 * 1024;
    private const int MaxBoardPortraitBytes = 256 * 1024;
    private readonly SemaphoreSlim _boardPortraitWarmGate = new(1, 1);
    private readonly object _officialPortraitIndexGate = new();
    private (long Length, long Ticks)? _officialPortraitIndexStamp;
    private HashSet<string> _officialPortraitIds = new(StringComparer.Ordinal);
    private string BoardPortraitDirectory => Path.Combine(UserCacheRoot, "board-portraits-" + BoardItemArtBuild);
    private string BoardPortraitIndexPath => Path.Combine(BoardPortraitDirectory, "tft-champion.json");

    internal static bool IsSafeArtFile(string? value) =>
        value is { Length: > 4 and <= 160 } && ValidIconName(value) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '+' or '-');

    private static bool IsBoardId(string? id) =>
        id is { Length: > 3 and <= 100 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        (id.StartsWith("TFT19_", StringComparison.OrdinalIgnoreCase) ||
         id.StartsWith("DA_", StringComparison.OrdinalIgnoreCase) &&
         (id.StartsWith("DA_19_", StringComparison.OrdinalIgnoreCase) || id.EndsWith("19", StringComparison.Ordinal) ||
          id.Contains("19_", StringComparison.Ordinal)));

    // The official Set 19 index uses the exact Riot ID. Never match a display name, or a prefix-stripped ID.
    private Dictionary<string, string[]> ReadBoardArtIndex()
    {
        var sources = new[] { ChampionsPath, MayUseUserCache ? CacheChampionsPath : null };
        lock (_boardArtIndexGate)
        {
            static (long, long) Stamp(string? source)
            {
                if (source is null || !PlainFile(source, 4 * 1024 * 1024, out var info)) return (0, 0);
                return (info!.Length, info.LastWriteTimeUtc.Ticks);
            }
            var (s1, t1) = Stamp(sources[0]); var (s2, t2) = Stamp(sources[1]);
            var stamp = (s1, t1, s2, t2);
            if (_boardArtCatalogStamp == stamp) return _boardArtIndex;
            var files = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                if (source is null || !PlainFile(source, 4 * 1024 * 1024, out _)) continue;
                try
                {
                    using var stream = File.OpenRead(source);
                    if (stream.Length > 4 * 1024 * 1024) continue;
                    var entries = JsonSerializer.Deserialize<TftChampionInfo[]>(stream, OwlJsonOptions.Default);
                    if (entries is null || entries.Length > 8192) continue;
                    foreach (var e in entries)
                    {
                        if (e is null || !IsBoardId(e.Id) || !IsSafeArtFile(e.ImageFile)) continue;
                        // Older catalogs expose only image.full (splash). These two encodings
                        // identify the same unit; no foreign filename from a stale cache can attach.
                        if (e.ImageFile != e.Id + ".png" && e.ImageFile != e.Id + "_Splash.png") continue;
                        if (!files.TryGetValue(e.Id, out var known)) files[e.Id] = known = new(StringComparer.Ordinal);
                        known.Add(e.ImageFile!);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
            _boardArtIndex = files.ToDictionary(k => k.Key, k => k.Value.OrderBy(x => x.Length).ToArray(), StringComparer.Ordinal);
            _boardArtCatalogStamp = stamp;
            return _boardArtIndex;
        }
    }

    private static bool PlainFile(string file, int max, out FileInfo? info)
    {
        info = null;
        try
        {
            var entry = new FileInfo(file);
            if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.Length is <= 0 || entry.Length > max) return false;
            for (var dir = entry.Directory; dir is not null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            info = entry;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<byte[]?> ReadArtAsync(string? directory, string name, CancellationToken ct,
        bool square = false, int maxBytes = MaxArtBytes)
    {
        ct.ThrowIfCancellationRequested();
        if (directory is null || !IsSafeArtFile(name)) return null;
        var file = Path.Combine(directory, name);
        if (!PlainFile(file, maxBytes, out _)) return null;
        try
        {
            await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, true);
            if (s.Length < 33 || s.Length > maxBytes) return null;
            var bytes = new byte[(int)s.Length];
            await s.ReadExactlyAsync(bytes, ct);
            if (!bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) ||
                !bytes.AsSpan(12,4).SequenceEqual("IHDR"u8)) return null;
            var w = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
            var h = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
            return w is > 0 and <= 4096 && h is > 0 and <= 4096 && (!square || w == h) ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal async Task<byte[]?> CachedBoardPortraitAsync(string id, int? set, CancellationToken ct)
    {
        if (!IsExplicitlyInstalled || set != 19 || !IsBoardId(id)) return null;
        if (MayUseUserCache && ReadOfficialPortraitIds().Contains(id) &&
            await ReadArtAsync(BoardPortraitDirectory, id + ".png", ct, square: true, maxBytes: MaxBoardPortraitBytes) is { } official &&
            IsVerifiedItemIcon(official)) return official;
        if (!ReadBoardArtIndex().TryGetValue(id, out var files)) return null;
        // The optional planner also caches official square, exact-ID portraits from its pinned set.
        // A known champion may have a square locally even when the older champion JSON listed only a splash.
        var square = id + ".png";
        var roots = new[] { ChampionIconsDirectory, MayUseUserCache ? CacheChampionIconsDirectory : null };
        foreach (var dir in roots.Append(MayUseUserCache ? Path.Combine(UserCacheRoot, "planner-portraits-16.23.1") : null))
            if (await ReadArtAsync(dir, square, ct, square: true) is { } portrait) return portrait;
        foreach (var file in files.Where(f => f != square))
            foreach (var dir in roots)
                if (await ReadArtAsync(dir, file, ct) is { } art) return art;
        return null;
    }

    internal Task<byte[]?> CachedBoardTraitAsync(string file, CancellationToken ct) =>
        IsExplicitlyInstalled && MayUseUserCache ? ReadArtAsync(CacheTraitIconsDirectory, file, ct) : Task.FromResult<byte[]?>(null);

    internal static IEnumerable<string> TrustedSet19BoardChampionIds(TftFinalBoard board)
    {
        if (board.SetNumber is not (null or 19) || board.Units is not { Count: > 0 and <= 40 }) yield break;
        foreach (var unit in board.Units)
            if (unit is not null && IsBoardId(unit.ChampionId)) yield return unit.ChampionId;
    }

    private static HashSet<string> ParseOfficialPortraitIds(byte[] data)
    {
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object || StringValue(root, "type") != "tft-champion" ||
            StringValue(root, "version") != BoardItemArtBuild || !root.TryGetProperty("data", out var champs) ||
            champs.ValueKind != JsonValueKind.Object) return ids;
        foreach (var champ in champs.EnumerateObject())
        {
            var row = champ.Value;
            if (!IsBoardId(champ.Name) || StringValue(row, "id") != champ.Name ||
                !row.TryGetProperty("image", out var image) || StringValue(image, "group") != "tft-champion" ||
                StringValue(image, "icon") != champ.Name + ".png") continue;
            ids.Add(champ.Name);
            if (ids.Count > 1024) return new(StringComparer.Ordinal);
        }
        return ids;

        static string? StringValue(JsonElement node, string name) =>
            node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private HashSet<string> ReadOfficialPortraitIds()
    {
        lock (_officialPortraitIndexGate)
        {
            var path = BoardPortraitIndexPath;
            if (!PlainFile(path, MaxBoardPortraitIndexBytes, out var info))
            {
                _officialPortraitIndexStamp = null;
                _officialPortraitIds = new(StringComparer.Ordinal);
                return _officialPortraitIds;
            }
            var stamp = (info!.Length, info.LastWriteTimeUtc.Ticks);
            if (_officialPortraitIndexStamp == stamp) return _officialPortraitIds;
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length is <= 0 or > MaxBoardPortraitIndexBytes) return new(StringComparer.Ordinal);
                var bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                _officialPortraitIds = ParseOfficialPortraitIds(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { _officialPortraitIds = new(StringComparer.Ordinal); }
            _officialPortraitIndexStamp = stamp;
            return _officialPortraitIds;
        }
    }

    internal async Task<string[]> WarmBoardPortraitsAsync(IEnumerable<string> championIds, Func<bool> isIdle,
        CancellationToken ct, HttpClient? testingHttp = null)
    {
        if (!MayUseUserCache || !IsExplicitlyInstalled || !isIdle()) return [];
        var ids = championIds.Where(IsBoardId).Distinct(StringComparer.Ordinal).Take(64).ToArray();
        if (ids.Length == 0 || !await _boardPortraitWarmGate.WaitAsync(0, ct)) return [];
        var written = new System.Collections.Concurrent.ConcurrentBag<string>();
        try
        {
            for (var dir = new DirectoryInfo(BoardPortraitDirectory); dir is not null; dir = dir.Parent)
                if (IsLinked(dir.FullName)) return [];
            if (!CanWarm()) return [];
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(20));
            var token = budget.Token;
            var whenBusy = StopWarmWhenBusyAsync();
            try
            {
                var http = testingHttp ?? BoardItemHttp;
                var known = ReadOfficialPortraitIds();
                if (known.Count == 0)
                {
                    var data = await DownloadLimitedAsync(http, "data/en_US/tft-champion.json", MaxBoardPortraitIndexBytes, token);
                    if (data is null || (known = ParseOfficialPortraitIds(data)).Count == 0 || !CanWarm()) return [];
                    Directory.CreateDirectory(BoardPortraitDirectory);
                    await WriteBytesAtomicAsync(BoardPortraitIndexPath, data, token);
                    lock (_officialPortraitIndexGate) _officialPortraitIndexStamp = null;
                }
                await Parallel.ForEachAsync(ids.Where(known.Contains),
                    new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, async (id, cancellation) =>
                    {
                        var file = id + ".png";
                        // A wide legacy splash is not the square portrait: upgrade it in-place
                        // once, from the exact official image.icon for this known unit.
                        if (!CanWarm() || IsVerifiedItemIcon(await ReadArtAsync(BoardPortraitDirectory, file, cancellation,
                            square: true, maxBytes: MaxBoardPortraitBytes))) return;
                        var data = await DownloadLimitedAsync(http, "img/tft-champion/" + file, MaxBoardPortraitBytes, cancellation);
                        if (IsVerifiedItemIcon(data) && CanWarm())
                        {
                            await WriteBytesAtomicAsync(Path.Combine(BoardPortraitDirectory, file), data!, cancellation);
                            written.Add(id);
                        }
                    });
            }
            finally
            {
                budget.Cancel();
                await whenBusy;
            }

            async Task StopWarmWhenBusyAsync()
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
                    while (await timer.WaitForNextTickAsync(token))
                        if (!isIdle()) { budget.Cancel(); break; }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) { } // Return only exact files already committed.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException) { }
        finally { _boardPortraitWarmGate.Release(); }
        return written.ToArray();

        bool CanWarm() => IsExplicitlyInstalled && isIdle() && !IsLinked(BoardPortraitDirectory) && !IsLinked(UserCacheRoot);
    }
}
