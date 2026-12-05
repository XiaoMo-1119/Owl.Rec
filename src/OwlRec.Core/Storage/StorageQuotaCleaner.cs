using OwlRec.Core.Models;

namespace OwlRec.Core.Storage;

public sealed class StorageQuotaCleaner
{
    private readonly SqliteClipRepository _repository;

    public StorageQuotaCleaner(SqliteClipRepository repository)
    {
        _repository = repository;
    }

    public async Task<IReadOnlyList<string>> EnforceQuotaAsync(double maxStorageGb, CancellationToken ct = default)
    {
        var maxBytes = (long)(maxStorageGb * 1024.0 * 1024.0 * 1024.0);
        if (maxBytes <= 0)
        {
            return [];
        }

        var currentBytes = await _repository.GetTotalStorageBytesAsync(ct);
        if (currentBytes <= maxBytes)
        {
            return [];
        }

        var targetBytes = (long)(maxBytes * 0.95);
        var deletedIds = new List<string>();
        var candidates = await _repository.GetOldestUnfavoritedClipsAsync(200, ct);

        foreach (var clip in candidates)
        {
            if (currentBytes <= targetBytes)
            {
                break;
            }

            ct.ThrowIfCancellationRequested();

            TryDeleteFile(clip.FilePath);
            TryDeleteFile(clip.ThumbnailPath);
            await _repository.DeleteClipAsync(clip.Id, ct);

            currentBytes = Math.Max(0, currentBytes - clip.FileSizeBytes);
            deletedIds.Add(clip.Id);
        }

        return deletedIds;
    }

    private static void TryDeleteFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // File might be open in player; DB cleanup still proceeds.
        }
    }
}
