using System.Diagnostics;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class FfmpegArgumentsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "owlrec_args_" + Guid.NewGuid().ToString("N"));

    public FfmpegArgumentsTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WgcCannotSubstituteDesktopWhenWindowIsMissing(bool gdi)
    {
        var settings = new AppSettings { CaptureSource = CaptureSourceMode.GameWindowWgc };
        var error = Assert.Throws<InvalidOperationException>(() => UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "libx264", 0, 1280, 720, null, false, gdi, null, null, _tempDir));
        Assert.Equal(UnifiedSegmentRecorder.WindowUnavailable, error.Message);
    }

    [Fact]
    public async Task WgcWithoutGameLeavesRecorderStopped()
    {
        await using var recorder = new UnifiedSegmentRecorder(new AppPaths(_tempDir), new MonitorLocator());
        var settings = new AppSettings { CaptureSource = CaptureSourceMode.GameWindowWgc };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => recorder.StartAsync(
            "unused.exe", "unused.exe", settings, [], "generic", "test", RecordingMode.FullMatch, IntPtr.Zero));
        Assert.Equal(UnifiedSegmentRecorder.WindowUnavailable, error.Message);
        Assert.False(recorder.IsRunning);
        Assert.Null(recorder.MatchStartUtc);
    }

    [Fact]
    public void BuildFfmpegArgumentsUsesDirectZeroCopyWithoutScaleD3d11OrHwdownload()
    {
        var settings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.AutoGameMonitorDxgi,
            Fps = 60,
            Resolution = VideoResolutionPreset.P1080,
            VideoBitrateKbps = 12000,
            Audio = new AudioSettings { TrackMode = AudioTrackMode.SingleMixed }
        };

        var zeroCopyArgs = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "h264_nvenc", 0, 1920, 1080, null,
            useZeroCopyGpu: true, useGdigrabFallback: false,
            @"\\.\pipe\mix", null, _tempDir);

        Assert.DoesNotContain("-thread_queue_size", zeroCopyArgs);
        Assert.DoesNotContain("-reset_timestamps", zeroCopyArgs);
        Assert.DoesNotContain("scale_d3d11", zeroCopyArgs);
        Assert.DoesNotContain("hwdownload", zeroCopyArgs);
        Assert.DoesNotContain("-vf", zeroCopyArgs);
        Assert.DoesNotContain("-filter_complex", zeroCopyArgs);
        Assert.Contains("-map 0:v -map 1:a", zeroCopyArgs);
        Assert.Contains("-max_muxing_queue_size 1024", zeroCopyArgs);
        Assert.Contains("-bf 0", zeroCopyArgs);
        Assert.Contains("-fps_mode cfr", zeroCopyArgs);

        var gdiArgs = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "libx264", 0, 1920, 1080, null,
            useZeroCopyGpu: false, useGdigrabFallback: true,
            @"\\.\pipe\sys", null, _tempDir);

        Assert.DoesNotContain("-thread_queue_size", gdiArgs);
        Assert.Contains("-f gdigrab", gdiArgs);
    }

    [Fact]
    public async Task GeneratedOutputPipelineExecutesCleanlyWithRealFfmpeg()
    {
        var loc = new FfmpegProvisioner(new AppPaths(_tempDir)).Resolve();
        Assert.True(loc.IsReady);

        var settings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.AutoGameMonitorDxgi,
            Fps = 60,
            Resolution = VideoResolutionPreset.P1080,
            VideoBitrateKbps = 12000,
            Audio = new AudioSettings { TrackMode = AudioTrackMode.SingleMixed }
        };

        // Probe encoders on this host/CI runner so headless VMs without NVIDIA GPUs use libx264 cleanly
        var available = await new EncoderProber().ProbeAvailableEncodersAsync(loc.FfmpegPath);
        var encoder = EncoderProber.ResolveEncoder(EncoderPreference.Auto, VideoCodec.H264, available);

        var generated = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, encoder, 0, 1920, 1080, null,
            useZeroCopyGpu: false, useGdigrabFallback: false,
            "PIPE_MIX", null, _tempDir);

        var outputStartIdx = generated.IndexOf("-vf", StringComparison.Ordinal);
        Assert.True(outputStartIdx > 0);
        var outputPart = generated[outputStartIdx..].Replace("hwdownload,format=bgra,", string.Empty);

        var testArgs =
            "-y -hide_banner -loglevel error " +
            "-f lavfi -i \"testsrc=size=1920x1080:rate=60:duration=2\" " +
            "-f lavfi -i \"anullsrc=r=48000:cl=stereo:d=2\" " +
            outputPart;

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = loc.FfmpegPath,
            Arguments = testArgs,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.True(proc.ExitCode == 0, $"FFmpeg exited with {proc.ExitCode}: {stderr}");
        var segments = Directory.GetFiles(_tempDir, "seg_*.ts");
        Assert.NotEmpty(segments);
    }

    [Fact]
    public void BuildFfmpegArguments_SupportsHevcEncodersWithHvc1Tag()
    {
        var settings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.AutoGameMonitorDxgi,
            Fps = 60,
            Resolution = VideoResolutionPreset.P1080,
            VideoBitrateKbps = 12000,
            VideoCodec = VideoCodec.H265
        };

        var nvencHevc = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "hevc_nvenc", 0, 1920, 1080, null,
            useZeroCopyGpu: true, useGdigrabFallback: false,
            null, null, _tempDir);
        Assert.Contains("-c:v hevc_nvenc", nvencHevc);
        Assert.Contains("-tag:v hvc1", nvencHevc);

        var x265Args = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, "libx265", 0, 1920, 1080, null,
            useZeroCopyGpu: false, useGdigrabFallback: false,
            null, null, _tempDir);
        Assert.Contains("-c:v libx265 -preset veryfast -x265-params bframes=0:scenecut=0", x265Args);
        Assert.Contains("-tag:v hvc1", x265Args);
    }

    [Fact]
    public async Task WgcRawvideoPipeArgumentsEncodeValidSegmentsWithRealFfmpeg()
    {
        var loc = new FfmpegProvisioner(new AppPaths(_tempDir)).Resolve();
        Assert.True(loc.IsReady);

        var settings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.GameWindowWgc,
            Fps = 60,
            Resolution = VideoResolutionPreset.P720,
            VideoBitrateKbps = 6000
        };

        var available = await new EncoderProber().ProbeAvailableEncodersAsync(loc.FfmpegPath);
        var encoder = EncoderProber.ResolveEncoder(EncoderPreference.Auto, VideoCodec.H264, available);

        var rawArgs = UnifiedSegmentRecorder.BuildFfmpegArguments(
            settings, encoder, 0, 1280, 720, new UnifiedSegmentRecorder.WindowInput(1280, 720, 60, "-"),
            useZeroCopyGpu: false, useGdigrabFallback: false,
            null, null, _tempDir);

        Assert.Contains("-f rawvideo", rawArgs);
        Assert.Contains("-framerate 60 -use_wallclock_as_timestamps 1 -i", rawArgs);
        Assert.Contains("-fps_mode cfr -r 60", rawArgs);
        Assert.DoesNotContain("ddagrab", rawArgs);
        Assert.DoesNotContain("gdigrab", rawArgs);

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = loc.FfmpegPath,
            Arguments = rawArgs,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        var singleFrame = new byte[1280 * 720 * 4];
        // Feed only ~30 frames/sec to a 60 FPS recording, like a saturated capture pipe.
        // Under the old input clock, 65 frames always represented ~1.08s, even with this pacing.
        await proc.StandardInput.BaseStream.WriteAsync(singleFrame);
        var captureClock = Stopwatch.StartNew();
        for (var i = 1; i < 65; i++)
        {
            var delay = TimeSpan.FromSeconds(i / 30d) - captureClock.Elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            await proc.StandardInput.BaseStream.WriteAsync(singleFrame);
        }
        var capturedSeconds = captureClock.Elapsed.TotalSeconds;
        await proc.StandardInput.BaseStream.FlushAsync();
        proc.StandardInput.Close();

        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.True(proc.ExitCode == 0, $"FFmpeg WGC rawvideo exited with {proc.ExitCode}: {stderr}");
        var segments = Directory.GetFiles(_tempDir, "seg_*.ts").OrderBy(x => x).ToList();
        Assert.NotEmpty(segments);

        // Intermediate highlight parts can skip -movflags +faststart cleanly.
        var exporter = new ClipExporter(loc.FfmpegPath, loc.FfprobePath);
        var partMp4 = Path.Combine(_tempDir, "part_nofaststart.mp4");
        await exporter.ConcatSegmentsToMp4Async(segments, partMp4, fastStart: false);
        Assert.True(File.Exists(partMp4) && new FileInfo(partMp4).Length > 0);
        var duration = await exporter.ProbeDurationSecondsAsync(partMp4);
        Assert.InRange(duration, Math.Max(1.8, capturedSeconds - 0.4), capturedSeconds + 0.4);
    }

    [Fact]
    public void WgcFrameThrottleSkipsExcessArrivalsAfterPriming()
    {
        var minIntervalTicks = (long)(Stopwatch.Frequency / (60 * 1.05));
        const long startTicks = 10_000_000L;

        // First frame must never be throttled regardless of timestamp.
        Assert.False(WgcWindowCapture.ShouldSkipFrameArrival(startTicks, 0, minIntervalTicks, hasPrimedFrame: false));

        // 240fps frame (~4.1ms later) is throttled while capturing at 60fps.
        var quarterInterval = minIntervalTicks / 4;
        Assert.True(WgcWindowCapture.ShouldSkipFrameArrival(startTicks + quarterInterval, startTicks, minIntervalTicks, hasPrimedFrame: true));

        // Frame arriving at or after the interval is accepted.
        Assert.False(WgcWindowCapture.ShouldSkipFrameArrival(startTicks + minIntervalTicks, startTicks, minIntervalTicks, hasPrimedFrame: true));
    }

    [Fact]
    public void BuildFfmpegArgumentsCapsCpuFilterThreadsForHardwareEncodersWithFilter()
    {
        var wgcSettings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.GameWindowWgc,
            Fps = 60,
            Resolution = VideoResolutionPreset.P1080
        };
        var wgcNvenc = UnifiedSegmentRecorder.BuildFfmpegArguments(
            wgcSettings, "h264_nvenc", 0, 1920, 1080,
            new UnifiedSegmentRecorder.WindowInput(1920, 1080, 60, @"\\.\pipe\wgc"),
            useZeroCopyGpu: false, useGdigrabFallback: false,
            null, null, _tempDir);
        Assert.Contains("-filter_threads 2 -threads 2", wgcNvenc);
        Assert.DoesNotContain("-filter_complex_threads", wgcNvenc);

        wgcSettings.Audio.TrackMode = AudioTrackMode.SingleMixed;
        string Mixed(string encoder) => UnifiedSegmentRecorder.BuildFfmpegArguments(
            wgcSettings, encoder, 0, 2560, 1440,
            new UnifiedSegmentRecorder.WindowInput(2560, 1440, 60, @"\\.\pipe\wgc"),
            false, false, "sys", "mic", _tempDir);
        Assert.Contains("-filter_complex_threads 2", Mixed("h264_nvenc"));
        Assert.DoesNotContain("-filter_complex_threads", Mixed("libx264"));
        wgcSettings.Audio.TrackMode = AudioTrackMode.DualTrack;
        Assert.DoesNotContain("-filter_complex_threads", Mixed("h264_nvenc"));

        var dxgiZeroCopySettings = new AppSettings
        {
            CaptureSource = CaptureSourceMode.AutoGameMonitorDxgi,
            Fps = 60,
            Resolution = VideoResolutionPreset.P1080
        };
        var dxgiZeroCopy = UnifiedSegmentRecorder.BuildFfmpegArguments(
            dxgiZeroCopySettings, "h264_nvenc", 0, 1920, 1080, null,
            useZeroCopyGpu: true, useGdigrabFallback: false,
            null, null, _tempDir);
        Assert.DoesNotContain("-filter_threads 2 -threads 2", dxgiZeroCopy);
    }

    [Fact]
    public void DetectFromSnapshotsResolvesWindowHandleLazilyForMatchedProcessOnly()
    {
        var settings = new AppSettings
        {
            GameProfiles =
            [
                new GameProfile
                {
                    GameId = "lol",
                    DisplayName = "英雄聯盟",
                    ProcessNames = ["League of Legends"],
                    RecordingMode = RecordingMode.ReplayBufferAndHighlights,
                    IsBuiltIn = true,
                    ModeConfirmed = true
                }
            ]
        };

        var snapshots = new List<GameDetectionManager.ProcessSnapshot>
        {
            new(100, "explorer", IntPtr.Zero),
            new(200, "chrome", IntPtr.Zero),
            new(300, "Discord", IntPtr.Zero),
            new(400, "League of Legends", IntPtr.Zero, @"C:\Riot Games\League of Legends\Game\League of Legends.exe")
        };

        var resolvedPids = new List<int>();
        var pendingPid = 0;
        var pendingHits = 0;

        var detected = GameDetectionManager.DetectFromSnapshots(
            settings,
            snapshots,
            sticky: null,
            fgHwnd: IntPtr.Zero,
            fgFullscreenPid: null,
            ref pendingPid,
            ref pendingHits,
            resolveExecutablePath: null,
            resolveWindowHandle: pid =>
            {
                resolvedPids.Add(pid);
                return new IntPtr(0xBEEF);
            });

        Assert.NotNull(detected);
        Assert.Equal("lol", detected!.Profile.GameId);
        Assert.Equal(new IntPtr(0xBEEF), detected.MainWindowHandle);
        Assert.Equal([400], resolvedPids);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
