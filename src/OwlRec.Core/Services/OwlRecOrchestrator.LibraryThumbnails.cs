using OwlRec.Core.Capture;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Services;

public sealed partial class OwlRecOrchestrator
{
    // One bounded, native repair for visible clips with no decodable poster. Only the clip ID crosses the bridge.
    private readonly SemaphoreSlim _libraryThumbnailGate = new(1, 1);

    public async Task<string> EnsureLibraryThumbnailAsync(string clipId, bool replaceUnreadable)
    {
        await _libraryThumbnailGate.WaitAsync();
        try { return await RepairLibraryThumbnailAsync(_clipRepo, _paths.ThumbnailsDir, _ffmpegLocation.FfmpegPath, clipId, replaceUnreadable); }
        finally { _libraryThumbnailGate.Release(); }
    }

    internal static async Task<string> RepairLibraryThumbnailAsync(SqliteClipRepository repository, string thumbnailDirectory,
        string ffmpegPath, string clipId, bool replaceUnreadable)
    {
        string? generated = null, sourcePath = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct = deadline.Token;
            var clip = await repository.GetClipByIdAsync(clipId, ct);
            sourcePath = clip?.FilePath;
            if (clip is null || !File.Exists(clip.FilePath)) return "missing";
            if (!replaceUnreadable && File.Exists(clip.ThumbnailPath)) return "ready";
            if (!File.Exists(ffmpegPath)) return "failed";
            generated = Path.Combine(thumbnailDirectory, $"library-{Guid.NewGuid():N}.jpg");
            var exporter = new ClipExporter(ffmpegPath);
            await exporter.GenerateThumbnailAsync(clip.FilePath, generated, Math.Clamp(clip.DurationSeconds * .25, 0, 30), ct);
            if (!File.Exists(clip.FilePath)) return "missing";
            if (!File.Exists(generated) || new FileInfo(generated).Length == 0) return "failed";
            if (!await repository.AttachLibraryThumbnailAsync(clip, generated, ct)) return "failed";
            generated = null; // Now owned by the row. Never remove an old/user-provided path.
            return "ready";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(e);
            return sourcePath is not null && !File.Exists(sourcePath) ? "missing" : "failed";
        }
        finally
        {
            if (generated is not null)
                try { File.Delete(generated); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
