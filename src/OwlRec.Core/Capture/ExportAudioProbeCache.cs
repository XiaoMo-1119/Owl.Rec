namespace OwlRec.Core.Capture;

/// <summary>Reuse audio evidence only within one export and while the same source stays unchanged.</summary>
internal sealed class ExportAudioProbeCache<T>(Func<string, CancellationToken, Task<T>> probe, Func<T, bool> cacheable)
{
    private readonly record struct Stamp(long Size, long Created, long LastWrite);
    private readonly Dictionary<string, (Stamp Stamp, T Result)> _scanned = new(StringComparer.Ordinal);

    public async Task<T> GetAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stamp = ReadStamp(path);
        if (stamp is { } current && _scanned.TryGetValue(path, out var saved) && saved.Stamp == current)
            return saved.Result;

        _scanned.Remove(path);
        var result = await probe(path, ct);
        // A read that raced a source rewrite or found inconclusive audio cannot become evidence
        // for later ranges. Keep using the original safe per-range probe in those cases.
        if (stamp.HasValue && ReadStamp(path) == stamp && cacheable(result))
            _scanned[path] = (stamp.Value, result);
        return result;
    }

    private static Stamp? ReadStamp(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new(file.Length, file.CreationTimeUtc.Ticks, file.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
