using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;

namespace OwlRec.Core.Capture;

public sealed class ClipExporter
{
    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;

    public ClipExporter(string ffmpegPath, string ffprobePath = "")
    {
        _ffmpegPath = ffmpegPath;
        _ffprobePath = string.IsNullOrWhiteSpace(ffprobePath)
            ? Path.Combine(Path.GetDirectoryName(ffmpegPath) ?? string.Empty, "ffprobe.exe")
            : ffprobePath;
    }

    public async Task ConcatSegmentsToMp4Async(
        IReadOnlyList<string> tsFiles,
        string outputMp4Path,
        CancellationToken ct = default)
    {
        await ConcatFilesLosslessAsync(tsFiles, outputMp4Path, ct);
    }

    public Task AppendHighlightToSessionMp4Async(
        IReadOnlyList<string> mp4Parts,
        string outputMp4Path,
        CancellationToken ct = default)
    {
        return ConcatFilesLosslessAsync(mp4Parts, outputMp4Path, ct);
    }

    private async Task ConcatFilesLosslessAsync(
        IReadOnlyList<string> files,
        string outputMp4Path,
        CancellationToken ct)
    {
        if (files.Count == 0)
        {
            throw new InvalidOperationException("沒有可用的錄影分段可供匯出。");
        }

        var outputDir = Path.GetDirectoryName(outputMp4Path);
        if (!string.IsNullOrEmpty(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        var listPath = outputMp4Path + ".concat.txt";
        try
        {
            var sb = new StringBuilder();
            foreach (var file in files)
            {
                var normalized = file.Replace('\\', '/').Replace("'", "'\\''");
                sb.AppendLine($"file '{normalized}'");
            }

            await File.WriteAllTextAsync(listPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

            var args = $"-y -hide_banner -loglevel error -fflags +genpts -f concat -safe 0 -i \"{listPath}\" -c copy -map 0 -avoid_negative_ts make_zero -movflags +faststart \"{outputMp4Path}\"";
            await RunFfmpegAsync(args, 0, null, ct);
        }
        finally
        {
            try { if (File.Exists(listPath)) File.Delete(listPath); } catch { }
        }
    }

    public async Task GenerateThumbnailAsync(
        string videoPath,
        string thumbPath,
        double atSeconds = 1.5,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(thumbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var seek = Math.Max(0, atSeconds).ToString("F2", CultureInfo.InvariantCulture);
        var args = $"-y -hide_banner -loglevel error -ss {seek} -i \"{videoPath}\" -vframes 1 -vf \"scale=480:-1\" -q:v 4 \"{thumbPath}\"";
        try
        {
            await RunFfmpegAsync(args, 0, null, ct);
        }
        catch
        {
            // Fallback to frame 0 for very short clips.
            var fallbackArgs = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -vframes 1 -vf \"scale=480:-1\" -q:v 4 \"{thumbPath}\"";
            await RunFfmpegAsync(fallbackArgs, 0, null, ct);
        }
    }

    public async Task<double> ProbeDurationSecondsAsync(string videoPath, CancellationToken ct = default)
    {
        if (!File.Exists(_ffprobePath))
        {
            return 0;
        }

        var psi = new ProcessStartInfo
        {
            FileName = _ffprobePath,
            Arguments = $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{videoPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc is null) return 0;

        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        return double.TryParse(stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : 0;
    }

    public async Task TrimClipAsync(
        string inputPath,
        string outputPath,
        double startSeconds,
        double endSeconds,
        bool lossless,
        string encoder,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var duration = Math.Max(0.5, endSeconds - startSeconds);
        var ss = Math.Max(0, startSeconds).ToString("F3", CultureInfo.InvariantCulture);
        var to = Math.Max(startSeconds + 0.5, endSeconds).ToString("F3", CultureInfo.InvariantCulture);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string args;
        if (lossless)
        {
            args = $"-y -hide_banner -loglevel error -ss {ss} -to {to} -i \"{inputPath}\" -c copy -map 0 -movflags +faststart \"{outputPath}\"";
        }
        else
        {
            var enc = string.IsNullOrWhiteSpace(encoder) ? "libx264" : encoder;
            args = $"-y -hide_banner -loglevel error -ss {ss} -to {to} -i \"{inputPath}\" -c:v {enc} -b:v 10000k -c:a aac -b:a 192k -movflags +faststart -progress pipe:1 \"{outputPath}\"";
        }

        await RunFfmpegAsync(args, duration, progress, ct);
    }

    public async Task ExportForDiscordAsync(
        string inputPath,
        string outputPath,
        double startSeconds,
        double endSeconds,
        double targetSizeMb,
        string encoder,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var duration = Math.Max(0.5, endSeconds - startSeconds);
        var ss = Math.Max(0, startSeconds).ToString("F3", CultureInfo.InvariantCulture);
        var durStr = duration.ToString("F3", CultureInfo.InvariantCulture);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // Leave safe margin below Discord's hard 10MB / 25MB limit for MP4 container overhead.
        var safeTargetMb = targetSizeMb <= 10.5 ? 9.2 : Math.Max(9.2, targetSizeMb - 1.2);
        var targetBits = safeTargetMb * 1024.0 * 1024.0 * 8.0;
        var totalKbps = targetBits / duration / 1000.0;

        var audioKbps = duration <= 60 ? 128 : duration <= 180 ? 96 : 64;
        var videoKbps = Math.Max(220, (int)Math.Floor(totalKbps - audioKbps));

        var scaleFilter = videoKbps < 1800 ? "-vf \"scale=-2:720\"" : string.Empty;
        var enc = string.IsNullOrWhiteSpace(encoder) ? "libx264" : encoder;
        var preset = enc == "libx264" ? "-preset veryfast" : string.Empty;

        // Note: map 0:v:0 and 0:a:0? ensures single clean stereo AAC stream playable inline in Discord.
        var args =
            $"-y -hide_banner -loglevel error -ss {ss} -t {durStr} -i \"{inputPath}\" " +
            $"-map 0:v:0 -map 0:a:0? {scaleFilter} -c:v {enc} {preset} " +
            $"-b:v {videoKbps}k -maxrate {(int)(videoKbps * 1.15)}k -bufsize {videoKbps * 2}k " +
            $"-pix_fmt yuv420p -c:a aac -ac 2 -b:a {audioKbps}k -movflags +faststart -progress pipe:1 \"{outputPath}\"";

        await RunFfmpegAsync(args, duration, progress, ct);
    }

    private async Task RunFfmpegAsync(
        string arguments,
        double expectedDurationSec,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("無法啟動 FFmpeg 進程。");
        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        if (progress is not null && expectedDurationSec > 0)
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync(ct)) is not null)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line["out_time_us=".Length..], out var us))
                {
                    var pct = Math.Clamp(us / 1_000_000.0 / expectedDurationSec * 100.0, 0, 99.0);
                    progress.Report(pct);
                }
            }
        }
        else
        {
            await proc.StandardOutput.ReadToEndAsync(ct);
        }

        await proc.WaitForExitAsync(ct);
        var stderr = await stderrTask;

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg 執行失敗 (exit={proc.ExitCode}): {stderr.Trim()}");
        }

        progress?.Report(100);
    }
}
