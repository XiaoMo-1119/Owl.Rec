using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Capture;

public sealed record FfmpegLocation(bool IsReady, string FfmpegPath, string FfprobePath);

public sealed class FfmpegProvisioner
{
    private static readonly string[] DownloadUrls =
    [
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
    ];

    private readonly AppPaths _paths;

    public FfmpegProvisioner(AppPaths paths)
    {
        _paths = paths;
    }

    public FfmpegLocation Resolve(string? customFfmpegPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFfmpegPath) && File.Exists(customFfmpegPath))
        {
            var probe = Path.Combine(Path.GetDirectoryName(customFfmpegPath)!, "ffprobe.exe");
            return new FfmpegLocation(true, customFfmpegPath, File.Exists(probe) ? probe : string.Empty);
        }

        // Check bundled tools next to OwlRec.exe, repo tools/ffmpeg (when running from dev), and user LocalAppData
        var candidateDirs = new List<string>
        {
            _paths.BundledFfmpegDir,
            _paths.UserFfmpegDir
        };

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++)
        {
            candidateDirs.Add(Path.Combine(current.FullName, "tools", "ffmpeg"));
            current = current.Parent;
        }

        foreach (var dir in candidateDirs)
        {
            var exe = Path.Combine(dir, "ffmpeg.exe");
            if (File.Exists(exe))
            {
                var probe = Path.Combine(dir, "ffprobe.exe");
                return new FfmpegLocation(true, exe, File.Exists(probe) ? probe : string.Empty);
            }
        }

        // Check PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var exe = Path.Combine(segment.Trim(), "ffmpeg.exe");
                if (File.Exists(exe))
                {
                    var probe = Path.Combine(segment.Trim(), "ffprobe.exe");
                    return new FfmpegLocation(true, exe, File.Exists(probe) ? probe : string.Empty);
                }
            }
            catch
            {
                // Ignore invalid PATH segments.
            }
        }

        return new FfmpegLocation(false, string.Empty, string.Empty);
    }

    public async Task<FfmpegLocation> DownloadAsync(
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        _paths.EnsureDirectories();
        var tempDir = Path.Combine(Path.GetTempPath(), "owlrec_ffmpeg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, "ffmpeg.zip");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Owl.Rec/1.5.0");

            var downloaded = false;
            Exception? lastError = null;

            foreach (var url in DownloadUrls)
            {
                try
                {
                    progress?.Report(new DownloadProgress(0, 0, null, $"正在連線下載 FFmpeg..."));
                    using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();

                    var totalBytes = response.Content.Headers.ContentLength;
                    await using var netStream = await response.Content.ReadAsStreamAsync(ct);
                    await using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                    var buffer = new byte[81920];
                    long totalRead = 0;
                    int read;
                    while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        totalRead += read;
                        var pct = totalBytes is > 0 ? Math.Min(90.0, totalRead * 90.0 / totalBytes.Value) : 0;
                        progress?.Report(new DownloadProgress(pct, totalRead, totalBytes, $"正在下載 FFmpeg ({totalRead / 1024 / 1024} MB)..."));
                    }

                    downloaded = true;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastError = ex;
                }
            }

            if (!downloaded)
            {
                throw new InvalidOperationException($"下載 FFmpeg 失敗：{lastError?.Message}", lastError);
            }

            progress?.Report(new DownloadProgress(92, 0, null, "正在解壓縮 ffmpeg.exe 與 ffprobe.exe..."));

            var targetFfmpeg = Path.Combine(_paths.UserFfmpegDir, "ffmpeg.exe");
            var targetFfprobe = Path.Combine(_paths.UserFfmpegDir, "ffprobe.exe");

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var ffmpegEntry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                var ffprobeEntry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase));

                if (ffmpegEntry is null)
                {
                    throw new InvalidOperationException("下載的壓縮檔中找不到 ffmpeg.exe");
                }

                ffmpegEntry.ExtractToFile(targetFfmpeg, overwrite: true);
                ffprobeEntry?.ExtractToFile(targetFfprobe, overwrite: true);
            }

            progress?.Report(new DownloadProgress(98, 0, null, "正在驗證 FFmpeg 執行檔..."));
            var verified = await VerifyExecutableAsync(targetFfmpeg, ct);
            if (!verified)
            {
                throw new InvalidOperationException("FFmpeg 驗證失敗，檔案可能不完整。");
            }

            progress?.Report(new DownloadProgress(100, 0, null, "FFmpeg 安裝完成"));
            return new FfmpegLocation(true, targetFfmpeg, File.Exists(targetFfprobe) ? targetFfprobe : string.Empty);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup error.
            }
        }
    }

    private static async Task<bool> VerifyExecutableAsync(string ffmpegPath, CancellationToken ct)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return false;
            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
