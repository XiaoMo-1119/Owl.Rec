using System.Diagnostics;
using OwlRec.Core.Capture;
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

        var trimmedMp4 = Path.Combine(_tempDir, "trimmed.mp4");
        await exporter.TrimClipAsync(mergedMp4, trimmedMp4, 1.0, 4.0, lossless: true, encoder: "libx264");
        Assert.True(File.Exists(trimmedMp4));

        var discordMp4 = Path.Combine(_tempDir, "discord10.mp4");
        await exporter.ExportForDiscordAsync(mergedMp4, discordMp4, 0, 5.0, 10.0, "libx264");
        Assert.True(File.Exists(discordMp4));
        var dcSize = new FileInfo(discordMp4).Length;
        Assert.InRange(dcSize, 10_000, 10L * 1024 * 1024);

        // Stitch two highlight parts into a single match highlight MP4
        var stitchedMp4 = Path.Combine(_tempDir, "stitched_match.mp4");
        await exporter.AppendHighlightToSessionMp4Async([trimmedMp4, trimmedMp4], stitchedMp4);
        Assert.True(File.Exists(stitchedMp4));
        var stitchedDur = await exporter.ProbeDurationSecondsAsync(stitchedMp4);
        Assert.True(stitchedDur >= 5.0);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
