using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using OwlRec.Core.Games;

namespace OwlRec.Core.Services;

internal enum TftReferenceUpdate { Unavailable, Current, Updated, Deferred, Rejected }

/// <summary>Non-executable, independently signed reference text. No source URL, disk name or
/// renderer is ever taken from a manifest. The private cache is not served by the media server.</summary>
internal sealed class TftReferenceStore(string root, Func<bool> permitted,
    HttpClient? transport = null, byte[]? testPublicKey = null)
{
    internal const string Feed = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/tft-reference-updates/v1/";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static readonly Lazy<byte[]?> Key = new(TftReviewToolUpdater.ReadBuiltInTrustKey);
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<(int, string), TftReferencePack> _cache = [];
    private const int MaxScopes = 32, MemoryScopes = 3;
    internal event Action<TftReferencePack>? Changed;

    private byte[]? PublicKey => testPublicKey ?? Key.Value;
    private bool Allowed => permitted() && PublicKey is { Length: > 0 and <= 256 } && SafeBranch(root);
    internal bool CanUseCache => Allowed;
    private static bool SafeBranch(string path)
    {
        for (DirectoryInfo? dir = new(Path.GetFullPath(path)); dir is not null; dir = dir.Parent)
            if (TftAugmentCatalog.IsLinked(dir.FullName)) return false;
        return true;
    }
    private string Destination(int set, string patch) => Path.Combine(root,
        FormattableString.Invariant($"s{set}-{patch}.owldata"));
    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or CryptographicException or JsonException or HttpRequestException or ArgumentException or OverflowException;

    internal TftReferencePack? Get(int set, string? patch)
    {
        if (!TftReferenceProtocol.IsScope(set, patch) || !Allowed) return null;
        lock (_cacheLock)
            if (_cache.TryGetValue((set, patch!), out var current)) return current;
        try
        {
            var path = Destination(set, patch!);
            if (!File.Exists(path) || TftAugmentCatalog.IsLinked(path)) return null;
            using var input = Open(path);
            var index = ReadIndex(input, set, patch!);
            var pack = ReadBody(input, index);
            if (!Allowed) return null;
            lock (_cacheLock) return Remember(pack);
        }
        catch (Exception e) when (Expected(e)) { return null; }
    }

    private TftReferencePack Remember(TftReferencePack pack)
    {
        // A concurrent cache read may have opened the old file before atomic replacement.
        var key = (pack.SetNumber, pack.GamePatch);
        if (_cache.TryGetValue(key, out var newer) && newer.Revision >= pack.Revision) return newer;
        if (_cache.Count >= MemoryScopes && !_cache.ContainsKey(key)) _cache.Remove(_cache.Keys.First());
        return _cache[key] = pack;
    }
    internal void ClearMemory() { lock (_cacheLock) _cache.Clear(); }
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private TftReferenceManifest ReadIndex(Stream file, int set, string patch)
    {
        Span<byte> size = stackalloc byte[4];
        file.ReadExactly(size);
        int length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is <= 0 or > TftReferenceProtocol.MaxManifestBytes)
            throw new InvalidDataException("Invalid reference envelope.");
        var manifest = new byte[length];
        var signature = new byte[TftReferenceProtocol.SignatureBytes];
        file.ReadExactly(manifest);
        file.ReadExactly(signature);
        return TftReferenceProtocol.ParseManifest(manifest, signature, PublicKey!, set, patch);
    }
    private static TftReferencePack ReadBody(Stream file, TftReferenceManifest index)
    {
        if (file.Length - file.Position != index.Size) throw new InvalidDataException("Invalid reference length.");
        var payload = new byte[checked((int)index.Size)];
        file.ReadExactly(payload);
        return TftReferenceProtocol.ParsePack(payload, index);
    }

    private TftReferenceManifest? CurrentIndex(string path, int set, string patch, out bool intact)
    {
        intact = false;
        var floorPath = path + ".index";
        if (TftAugmentCatalog.IsLinked(floorPath)) throw new InvalidDataException("Invalid reference cache location.");
        TftReferenceManifest? floor = null, index = null;
        if (File.Exists(floorPath))
        {
            try
            {
                using var floorFile = Open(floorPath);
                var signed = ReadIndex(floorFile, set, patch);
                if (floorFile.Position == floorFile.Length) floor = signed;
            }
            catch (Exception ex) when (Expected(ex)) { /* A valid envelope still sets the floor. */ }
        }
        if (File.Exists(path))
        {
            try
            {
                using var file = Open(path);
                index = ReadIndex(file, set, patch);
                _ = ReadBody(file, index);
                intact = true;
            }
            catch (Exception ex) when (Expected(ex)) { /* Recovery requires a new, valid signed download. */ }
        }
        // A verified high-water mark prevents a damaged local envelope from accepting an older feed.
        if (floor is not null && (index is null || floor.Revision > index.Revision || floor.Revision == index.Revision &&
            !floor.Sha256.Equals(index.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            intact = false;
            return floor;
        }
        return index;
    }
    private static TftReferenceUpdate? Compare(TftReferenceManifest next, TftReferenceManifest? old, bool intact)
    {
        if (old is null) return null;
        if (old.Revision > next.Revision || (old.Revision == next.Revision &&
            (old.Size != next.Size || !old.Sha256.Equals(next.Sha256, StringComparison.OrdinalIgnoreCase)))) return TftReferenceUpdate.Rejected;
        return intact && old.Revision == next.Revision ? TftReferenceUpdate.Current : null;
    }

    internal async Task<TftReferenceUpdate> RefreshAsync(int set, string patch, Func<bool> idle, CancellationToken ct)
    {
        if (!TftReferenceProtocol.IsScope(set, patch) || !Allowed) return TftReferenceUpdate.Unavailable;
        if (!idle() || !await _writer.WaitAsync(0, ct).ConfigureAwait(false)) return TftReferenceUpdate.Deferred;
        try
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromSeconds(12));
            var token = attempt.Token;
            var path = Destination(set, patch);
            var key = PublicKey!;
            if (TftAugmentCatalog.IsLinked(path)) return TftReferenceUpdate.Rejected;
            var address = Feed + FormattableString.Invariant($"sets/{set}/patches/{patch}/");
            var manifest = await DownloadAsync(address + "manifest.json", TftReferenceProtocol.MaxManifestBytes, token);
            var signature = await DownloadAsync(address + "manifest.sig", TftReferenceProtocol.SignatureBytes, token);
            var index = TftReferenceProtocol.ParseManifest(manifest, signature, key, set, patch);
            var old = CurrentIndex(path, set, patch, out var intact);
            if (Compare(index, old, intact) is { } prior) return prior;
            if (!Allowed || !idle()) return TftReferenceUpdate.Deferred;
            var body = await DownloadAsync(address + "revisions/" + index.Revision.ToString(CultureInfo.InvariantCulture) + "/catalog.json",
                checked((int)index.Size), token);
            var pack = TftReferenceProtocol.ParsePack(body, index);
            token.ThrowIfCancellationRequested();
            if (!Allowed || !idle()) return TftReferenceUpdate.Deferred;
            Directory.CreateDirectory(root);
            var gate = Path.Combine(root, ".publication.lock");
            if (!Allowed || TftAugmentCatalog.IsLinked(path) || TftAugmentCatalog.IsLinked(gate)) return TftReferenceUpdate.Rejected;
            using (var sharedWriter = new FileStream(gate, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                // Two app instances may have started downloads at the same revision.
                old = CurrentIndex(path, set, patch, out intact);
                if (Compare(index, old, intact) is { } priorNow) return priorNow;
                if (old is null && Directory.EnumerateFiles(root, "*.owldata").Take(MaxScopes).Count() >= MaxScopes)
                    return TftReferenceUpdate.Deferred;
                var stage = Path.Combine(root, ".incoming-" + Guid.NewGuid().ToString("N"));
                var floorStage = stage + ".index";
                bool ownBody = false, ownFloor = false;
                try
                {
                    var prefix = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(prefix, manifest.Length);
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ownBody = true;
                        output.Write(prefix); output.Write(manifest); output.Write(signature); output.Write(body);
                        output.Flush(flushToDisk: true);
                    }
                    using (var output = new FileStream(floorStage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ownFloor = true;
                        output.Write(prefix); output.Write(manifest); output.Write(signature);
                        output.Flush(flushToDisk: true);
                    }
                    token.ThrowIfCancellationRequested();
                    if (!Allowed || !idle() || TftAugmentCatalog.IsLinked(stage) || TftAugmentCatalog.IsLinked(path) ||
                        TftAugmentCatalog.IsLinked(floorStage) || TftAugmentCatalog.IsLinked(path + ".index")) return TftReferenceUpdate.Deferred;
                    File.Move(floorStage, path + ".index", overwrite: true);
                    ownFloor = false;
                    File.Move(stage, path, overwrite: true);
                    ownBody = false;
                    lock (_cacheLock) Remember(pack);
                }
                finally
                {
                    if (SafeBranch(root))
                    {
                        if (ownBody && !TftAugmentCatalog.IsLinked(stage)) File.Delete(stage);
                        if (ownFloor && !TftAugmentCatalog.IsLinked(floorStage)) File.Delete(floorStage);
                    }
                }
            }
            Changed?.Invoke(pack);
            return TftReferenceUpdate.Updated;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return TftReferenceUpdate.Unavailable; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return TftReferenceUpdate.Unavailable; }
        catch (Exception ex) when (Expected(ex)) { return TftReferenceUpdate.Rejected; }
        finally { _writer.Release(); }
    }

    private async Task<byte[]> DownloadAsync(string url, int limit, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Reference feed is unavailable.", null, response.StatusCode);
        if (response.RequestMessage?.RequestUri is { } uri && uri.AbsoluteUri != url ||
            response.Content.Headers.ContentLength is { } size && (size <= 0 || size > limit))
            throw new InvalidDataException("Unexpected reference response.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > limit) throw new InvalidDataException("Oversized reference response.");
            buffer.Write(chunk, 0, count);
        }
        if (buffer.Length == 0) throw new InvalidDataException("Empty reference response.");
        return buffer.ToArray();
    }
}
