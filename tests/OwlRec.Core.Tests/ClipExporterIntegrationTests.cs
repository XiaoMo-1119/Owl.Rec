using System.Diagnostics;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ClipExporterIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "owlrec_exp_" + Guid.NewGuid().ToString("N"));

    public ClipExporterIntegrationTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task ConcatTrimThumbnailAndDiscordExportWorkEndToEnd()
    {
        var provisioner = new FfmpegProvisioner(new AppPaths(_tempDir));
        var loc = provisioner.Resolve();
        Assert.True(loc.IsReady, "FFmpeg must be provisioned before running integration tests (scripts/setup-ffmpeg.ps1).");

        // Generate 3 x 2s synthetic MPEG-TS segments with video + audio
        var segPattern = Path.Combine(_tempDir, "seg_%03d.ts");
        var genPsi = new ProcessStartInfo
        {
            FileName = loc.FfmpegPath,
            Arguments = $"-y -hide_banner -loglevel error -f lavfi -i testsrc=size=1280x720:rate=30:duration=6 -f lavfi -i sine=frequency=440:sample_rate=48000:duration=6 -c:v libx264 -preset ultrafast -g 60 -c:a aac -f segment -segment_time 2 -segment_format mpegts \"{segPattern}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using (var genProc = Process.Start(genPsi)!)
        {
            await genProc.WaitForExitAsync();
            Assert.Equal(0, genProc.ExitCode);
        }

        var segments = Directory.GetFiles(_tempDir, "seg_*.ts").OrderBy(x => x).ToList();
        Assert.True(segments.Count >= 2);

        var exporter = new ClipExporter(loc.FfmpegPath, loc.FfprobePath);
        var mergedMp4 = Path.Combine(_tempDir, "merged.mp4");
        await exporter.ConcatSegmentsToMp4Async(segments, mergedMp4);
        Assert.True(File.Exists(mergedMp4));

        var duration = await exporter.ProbeDurationSecondsAsync(mergedMp4);
        Assert.True(duration >= 5.0);

        var thumbPath = Path.Combine(_tempDir, "thumb.jpg");
        await exporter.GenerateThumbnailAsync(mergedMp4, thumbPath, 1.0);
        Assert.True(File.Exists(thumbPath) && new FileInfo(thumbPath).Length > 1000);

        // A successful exit with no frames still needs a beginning-of-file fallback.
        var beyondEnd = Path.Combine(_tempDir, "past-the-end.jpg");
        await exporter.GenerateThumbnailAsync(mergedMp4, beyondEnd, 3600);
        Assert.True(new FileInfo(beyondEnd).Length > 1000);

        var library = new SqliteClipRepository(Path.Combine(_tempDir, "posters.sqlite"));
        var cache = Path.Combine(_tempDir, "poster-cache");
        var source = new ClipRecord { FilePath = mergedMp4, DurationSeconds = duration, Title = "Keep user title" };
        await library.InsertClipAsync(source);
        Task<string> Repair(string ffmpeg, bool unreadable = false) =>
            OwlRecOrchestrator.RepairLibraryThumbnailAsync(library, cache, ffmpeg, source.Id, unreadable);
        Assert.Equal("failed", await Repair(Path.Combine(_tempDir, "absent.exe")));
        Assert.Equal("ready", await Repair(loc.FfmpegPath));
        var repaired = (await library.GetClipByIdAsync(source.Id))!;
        Assert.Equal(source.Title, repaired.Title);
        Assert.True(new FileInfo(repaired.ThumbnailPath).Length > 1000);
        Assert.Equal("ready", await Repair(loc.FfmpegPath));
        Assert.Equal(repaired.ThumbnailPath, (await library.GetClipByIdAsync(source.Id))!.ThumbnailPath);
        var absent = new ClipRecord { FilePath = Path.Combine(_tempDir, "missing.mp4"), ThumbnailPath = repaired.ThumbnailPath };
        await library.InsertClipAsync(absent);
        Assert.Equal("missing", await OwlRecOrchestrator.RepairLibraryThumbnailAsync(library, cache, loc.FfmpegPath, absent.Id, false));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var trimmedMp4 = Path.Combine(_tempDir, "trimmed.mp4");
        await exporter.TrimClipAsync(mergedMp4, trimmedMp4, 1.0, 4.0, lossless: true, encoder: "libx264");
        Assert.True(File.Exists(trimmedMp4));

        var discordMp4 = Path.Combine(_tempDir, "discord10.mp4");
        await exporter.ExportForDiscordAsync(mergedMp4, discordMp4, 0, 5.0, 10.0, "libx264");
        Assert.True(File.Exists(discordMp4));
        var dcSize = new FileInfo(discordMp4).Length;
        Assert.InRange(dcSize, 10_000, 10L * 1024 * 1024);

        var selection = Path.Combine(_tempDir, "selection.mp4");
        await exporter.ExportSelectionAsync(mergedMp4, selection,
            [new VideoRange(0.55, 1.55), new VideoRange(4.1, 4.85)], 25, "libx264");
        Assert.InRange(await exporter.ProbeDurationSecondsAsync(selection), 1.70, 1.83);
        Assert.True(await exporter.HasAudioStreamAsync(selection));

        // Installed builds ship FFmpeg alone. Preserve both game and mic tracks on a normal export.
        var dual = Path.Combine(_tempDir, "dual.mp4");
        using (var duplicate = Process.Start(new ProcessStartInfo
        {
            FileName = loc.FfmpegPath,
            Arguments = $"-y -hide_banner -loglevel error -i \"{mergedMp4}\" -map 0:v -map 0:a -map 0:a -c copy \"{dual}\"",
            UseShellExecute = false, CreateNoWindow = true
        })!)
        {
            await duplicate.WaitForExitAsync();
            Assert.Equal(0, duplicate.ExitCode);
        }
        var installed = new ClipExporter(loc.FfmpegPath, Path.Combine(_tempDir, "absent.exe"));
        var dualOut = Path.Combine(_tempDir, "dual-output.mp4");
        await installed.ExportSelectionAsync(dual, dualOut, [new VideoRange(0.4, 1.5)], null, "libx264");
        Assert.Equal(2, await installed.CountAudioStreamsAsync(dualOut, default));
        Assert.InRange(await installed.ProbeDurationSecondsAsync(dualOut), 1.05, 1.18);
        Assert.Equal((await installed.ProbeDurationSecondsAsync(dualOut), 2),
            await installed.ProbeExportMediaAsync(dualOut, default));
        Assert.Equal((await exporter.ProbeDurationSecondsAsync(dualOut), 2),
            await exporter.ProbeExportMediaAsync(dualOut, default));
        var micPreview = Path.Combine(_tempDir, "microphone.m4a");
        await installed.ExtractMicrophonePreviewAsync(dual, micPreview, default);
        Assert.Equal(1, await installed.CountAudioStreamsAsync(micPreview, default));
        var dualDiscord = Path.Combine(_tempDir, "dual-discord.mp4");
        await installed.ExportForDiscordAsync(dual, dualDiscord, 0, 1.5, 10, "libx264");
        Assert.Equal(1, await installed.CountAudioStreamsAsync(dualDiscord, default));
        Assert.Equal((await exporter.ProbeDurationSecondsAsync(dualDiscord), 1),
            await exporter.ProbeExportMediaAsync(dualDiscord, default));

        // Stitch two highlight parts into a single match highlight MP4
        var stitchedMp4 = Path.Combine(_tempDir, "stitched_match.mp4");
        await exporter.AppendHighlightToSessionMp4Async([trimmedMp4, trimmedMp4], stitchedMp4);
        Assert.True(File.Exists(stitchedMp4));
        var stitchedDur = await exporter.ProbeDurationSecondsAsync(stitchedMp4);
        Assert.True(stitchedDur >= 5.0);

        // Export montage combining mixed-resolution and video-only sources
        var silentClip = Path.Combine(_tempDir, "silent_360p.mp4");
        var silentPsi = new ProcessStartInfo
        {
            FileName = loc.FfmpegPath,
            Arguments = $"-y -hide_banner -loglevel error -f lavfi -i testsrc=size=640x360:rate=30:duration=2.5 -c:v libx264 -preset ultrafast \"{silentClip}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using (var silentProc = Process.Start(silentPsi)!)
        {
            await silentProc.WaitForExitAsync();
            Assert.Equal(0, silentProc.ExitCode);
        }

        var silentSelection = Path.Combine(_tempDir, "silentSelection.mp4");
        await exporter.ExportSelectionAsync(silentClip, silentSelection,
            [new VideoRange(0.2, 0.55), new VideoRange(1.1, 1.65)], null, "libx264");
        Assert.InRange(await exporter.ProbeDurationSecondsAsync(silentSelection), 0.85, 0.99);
        Assert.False(await exporter.HasAudioStreamAsync(silentSelection));
        Assert.Equal((await exporter.ProbeDurationSecondsAsync(silentSelection), 0),
            await exporter.ProbeExportMediaAsync(silentSelection, default));

        var montageOut = Path.Combine(_tempDir, "montage_out.mp4");
        await exporter.ExportMontageAsync(
            [
                new EditorSegment
                {
                    ClipId = "a",
                    ClipTitle = "Clip A",
                    FilePath = mergedMp4,
                    SourceDurationSeconds = duration,
                    TrimStartSeconds = 1.0,
                    TrimEndSeconds = 3.0,
                    Volume = 1.0
                },
                new EditorSegment
                {
                    ClipId = "b",
                    ClipTitle = "Silent Clip",
                    FilePath = silentClip,
                    SourceDurationSeconds = 2.5,
                    TrimStartSeconds = 0.2,
                    TrimEndSeconds = 2.2,
                    Volume = 1.0
                }
            ],
            montageOut,
            1280,
            720,
            30,
            null,
            "libx264");

        Assert.True(File.Exists(montageOut));
        Assert.True(await exporter.HasAudioStreamAsync(montageOut));
        var montageDur = await exporter.ProbeDurationSecondsAsync(montageOut);
        Assert.InRange(montageDur, 3.3, 4.8);

        var sessionOut = Path.Combine(_tempDir, "session.mp4");
        await exporter.ExportMontageAsync(
            [
                new EditorSegment { FilePath = dual, TrimStartSeconds = 0.55, TrimEndSeconds = 1.55 },
                new EditorSegment { FilePath = silentClip, TrimStartSeconds = 0.75, TrimEndSeconds = 1.5 }
            ],
            sessionOut, 1280, 720, 30, null, "libx264", sessionAudioTracks: 2);
        Assert.InRange(await exporter.ProbeDurationSecondsAsync(sessionOut), 1.70, 1.90);
        Assert.Equal(2, await exporter.CountAudioStreamsAsync(sessionOut, default));
    }

    [Theory]
    [InlineData("1440p", "2560x1440")]
    [InlineData("2160p", "3840x2160")]
    public async Task EditorMontageWritesSelectedResolution(string resolution, string expectedDimensions)
    {
        var paths = new AppPaths(_tempDir);
        var ffmpeg = new FfmpegProvisioner(paths).Resolve();
        Assert.True(ffmpeg.IsReady, "FFmpeg must be provisioned before running integration tests.");
        var input = Path.Combine(_tempDir, "source.mp4");
        var generate = new ProcessStartInfo(ffmpeg.FfmpegPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-y", "-v", "error", "-f", "lavfi", "-i",
                     "color=c=blue:s=320x180:r=30:d=0.5", "-c:v", "libx264", "-preset", "ultrafast", input })
            generate.ArgumentList.Add(arg);
        using (var process = Process.Start(generate)!)
        {
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }

        var store = new SettingsStore(paths);
        var settings = store.Load();
        settings.OutputDirectory = Path.Combine(_tempDir, "output");
        settings.OutputDirectoryIsCustom = true;
        settings.CustomFfmpegPath = ffmpeg.FfmpegPath;
        settings.EncoderPreference = EncoderPreference.X264;
        settings.VideoCodec = VideoCodec.H264;
        store.Save(settings);
        await using var host = new OwlRecOrchestrator(paths);
        await host.ReprobeEncodersAsync();

        var clip = await host.ExportMontageAsync(new MontageExportRequest
        {
            OutputTitle = "resolution-check",
            Resolution = resolution,
            Fps = 60,
            Segments = [new EditorSegment { FilePath = input, TrimEndSeconds = 0.4 }],
        });
        var probe = new ProcessStartInfo(ffmpeg.FfprobePath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "-v", "error", "-select_streams", "v:0",
                     "-show_entries", "stream=width,height", "-of", "csv=p=0:s=x", clip.FilePath })
            probe.ArgumentList.Add(arg);
        using var probeProcess = Process.Start(probe)!;
        var dimensions = (await probeProcess.StandardOutput.ReadToEndAsync()).Trim();
        await probeProcess.WaitForExitAsync();
        Assert.Equal(0, probeProcess.ExitCode);
        Assert.Equal(expectedDimensions, dimensions);
        Assert.Equal(resolution, clip.Metadata?.Resolution);
    }

    [Fact]
    public async Task ExportAudioProbeIsLocalAndNeverReusesStaleOrInconclusiveEvidence()
    {
        var file = Path.Combine(_tempDir, "fixture.mp4");
        await File.WriteAllTextAsync(file, "One synthetic stream");
        var calls = 0;
        var rangeResult = 1;
        var cache = new ExportAudioProbeCache<int>((_, _) =>
        {
            calls++;
            return Task.FromResult(rangeResult);
        }, n => n > 0);
        Assert.Equal(1, await cache.GetAsync(file, default));
        Assert.Equal(1, await cache.GetAsync(file, default));
        Assert.Equal(1, calls); // none of the later same-file cuts launches the audio probe again

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync(file, canceled.Token));
        Assert.Equal(1, calls);

        await File.AppendAllTextAsync(file, " + new track");
        rangeResult = 2;
        Assert.Equal(2, await cache.GetAsync(file, default));
        Assert.Equal(2, calls);

        await File.AppendAllTextAsync(file, " + changed again");
        rangeResult = 0; // an older custom FFmpeg may return an unknown audio count as zero
        Assert.Equal(0, await cache.GetAsync(file, default));
        Assert.Equal(0, await cache.GetAsync(file, default));
        Assert.Equal(4, calls);

        var changedDuringProbe = new ExportAudioProbeCache<bool>(async (path, ct) =>
        {
            await File.AppendAllTextAsync(path, ".", ct);
            ++calls;
            return true;
        }, present => present);
        Assert.True(await changedDuringProbe.GetAsync(file, default));
        Assert.True(await changedDuringProbe.GetAsync(file, default));
        Assert.Equal(6, calls);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
