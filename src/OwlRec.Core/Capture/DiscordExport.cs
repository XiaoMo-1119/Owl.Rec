namespace OwlRec.Core.Capture;

// Discord limits are decimal bytes. Leave room for the MP4 index, AAC and short-clip bitrate spikes.
internal static class DiscordExport
{
    internal const string Encoder = "libx264";
    internal sealed record Budget(int VideoKbps, int AudioKbps, int MaxHeight, int MaxFps);

    internal static Budget Plan(long availableBytes, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var total = availableBytes * 8.0 / seconds / 1000;
        var audio = total switch { >= 1200 => 128, >= 500 => 96, >= 220 => 64, >= 100 => 48, _ => 24 };
        var video = (int)Math.Min(24000, Math.Floor(total - audio));
        if (video < 40) throw new InvalidOperationException("片段過長，請縮短片段或提高容量上限。");
        return new Budget(video, audio, video switch { < 200 => 240, < 550 => 360, < 1100 => 480, < 3000 => 720, _ => 1080 },
            video switch { < 200 => 15, < 550 => 24, < 3000 => 30, _ => 60 });
    }

    internal static async Task EncodeAsync(string outputPath, double? limitMb,
        Func<string, long?, Task> encode, CancellationToken ct)
    {
        if (limitMb is null) { await encode(outputPath, null); return; }
        if (!double.IsFinite(limitMb.Value) || limitMb.Value <= 0) throw new ArgumentOutOfRangeException(nameof(limitMb));
        var ceiling = checked((long)(limitMb.Value * 1_000_000));
        var budget = (long)(ceiling * 0.93);
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        Directory.CreateDirectory(dir);
        var staging = Path.Combine(dir, $".owlrec-share-{Guid.NewGuid():N}.mp4");
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                await encode(staging, budget);
                ct.ThrowIfCancellationRequested();
                var bytes = new FileInfo(staging).Length;
                if (bytes <= 0) throw new InvalidOperationException("匯出的影片是空的。");
                if (bytes <= ceiling)
                {
                    File.Move(staging, outputPath, overwrite: true);
                    return;
                }
                // Encode again from the source, never from a lossy intermediate.
                budget = (long)(budget * (ceiling / (double)bytes) * 0.90);
            }
            throw new InvalidOperationException("超過容量上限，請縮短片段後重試。");
        }
        finally
        {
            try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
