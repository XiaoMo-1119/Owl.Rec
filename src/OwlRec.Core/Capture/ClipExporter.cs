using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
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
        CancellationToken ct = default,
        bool isHevc = false,
        bool fastStart = true)
    {
        await ConcatFilesLosslessAsync(tsFiles, outputMp4Path, isHevc, ct, fastStart);
    }

    public Task AppendHighlightToSessionMp4Async(
        IReadOnlyList<string> mp4Parts,
        string outputMp4Path,
        CancellationToken ct = default,
        bool isHevc = false)
    {
        return ConcatFilesLosslessAsync(mp4Parts, outputMp4Path, isHevc, ct);
    }

    internal Task ExtractMicrophonePreviewAsync(string inputPath, string outputPath, CancellationToken ct) =>
        RunFfmpegAsync(
            $"-y -hide_banner -loglevel error -copyts -start_at_zero -i \"{inputPath}\" -map 0:a:1 -c:a copy -movflags +faststart \"{outputPath}\"",
            0, null, ct);

    private async Task ConcatFilesLosslessAsync(
        IReadOnlyList<string> files,
        string outputMp4Path,
        bool isHevc,
        CancellationToken ct,
        bool fastStart = true)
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

            var tagArg = isHevc ? "-tag:v hvc1 " : string.Empty;
            var fastStartArg = fastStart ? "-movflags +faststart " : string.Empty;
            var args = $"-y -hide_banner -loglevel error -fflags +genpts -f concat -safe 0 -i \"{listPath}\" -c copy -map 0 {tagArg}-avoid_negative_ts make_zero {fastStartArg}\"{outputMp4Path}\"";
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
            // Seeking past the final frame can exit successfully without a JPEG.
            if (File.Exists(thumbPath) && new FileInfo(thumbPath).Length > 0) return;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* Retry from the beginning below. */ }
        ct.ThrowIfCancellationRequested();
        var fallbackArgs = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -vframes 1 -vf \"scale=480:-1\" -q:v 4 \"{thumbPath}\"";
        await RunFfmpegAsync(fallbackArgs, 0, null, ct);
    }

    public async Task<double> ProbeDurationSecondsAsync(string videoPath, CancellationToken ct = default)
    {
        if (!File.Exists(videoPath))
        {
            return 0;
        }

        if (File.Exists(_ffprobePath))
        {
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
            if (proc is not null)
            {
                TrySetBelowNormalPriority(proc);
                var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct);
                if (double.TryParse(stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                {
                    return seconds;
                }
            }
        }

        if (File.Exists(_ffmpegPath))
        {
            var stderr = await ProbeViaFfmpegStderrAsync(videoPath, ct);
            return ParseDurationFromFfmpegStderr(stderr);
        }

        return 0;
    }

    internal static double ParseDurationFromFfmpegStderr(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return 0;
        var m = System.Text.RegularExpressions.Regex.Match(
            stderr,
            @"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!m.Success) return 0;

        if (double.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) &&
            double.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
            double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return hours * 3600 + minutes * 60 + seconds;
        }
        return 0;
    }

    internal static bool ParseIsHevcFromFfmpegStderr(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            stderr,
            @"Stream\s+#\d+:\d+.*Video:\s*hevc\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private async Task<string> ProbeViaFfmpegStderrAsync(string videoPath, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                Arguments = $"-hide_banner -i \"{videoPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return string.Empty;
            TrySetBelowNormalPriority(proc);
            var stderr = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return stderr;
        }
        catch
        {
            return string.Empty;
        }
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
            var srcIsHevc = await ProbeIsHevcAsync(inputPath, ct);
            var tagArg = srcIsHevc ? "-tag:v hvc1 " : string.Empty;
            args = $"-y -hide_banner -loglevel error -ss {ss} -to {to} -i \"{inputPath}\" -c copy -map 0 {tagArg}-movflags +faststart \"{outputPath}\"";
        }
        else
        {
            var enc = string.IsNullOrWhiteSpace(encoder) ? "libx264" : encoder;
            var tagArg = EncoderProber.IsHevcEncoder(enc) ? "-tag:v hvc1 " : string.Empty;
            args = $"-y -hide_banner -loglevel error -ss {ss} -to {to} -i \"{inputPath}\" -c:v {enc} {tagArg}-b:v 10000k -c:a aac -b:a 192k -movflags +faststart -progress pipe:1 \"{outputPath}\"";
        }

        await RunFfmpegAsync(args, duration, progress, ct);
    }

    public Task ExportForDiscordAsync(string inputPath, string outputPath, double startSeconds,
        double endSeconds, double targetSizeMb, string encoder, IProgress<double>? progress = null,
        CancellationToken ct = default) =>
        ExportSelectionAsync(inputPath, outputPath, [new VideoRange(startSeconds, endSeconds)],
            targetSizeMb, encoder, progress, ct);

    public Task ExportSelectionAsync(string inputPath, string outputPath, IReadOnlyList<VideoRange> ranges,
        double? targetSizeMb, string encoder, IProgress<double>? progress = null, CancellationToken ct = default) =>
        DiscordExport.EncodeAsync(outputPath, targetSizeMb,
            (path, budget) => ExportSelectionCoreAsync(inputPath, path, ranges, budget, encoder, progress, ct), ct);

    private async Task ExportSelectionCoreAsync(string inputPath, string outputPath, IReadOnlyList<VideoRange> ranges,
        long? budgetBytes, string encoder, IProgress<double>? progress, CancellationToken ct)
    {
        ClipSelection.Validate(ranges);
        var duration = ranges.Sum(r => r.Duration);
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var share = budgetBytes.HasValue ? DiscordExport.Plan(budgetBytes.Value, duration) : null;
        var audioKbps = share?.AudioKbps ?? 192;
        var videoKbps = share?.VideoKbps ?? 16000;
        var maxKbps = share?.VideoKbps ?? (int)(videoKbps * 1.15);
        var scale = share is null ? "" : $",scale=-2:'max(2,trunc(min({share.MaxHeight},ih)/2)*2)'";

        // Decode only the selected windows. Rebase each stream before concatenating so no
        // duplicate frames or keyframe pre-roll from the source enter the shared file.
        var sourceAudioCount = await CountAudioStreamsAsync(inputPath, ct);
        var mixAudio = share is not null && sourceAudioCount > 1;
        var audioCount = mixAudio ? 1 : sourceAudioCount;
        var inputs = new StringBuilder();
        var filters = new StringBuilder();
        var joined = new StringBuilder();
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            var start = range.StartSeconds.ToString("F6", CultureInfo.InvariantCulture);
            var length = range.Duration.ToString("F6", CultureInfo.InvariantCulture);
            inputs.Append($"-threads 2 -ss {start} -t {length} -i \"{inputPath}\" ");
            filters.Append($"[{i}:v:0]setpts=PTS-STARTPTS[v{i}];");
            joined.Append($"[v{i}]");
            if (mixAudio)
            {
                for (int a = 0; a < sourceAudioCount; a++) filters.Append($"[{i}:a:{a}]");
                filters.Append($"amix=inputs={sourceAudioCount}:duration=longest,asetpts=PTS-STARTPTS[a{i}_0];");
                joined.Append($"[a{i}_0]");
                continue;
            }
            for (int a = 0; a < audioCount; a++)
            {
                filters.Append($"[{i}:a:{a}]asetpts=PTS-STARTPTS[a{i}_{a}];");
                joined.Append($"[a{i}_{a}]");
            }
        }
        filters.Append(joined).Append($"concat=n={ranges.Count}:v=1:a={audioCount}[v]");
        var maps = new StringBuilder("-map \"[out]\" ");
        for (int a = 0; a < audioCount; a++)
        {
            filters.Append($"[audio{a}]");
            maps.Append($"-map \"[audio{a}]\" ");
        }
        filters.Append($";[v]null{scale}[out]");
        var enc = share is not null ? DiscordExport.Encoder : string.IsNullOrWhiteSpace(encoder) ? "libx264" : encoder;
        var shareOptions = share is null ? "" : $"-threads 3 -fpsmax {share.MaxFps} -ac 2";
        var preset = enc is "libx264" or "libx265" ? "-preset veryfast" : "";
        var tag = EncoderProber.IsHevcEncoder(enc) ? "-tag:v hvc1" : "";
        var args = $"-y -hide_banner -loglevel error {inputs}-filter_complex \"{filters}\" {maps}" +
            $"-c:v {enc} {preset} {tag} {shareOptions} -b:v {videoKbps}k -maxrate {maxKbps}k -bufsize {videoKbps * 2}k " +
            $"-pix_fmt yuv420p -c:a aac -b:a {audioKbps}k -movflags +faststart -progress pipe:1 \"{outputPath}\"";
        await RunFfmpegAsync(args, duration, progress, ct);
    }

    internal async Task<int> CountAudioStreamsAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(_ffprobePath))
        {
            var info = await ProbeViaFfmpegStderrAsync(path, ct);
            return CountAudioStreamsFromFfmpegStderr(info);
        }
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = _ffprobePath,
            Arguments = $"-v error -select_streams a -show_entries stream=index -of csv=p=0 \"{path}\"",
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new InvalidOperationException("無法啟動 FFprobe。");
        TrySetBelowNormalPriority(process);
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException("無法讀取影片音軌。");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
    }

    internal async Task<(double DurationSeconds, int AudioTracks)> ProbeExportMediaAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return (0, 0);
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(_ffprobePath))
        {
            // Older/custom installations can provide just FFmpeg. Both legacy probes
            // read the same header; parse it once instead of starting it twice.
            var log = await ProbeViaFfmpegStderrAsync(path, ct);
            ct.ThrowIfCancellationRequested();
            return (ParseDurationFromFfmpegStderr(log), CountAudioStreamsFromFfmpegStderr(log));
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = _ffprobePath,
                Arguments = $"-v error -show_entries format=duration:stream=codec_type -of json \"{path}\"",
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
            });
            if (process is not null)
            {
                TrySetBelowNormalPriority(process);
                using var cancel = ct.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                });
                var stdout = process.StandardOutput.ReadToEndAsync(ct);
                var stderr = process.StandardError.ReadToEndAsync(ct);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(ct));
                if (process.ExitCode == 0)
                {
                    using var json = JsonDocument.Parse(await stdout);
                    var root = json.RootElement;
                    if (root.TryGetProperty("format", out var format) &&
                        format.TryGetProperty("duration", out var duration) &&
                        double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                        double.IsFinite(seconds) && seconds > 0 &&
                        root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                    {
                        var count = 0;
                        foreach (var stream in streams.EnumerateArray())
                        {
                            if (!stream.TryGetProperty("codec_type", out var type) || type.GetString() is not { Length: > 0 } kind)
                                throw new InvalidDataException("Incomplete FFprobe stream information.");
                            if (kind == "audio") count++;
                        }
                        return (seconds, count);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException
                                   or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            // Custom FFprobe builds that can't supply combined JSON retain the old behavior.
        }

        var oldDuration = await ProbeDurationSecondsAsync(path, ct);
        return (oldDuration, oldDuration > 0 ? await CountAudioStreamsAsync(path, ct) : 0);
    }

    private static int CountAudioStreamsFromFfmpegStderr(string log) =>
        Regex.Matches(log, @"Stream\s+#\d+:\d+[^\r\n]*?Audio:", RegexOptions.IgnoreCase).Count;

    public async Task<bool> HasAudioStreamAsync(string videoPath, CancellationToken ct = default)
    {
        if (!File.Exists(videoPath))
        {
            return false;
        }

        try
        {
            if (File.Exists(_ffprobePath))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _ffprobePath,
                    Arguments = $"-v error -select_streams a -show_entries stream=index -of csv=p=0 \"{videoPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    TrySetBelowNormalPriority(proc);
                    var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    return !string.IsNullOrWhiteSpace(stdout);
                }
            }

            if (File.Exists(_ffmpegPath))
            {
                var fbPsi = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    Arguments = $"-hide_banner -i \"{videoPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var fbProc = Process.Start(fbPsi);
                if (fbProc is not null)
                {
                    TrySetBelowNormalPriority(fbProc);
                    var stderr = await fbProc.StandardError.ReadToEndAsync(ct);
                    await fbProc.WaitForExitAsync(ct);
                    return stderr.Contains("Audio:", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            // Fall through safely when probing cannot confirm audio stream presence.
        }

        return false;
    }

    public async Task<bool> ProbeIsHevcAsync(string videoPath, CancellationToken ct = default)
    {
        if (!File.Exists(videoPath))
        {
            return false;
        }

        try
        {
            if (File.Exists(_ffprobePath))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _ffprobePath,
                    Arguments = $"-v error -select_streams v:0 -show_entries stream=codec_name -of default=noprint_wrappers=1:nokey=1 \"{videoPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    TrySetBelowNormalPriority(proc);
                    var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    return stdout.Trim().Contains("hevc", StringComparison.OrdinalIgnoreCase);
                }
            }

            if (File.Exists(_ffmpegPath))
            {
                var stderr = await ProbeViaFfmpegStderrAsync(videoPath, ct);
                return ParseIsHevcFromFfmpegStderr(stderr);
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public Task ExportMontageAsync(
        IReadOnlyList<EditorSegment> segments,
        string outputPath,
        int targetWidth,
        int targetHeight,
        int fps,
        double? targetSizeMb,
        string encoder,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        int? sessionAudioTracks = null) =>
        ExportMontageWithFormatAsync(segments, outputPath, targetWidth, targetHeight, fps, targetSizeMb,
            encoder, progress, ct, sessionAudioTracks, null);

    internal Task ExportMontageWithFormatAsync(IReadOnlyList<EditorSegment> segments, string outputPath,
        int targetWidth, int targetHeight, int fps, double? targetSizeMb, string encoder, IProgress<double>? progress,
        CancellationToken ct, int? sessionAudioTracks, Action<int, int>? renderedFormat) =>
        DiscordExport.EncodeAsync(outputPath, targetSizeMb is > 0 ? targetSizeMb : null,
            (path, budget) => ExportMontageCoreAsync(segments, path, targetWidth, targetHeight, fps,
                budget, encoder, progress, ct, sessionAudioTracks, renderedFormat), ct);

    private async Task ExportMontageCoreAsync(IReadOnlyList<EditorSegment> segments, string outputPath,
        int targetWidth, int targetHeight, int fps, long? budgetBytes, string encoder, IProgress<double>? progress,
        CancellationToken ct, int? sessionAudioTracks, Action<int, int>? renderedFormat)
    {
        if (segments.Count == 0)
        {
            throw new InvalidOperationException("合輯時間軸沒有任何可用片段。");
        }

        var normalizedFps = Math.Clamp(fps <= 0 ? 60 : fps, 24, 144);
        var w = Math.Max(640, targetWidth - (targetWidth % 2));
        var h = Math.Max(360, targetHeight - (targetHeight % 2));

        var validSegments = segments
            .Where(s => !string.IsNullOrWhiteSpace(s.FilePath) && File.Exists(s.FilePath) &&
                        s.TrimEndSeconds > s.TrimStartSeconds + (sessionAudioTracks.HasValue ? 0 : 0.08))
            .ToList();
        if (validSegments.Count == 0)
        {
            throw new InvalidOperationException("找不到可匯出的有效來源影片檔。");
        }

        var minimumDuration = sessionAudioTracks.HasValue ? 0 : 0.1;
        var totalDuration = validSegments.Sum(s => Math.Max(minimumDuration, s.TrimEndSeconds - s.TrimStartSeconds));
        var share = budgetBytes.HasValue ? DiscordExport.Plan(budgetBytes.Value, totalDuration) : null;
        var audioKbps = share?.AudioKbps ?? 160;
        var videoKbps = share?.VideoKbps ?? 12000;
        var maxKbps = share?.VideoKbps ?? (int)(videoKbps * 1.15);
        if (share is not null)
        {
            if (h > share.MaxHeight)
            {
                w = Math.Max(2, (int)(w * (double)share.MaxHeight / h / 2) * 2);
                h = share.MaxHeight;
            }
            normalizedFps = Math.Min(normalizedFps, share.MaxFps);
        }
        var enc = share is not null ? DiscordExport.Encoder : string.IsNullOrWhiteSpace(encoder) ? "libx264" : encoder;
        var encPreset = enc switch
        {
            "libx264" or "libx265" => "-preset veryfast",
            "h264_nvenc" or "hevc_nvenc" => "-preset p4",
            _ => string.Empty
        };
        if (share is not null) encPreset += " -threads 3";
        var outIsHevc = EncoderProber.IsHevcEncoder(enc);

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        var workDir = Path.Combine(Path.GetTempPath(), $"owlrec_montage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var normalizedParts = new List<string>(validSegments.Count);
            var vf = $"scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={normalizedFps},format=yuv420p";
            // Many edits contain several cuts of the same finished clip. Starting FFprobe/FFmpeg
            // again for each cut adds overhead without changing the audio result.
            // A false/zero result may also represent an inconclusive custom FFmpeg probe.
            var audioCounts = new ExportAudioProbeCache<int>(CountAudioStreamsAsync, count => count > 0);
            var audioPresence = new ExportAudioProbeCache<bool>(HasAudioStreamAsync, present => present);

            for (var i = 0; i < validSegments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var seg = validSegments[i];
                var segDur = Math.Max(minimumDuration, seg.TrimEndSeconds - seg.TrimStartSeconds);
                var ss = Math.Max(0, seg.TrimStartSeconds).ToString("F6", CultureInfo.InvariantCulture);
                var durStr = segDur.ToString("F6", CultureInfo.InvariantCulture);
                var partPath = Path.Combine(workDir, $"part_{i:D3}.ts");

                var volStr = Math.Clamp(seg.Volume, 0.0, 2.0).ToString("F2", CultureInfo.InvariantCulture);
                var partIdx = i;
                var segProgress = new Progress<double>(pct =>
                {
                    var overall = ((partIdx + pct / 100.0) / validSegments.Count) * 90.0;
                    progress?.Report(Math.Clamp(overall, 0, 90.0));
                });

                string args;
                if (sessionAudioTracks is int audioTracks)
                {
                    var inputTracks = audioTracks == 0 ? 0 : await audioCounts.GetAsync(seg.FilePath, ct);
                    var inputs = $"-ss {ss} -t {durStr} -i \"{seg.FilePath}\"";
                    if (inputTracks < audioTracks)
                        inputs += " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=48000";
                    var audioMaps = string.Join(' ', Enumerable.Range(0, audioTracks).Select(track =>
                        track < inputTracks ? $"-map 0:a:{track}" : "-map 1:a:0"));
                    var audioFilter = "-af apad";
                    if (share is not null && audioTracks == 1 && inputTracks > 1)
                    {
                        inputs += " -filter_complex \"[0:a:0][0:a:1]amix=inputs=2:duration=longest,apad[mix]\"";
                        audioMaps = "-map \"[mix]\"";
                        audioFilter = string.Empty;
                    }
                    var audio = audioTracks == 0 ? "-an" : $"{audioFilter} -c:a aac -ar 48000 -ac 2 -b:a {audioKbps}k";
                    args = $"-y -hide_banner -loglevel error {inputs} -map 0:v:0 {audioMaps} " +
                        $"-vf \"{vf}\" -c:v {enc} {encPreset} -b:v {videoKbps}k -maxrate {maxKbps}k -bufsize {videoKbps * 2}k " +
                        $"{audio} -t {durStr} -f mpegts -progress pipe:1 \"{partPath}\"";
                }
                else if (await audioPresence.GetAsync(seg.FilePath, ct))
                {
                    var af = Math.Abs(seg.Volume - 1.0) > 0.02 ? $"-af \"volume={volStr}\"" : string.Empty;
                    args =
                        $"-y -hide_banner -loglevel error -ss {ss} -t {durStr} -i \"{seg.FilePath}\" " +
                        $"-vf \"{vf}\" {af} -c:v {enc} {encPreset} -b:v {videoKbps}k -maxrate {maxKbps}k -bufsize {videoKbps * 2}k " +
                        $"-c:a aac -ar 48000 -ac 2 -b:a {audioKbps}k -f mpegts -progress pipe:1 \"{partPath}\"";
                }
                else
                {
                    args =
                        $"-y -hide_banner -loglevel error -ss {ss} -t {durStr} -i \"{seg.FilePath}\" " +
                        $"-f lavfi -t {durStr} -i anullsrc=channel_layout=stereo:sample_rate=48000 " +
                        $"-map 0:v:0 -map 1:a:0 -vf \"{vf}\" -c:v {enc} {encPreset} -b:v {videoKbps}k -maxrate {maxKbps}k -bufsize {videoKbps * 2}k " +
                        $"-c:a aac -ar 48000 -ac 2 -b:a {audioKbps}k -shortest -f mpegts -progress pipe:1 \"{partPath}\"";
                }

                await RunFfmpegAsync(args, segDur, segProgress, ct);
                normalizedParts.Add(partPath);
            }

            progress?.Report(92);
            await ConcatFilesLosslessAsync(normalizedParts, outputPath, outIsHevc, ct);
            renderedFormat?.Invoke(h, normalizedFps);

            progress?.Report(100);
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
        }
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
        TrySetBelowNormalPriority(proc);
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

    private static void TrySetBelowNormalPriority(Process proc)
    {
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
