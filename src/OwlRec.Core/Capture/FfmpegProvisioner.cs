using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;

namespace OwlRec.Core.Capture;

public sealed record FfmpegLocation(bool IsReady, string FfmpegPath, string FfprobePath);
public sealed record FfmpegCheckResult(FfmpegLocation Location, string Outcome, string? FfmpegVersion, string? FfprobeVersion);

public sealed class FfmpegProvisioner
{
    // The Windows releases currently ship Gyan's 9.1 Essentials pair. Keep the runtime
    // repair and CI setup script on this same immutable tag and provider-published digest.
    private static readonly Version MinimumVersion = new(9, 1, 0);
    private const string ArchiveUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";
    private const string ArchiveSha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";
    private const string ActivePairFile = ".owlrec-ffmpeg-active";
    private static readonly Regex PairName = new(@"\Apair-[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static readonly Regex StableVersion = new(@"\Av?([0-9]{1,3})\.([0-9]{1,3})(?:\.([0-9]{1,3}))?(?:-(?:essentials_build(?:-www\.gyan\.dev)?|full_build(?:-www\.gyan\.dev)?|www\.gyan\.dev))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly AppPaths _paths;
    private readonly Func<string, string, CancellationToken, Task<string?>> _probe;
    private readonly Func<string, IProgress<DownloadProgress>?, CancellationToken, Task> _transfer;
    private readonly string _archiveHash;
    private readonly bool _allowDevelopmentFallback;

    public FfmpegProvisioner(AppPaths paths) : this(paths, ProbeExecutableAsync, DownloadArchiveAsync, ArchiveSha256, allowDevelopmentFallback: true) { }

    internal FfmpegProvisioner(AppPaths paths, Func<string, string, CancellationToken, Task<string?>> probe,
        Func<string, IProgress<DownloadProgress>?, CancellationToken, Task> transfer, string archiveHash,
        bool allowDevelopmentFallback = false)
    {
        _paths = paths;
        _probe = probe;
        _transfer = transfer;
        _archiveHash = archiveHash;
        _allowDevelopmentFallback = allowDevelopmentFallback;
    }

    public FfmpegLocation Resolve(string? customFfmpegPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFfmpegPath) && File.Exists(customFfmpegPath))
            return Candidate(customFfmpegPath);

