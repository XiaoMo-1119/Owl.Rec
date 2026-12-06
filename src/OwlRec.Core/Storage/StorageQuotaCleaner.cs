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

        // Always exhaust all oldest trashed clips first before touching active library clips.
        while (currentBytes > targetBytes)
        {
            ct.ThrowIfCancellationRequested();
            var trashedCandidates = await _repository.GetOldestTrashedClipsAsync(200, ct);
            if (trashedCandidates.Count == 0)
            {
                break;
            }

            var removedInBatch = 0;
            foreach (var clip in trashedCandidates)
            {
                if (currentBytes <= targetBytes)
                {
                    break;
                }

                ct.ThrowIfCancellationRequested();
                if (await _repository.DeleteTrashedClipIfStillTrashedAsync(clip.Id, ct))
                {
                    TryDeleteFile(clip.FilePath);
                    TryDeleteFile(clip.ThumbnailPath);
                    currentBytes = Math.Max(0, currentBytes - clip.FileSizeBytes);
                    deletedIds.Add(clip.Id);
                    removedInBatch++;
                }
            }

            if (removedInBatch == 0)
            {
                break;
            }
        }

        while (currentBytes > targetBytes)
        {
            ct.ThrowIfCancellationRequested();
            var candidates = await _repository.GetOldestUnfavoritedClipsAsync(200, ct);
            if (candidates.Count == 0)
            {
                break;
            }

            var removedInBatch = 0;
            foreach (var clip in candidates)
            {
                if (currentBytes <= targetBytes)
                {
                    break;
                }

                ct.ThrowIfCancellationRequested();
                if (await _repository.DeleteClipAsync(clip.Id, ct))
                {
                    TryDeleteFile(clip.FilePath);
                    TryDeleteFile(clip.ThumbnailPath);
                    currentBytes = Math.Max(0, currentBytes - clip.FileSizeBytes);
                    deletedIds.Add(clip.Id);
                    removedInBatch++;
                }
            }

            if (removedInBatch == 0)
            {
                break;
            }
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