        foreach (var dir in ManagedDirectories())
        {
            var exe = Path.Combine(dir, "ffmpeg.exe");
            if (File.Exists(exe)) return Candidate(exe);
        }
        return new(false, "", "");
    }

    public async Task<FfmpegCheckResult> CheckAsync(string? customFfmpegPath = null, IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var root = Path.GetFullPath(_paths.BundledFfmpegDir);
        var gate = Gates.GetOrAdd(root, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var custom = !string.IsNullOrWhiteSpace(customFfmpegPath);
            var local = await InspectAsync(custom ? Candidate(customFfmpegPath!) : Resolve(), ct);
            if (local.Outcome == "probeUnverified") return local;
            if (custom)
                return local with { Outcome = local.Location.IsReady ? "customKept" : "customUnavailable" };

            if (local.Location.IsReady)
            {
                var ffmpegVersion = ParseStableVersion(local.FfmpegVersion);
                var ffprobeVersion = ParseStableVersion(local.FfprobeVersion);
                // Git/custom builds have no safe ordering against a stable release.
                if (ffmpegVersion is null || ffprobeVersion is null) return local with { Outcome = "versionUnknown" };
                if (ffmpegVersion >= MinimumVersion && ffprobeVersion >= MinimumVersion)
                    return local with { Outcome = "current" };
            }

            return await InstallVerifiedPairAsync(root, progress, ct);
        }
        finally { gate.Release(); }
    }

    // Backward-compatible entry point; a click never forces a download of a healthy current pair.
    public async Task<FfmpegLocation> DownloadAsync(IProgress<DownloadProgress>? progress = null, CancellationToken ct = default) =>
        (await CheckAsync(progress: progress, ct: ct)).Location;

    private async Task<FfmpegCheckResult> InspectAsync(FfmpegLocation candidate, CancellationToken ct)
    {
        var inconclusive = false;
        var ffmpeg = await CheckExecutable(candidate.FfmpegPath, "ffmpeg");
        var ffprobe = await CheckExecutable(candidate.FfprobePath, "ffprobe");
        ct.ThrowIfCancellationRequested();
        return new(candidate with { IsReady = ffmpeg is not null && ffprobe is not null },
            inconclusive ? "probeUnverified" : "", ffmpeg, ffprobe);

        async Task<string?> CheckExecutable(string path, string tool)
        {
            if (!File.Exists(path)) return null;
            try { return await _probe(path, tool, ct); }
            catch (Exception ex) when (ex is TimeoutException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
            {
                // A busy machine, external access policy, or later process timeout
                // does not prove that an existing executable needs to be replaced.
                inconclusive = true;
                return null;
            }
        }
    }

    private async Task<FfmpegCheckResult> InstallVerifiedPairAsync(string root, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        if (IsReparsePoint(root)) throw new IOException("FFmpeg tools directory is a link.");
        var suffix = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(root, ".ffmpeg-stage-" + suffix);
        var pairDirName = "pair-" + suffix;
        var readyDir = Path.Combine(root, pairDirName);
        var pointerPath = Path.Combine(root, ActivePairFile);
        var pointerTemp = Path.Combine(root, ".ffmpeg-selector-" + suffix);
        Directory.CreateDirectory(stage);
        try
        {
            var zipPath = Path.Combine(stage, "ffmpeg.zip");
            await _transfer(zipPath, progress, ct);
            await using (var bytes = File.OpenRead(zipPath))
            {
                var sha = Convert.ToHexString(await SHA256.HashDataAsync(bytes, ct));
                if (!string.Equals(sha, _archiveHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("FFmpeg archive checksum mismatch.");
            }

            progress?.Report(new(92, 0, null, "FFmpeg: verifying"));
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var tool in new[] { "ffmpeg", "ffprobe" })
                {
                    var entry = archive.Entries.SingleOrDefault(e => e.Name.Equals(tool + ".exe", StringComparison.OrdinalIgnoreCase));
                    if (entry is null || entry.Length <= 0) throw new InvalidDataException($"FFmpeg package missing {tool}.exe.");
                    entry.ExtractToFile(Path.Combine(stage, tool + ".exe"), overwrite: false);
                }
                var license = archive.Entries.SingleOrDefault(e => e.Name.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase));
                license?.ExtractToFile(Path.Combine(stage, "LICENSE.txt"), overwrite: false);
            }

            var pair = await InspectAsync(Candidate(Path.Combine(stage, "ffmpeg.exe")), ct);
            if (!pair.Location.IsReady || ParseStableVersion(pair.FfmpegVersion) != MinimumVersion ||
                ParseStableVersion(pair.FfprobeVersion) != MinimumVersion)
                throw new InvalidDataException("FFmpeg package did not provide the supported executable pair.");

            File.Delete(zipPath);
            await File.WriteAllTextAsync(pointerTemp, pairDirName, ct);
            ct.ThrowIfCancellationRequested();
            // Commit by replacing one selector atomically on the same volume. A missed/cancelled
            // commit leaves the old pair in use, not one new file and one old file.
            Directory.Move(stage, readyDir);
            File.Move(pointerTemp, pointerPath, overwrite: true);
            progress?.Report(new(100, 0, null, "FFmpeg: ready"));
            return pair with { Location = Candidate(Path.Combine(readyDir, "ffmpeg.exe")), Outcome = "updated" };
        }
        finally
        {
            try { File.Delete(pointerTemp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (Directory.Exists(stage) && !IsReparsePoint(stage)) Directory.Delete(stage, recursive: true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            // Once renamed, a pair directory is immutable. Never remove one here: a reader
            // may have already resolved it, even if the selector gets replaced again.
        }
    }

    private IEnumerable<string> ManagedDirectories()
    {
        var root = _paths.BundledFfmpegDir;
        var active = GetActivePairDir(root);
        if (active is not null) yield return active;
        yield return root;

        // Preserve the existing source-run fallback, never a destination for downloads.
        if (!_allowDevelopmentFallback) yield break;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OwlRec.sln")))
            {
                var dev = Path.Combine(dir.FullName, "tools", "ffmpeg");
                if (!string.Equals(dev, root, StringComparison.OrdinalIgnoreCase)) yield return dev;
                break;
            }
        }
    }

    private static string? GetActivePairDir(string root)
    {
        try
        {
            var pointer = new FileInfo(Path.Combine(root, ActivePairFile));
            if (!pointer.Exists || pointer.Length > 64 || IsReparsePoint(pointer.FullName)) return null;
            var value = File.ReadAllText(pointer.FullName).Trim();
            if (!PairName.IsMatch(value)) return null;
            var dir = Path.Combine(root, value);
            return Directory.Exists(dir) && !IsReparsePoint(dir) ? dir : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static FfmpegLocation Candidate(string exe)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, "ffprobe.exe");
        return new(File.Exists(exe), exe, File.Exists(ffprobe) ? ffprobe : "");
    }

    internal static Version? ParseStableVersion(string? token)
    {
        if (token is null) return null;
        var m = StableVersion.Match(token);
        return m.Success && int.TryParse(m.Groups[1].Value, out var major) && int.TryParse(m.Groups[2].Value, out var minor)
            ? new Version(major, minor, int.TryParse(m.Groups[3].Value, out var patch) ? patch : 0) : null;
    }

    internal static async Task<string?> ProbeExecutableAsync(string path, string tool, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        using var proc = new Process { StartInfo = new()
        {
            FileName = path,
            Arguments = "-version",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        } };
        var started = false;
        try
        {
            if (!(started = proc.Start())) return null;
            // Drain both pipes concurrently while retaining only a small banner.
            var stdout = DrainBannerAsync(proc.StandardOutput, deadline.Token);
            var stderr = DrainBannerAsync(proc.StandardError, deadline.Token);
            await Task.WhenAll(proc.WaitForExitAsync(deadline.Token), stdout, stderr).WaitAsync(deadline.Token);
            if (proc.ExitCode != 0) return null;
            var m = Regex.Match(string.Concat(stdout.Result, "\n", stderr.Result),
                @"(?m)^\s*" + Regex.Escape(tool) + @"\s+version\s+(\S{1,100})(?:\s|$)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out checking {tool}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 2 or 3 or 193 or 216)
        {
            return null;
        }
        finally
        {
            if (started)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private static async Task<string> DrainBannerAsync(StreamReader reader, CancellationToken ct)
    {
        var head = new System.Text.StringBuilder();
        var buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            if (head.Length < 4096) head.Append(buffer, 0, Math.Min(count, 4096 - head.Length));
        return head.ToString();
    }

    private static async Task DownloadArchiveAsync(string destination, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Owl.Rec");
        progress?.Report(new(1, 0, null, "FFmpeg: downloading"));
        using var response = await http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();

        var length = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(deadline.Token);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
        {
            total += count;
            if (total > 160_000_000) throw new InvalidDataException("FFmpeg archive exceeded the expected size.");
            await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
            progress?.Report(new(length is > 0 ? Math.Clamp(total * 90d / length.Value, 1, 90) : 1,
                total, length, "FFmpeg: downloading"));
        }
    }
}
