using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;
using Xunit.Abstractions;

namespace OwlRec.Core.Tests;

public class WgcAvClockTests(ITestOutputHelper log)
{
    [Fact]
    public void UnchangedWindowSendsHeartbeatButNewFramesGoThroughImmediately()
    {
        var sent = new List<long>();
        for (var i = 0; i < 60; i++)
        {
            var ms = i * 1000 / 60;
            if (WgcVideoPipe.ShouldSend(ms, sent.Count == 0 ? -1 : sent[^1], false))
                sent.Add(ms);
        }
        Assert.Equal(15, sent.Count);
        Assert.Equal(0, sent[0]);
        Assert.False(WgcVideoPipe.ShouldSend(100, 100, true));
        Assert.True(WgcVideoPipe.ShouldSend(101, 100, true));
    }

    [Fact]
    public async Task TimestampedFramesPreserveTopDownBgraPixelsAcrossLongSessions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var dir = Directory.CreateTempSubdirectory("owlrec-bgra-").FullName;
        try
        {
            var ffmpeg = new FfmpegProvisioner(new AppPaths(dir)).Resolve().FfmpegPath;
            var input = Path.Combine(dir, "frames.mkv");
            var frame = WgcVideoPipe.CreateFrame(320, 180);
            var pixels = new byte[320 * 180 * 4];
            new Random(21).NextBytes(pixels);
            pixels.CopyTo(frame, WgcVideoPipe.PrefixSize);
            using (var file = File.Create(input))
            {
                file.Write(WgcVideoPipe.Header(320, 180, 60));
                WgcVideoPipe.Stamp(frame, 16 * 3600 * 1000);
                file.Write(frame);
                WgcVideoPipe.Stamp(frame, 16 * 3600 * 1000 + 17);
                file.Write(frame);
            }
            var bgra = await PipeOutput(ffmpeg,
                $"-nostdin -v error -f matroska -probesize 32 -analyzeduration 0 -i \"{input}\" -pix_fmt bgra -fps_mode passthrough -f rawvideo -", token);
            Assert.Equal(2 * pixels.Length, bgra.Length);
            Assert.True(bgra.AsSpan(0, pixels.Length).SequenceEqual(pixels));
            Assert.True(bgra.AsSpan(pixels.Length).SequenceEqual(pixels));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(199, 0, 0)]
    [InlineData(240, 0, 0)]
    [InlineData(260, 0, 1)]
    [InlineData(1000, 45, 0)]
    [InlineData(1650, 50, 20)]
    [InlineData(86400000, 0, 4319988)]
    public void StallsPadOnlySamplesOlderThanTheRetainedSourceBuffer(long elapsedMs, long written, long missing)
        => Assert.Equal(missing, WasapiAudioPipeMixer.MissingPcmFrames(elapsedMs, written));

    [Fact]
    public async Task BlockedPipeUsesOneBoundedWriteAtATimeAndCancelsEvenWhilePadding()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sink = new PausedPcmSink();
        var clock = Stopwatch.StartNew();
        var run = WasapiAudioPipeMixer.PumpPcmAsync(sink, () => clock.ElapsedMilliseconds, b => Array.Fill(b, (byte)7), stop.Token);
        await sink.FirstStarted.Task.WaitAsync(stop.Token);
        // A blocked pipe must not enqueue audio writes on a separate worker, allocate the
        // entire missing interval at once, or get stuck writing padding during shutdown.
        await Task.Delay(750, stop.Token);
        Assert.Equal(1, sink.WriteCalls);
        sink.ReleaseFirst.SetResult();
        var padding = await sink.PaddingStarted.Task.WaitAsync(stop.Token);
        Assert.Equal(3840 * 16, padding.Length);
        Assert.DoesNotContain(padding, value => value != 0);
        Assert.Equal(2, sink.WriteCalls);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    private sealed class PausedPcmSink : MemoryStream
    {
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<byte[]> PaddingStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WriteCalls;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref WriteCalls) == 1)
            {
                FirstStarted.SetResult();
                await ReleaseFirst.Task.WaitAsync(ct);
            }
            else
            {
                PaddingStarted.SetResult(bytes.ToArray());
                await Task.Delay(Timeout.Infinite, ct);
            }
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1640)]
    public async Task WgcVideoAndAudioRecoverFromAudioBackpressure(bool recurringStalls, int clockStepMs)
    {
        // Our own two pipe sources. Nothing reads a live game, desktop, microphone or speaker.
        var dir = Directory.CreateTempSubdirectory("owlrec-clock-test-").FullName;
        try
        {
            var binaries = new FfmpegProvisioner(new AppPaths(dir)).Resolve();
            Assert.True(binaries.IsReady);
            var tag = Guid.NewGuid().ToString("N");
            const int width = 160, height = 96, recordingMs = 6400;
            var vname = "owlrec_clock_v" + tag;
            var aname = "owlrec_clock_a" + tag;
            using var video = new NamedPipeServerStream(vname, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, width * height * 8);
            using var audio = new NamedPipeServerStream(aname, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var token = timeout.Token;
            var videoEpoch = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var settings = new AppSettings { CaptureSource = CaptureSourceMode.GameWindowWgc, Fps = 60, VideoBitrateKbps = 500 };
            // Use the same WGC input/encoder argument builder, real PCM producer and clip exporter as a saved game.
            // Also exercise the HEVC NVENC path on hosts with it; CI without a GPU still checks the clock.
            var encoder = "libx264";
            if ((recurringStalls || clockStepMs > 0) && (await new EncoderProber().ProbeAvailableEncodersAsync(binaries.FfmpegPath, token)).Contains("hevc_nvenc"))
                encoder = "hevc_nvenc";
            var args = UnifiedSegmentRecorder.BuildFfmpegArguments(settings, encoder, 0, width, height,
                new(width, height, 60, @"\\.\pipe\" + vname), false, false, @"\\.\pipe\" + aname, null, dir);
            using var ffmpeg = Process.Start(new ProcessStartInfo(binaries.FfmpegPath, args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
            var ffmpegError = ffmpeg.StandardError.ReadToEndAsync(token);
            try
            {
                await Task.WhenAll(FeedVideo(), FeedAudio());
                await ffmpeg.WaitForExitAsync(token);
                Assert.True(ffmpeg.ExitCode == 0, await ffmpegError);
            }
            finally
            {
                if (!ffmpeg.HasExited) { ffmpeg.Kill(entireProcessTree: true); await ffmpeg.WaitForExitAsync(); }
            }

            var output = Path.Combine(dir, "final.mp4");
            var exporter = new ClipExporter(binaries.FfmpegPath, binaries.FfprobePath);
            await exporter.ConcatSegmentsToMp4Async(Directory.GetFiles(dir, "seg_*.ts").Order().ToArray(), output, token, EncoderProber.IsHevcEncoder(encoder));
            // Control reproduces recurring duplicate/slideshow frames here with the old skip-on-stall PCM clock.
            var gray = await PipeOutput(binaries.FfmpegPath, $"-nostdin -v error -ss 4 -i \"{output}\" -t 2 -map 0:v:0 -vf crop=2:2:0:0,format=gray -fps_mode passthrough -f rawvideo -", token);
            var shades = gray.Where((_, i) => i % 4 == 0).ToArray();
            Assert.InRange(shades.Length, 118, 122);
            var changes = shades.Zip(shades.Skip(1), (a,b) => Math.Abs((int)a-b)).Count(d => d > 8);
            log.WriteLine($"{encoder}, repeated={recurringStalls}, wall step={clockStepMs}ms: {changes}/{shades.Length - 1} distinct neighboring frames during the final sample.");
            Assert.True(changes > 84, $"Only {changes}/{shades.Length - 1} visibly different frames after the audio pause.");
            foreach (var stream in new[] { "v:0", "a:0" })
            {
                var durations = await PipeOutput(binaries.FfprobePath,
                    $"-v error -select_streams {stream} -show_entries stream=duration -of csv=p=0 \"{output}\"", token);
                var duration = double.Parse(System.Text.Encoding.ASCII.GetString(durations).Trim(), CultureInfo.InvariantCulture);
                Assert.InRange(duration, recordingMs / 1000d - .35, recordingMs / 1000d + .35);
            }
            var pcm = await PipeOutput(binaries.FfmpegPath, $"-nostdin -v error -ss 4 -i \"{output}\" -t 1 -map 0:a:0 -ac 1 -ar 8000 -f s16le -", token);
            Assert.True(pcm.Length > 15000);
            Assert.True(Enumerable.Range(0, pcm.Length / 2).Count(i => Math.Abs((int)BitConverter.ToInt16(pcm, i * 2)) > 600) > 4000,
                "Restoring the video cadence must not starve or mute the audio track.");

            // Simulate a Windows time step without changing system time. Let FFmpeg's
            // wall clock advance while the two producers' shared media clock is frozen.
            long MediaMs(long start)
            {
                var elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                return elapsed - Math.Clamp(elapsed - 1200, 0, clockStepMs);
            }

            async Task FeedVideo()
            {
                await video.WaitForConnectionAsync(token);
                await video.WriteAsync(WgcVideoPipe.Header(width, height, 60), token);
                var start = Stopwatch.GetTimestamp();
                videoEpoch.SetResult(start);
                var frame = WgcVideoPipe.CreateFrame(width, height);
                long last = -1;
                try
                {
                    while (MediaMs(start) < recordingMs)
                    {
                        var pts = MediaMs(start);
                        var i = pts * 60 / 1000;
                        if (i == last) { await Task.Delay(1, token); continue; }
                        last = i;
                        // A frame has an identity even when the timestamps are constant frame rate.
                        frame.AsSpan(WgcVideoPipe.PrefixSize).Fill((byte)(24 + (i * 53) % 200));
                        WgcVideoPipe.Stamp(frame, pts);
                        await video.WriteAsync(frame.AsMemory(), token);
                    }
                }
                finally { video.Dispose(); }
            }

            async Task FeedAudio()
            {
                await audio.WaitForConnectionAsync(token);
                var videoStart = await videoEpoch.Task.WaitAsync(token);
                long Clock() => MediaMs(videoStart);
                if (recurringStalls) await Task.Delay(400, token); // late audio open/probe
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                stop.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, recordingMs + clockStepMs - Clock())));
                var tone = new byte[3840]; // 20 ms, stereo signed 16-bit, 1 kHz square wave
                for (var i = 0; i < tone.Length / 2; i++)
                {
                    short sample = (short)((i / 2 / 24 % 2 == 0) ? 3500 : -3500);
                    tone[i * 2] = (byte)sample;
                    tone[i * 2 + 1] = (byte)(sample >> 8);
                }
                var reads = 0;
                try
                {
                    await WasapiAudioPipeMixer.PumpPcmAsync(audio, Clock, frame =>
                    {
                        reads++;
                        if (recurringStalls)
                        {
                            // Up to two seconds of repeated 130 ms interruptions. The 240 ms
                            // source buffer covers each gap; reading it must not discard time.
                            if (reads is >= 76 and < 175 && reads % 8 == 0) Thread.Sleep(130);
                        }
                        else if (clockStepMs == 0 && reads == 76) Thread.Sleep(650);
                        tone.CopyTo(frame, 0);
                    }, stop.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { }
                finally { audio.Dispose(); }
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static async Task<byte[]> PipeOutput(string exe, string args, CancellationToken token)
    {
        using var proc = Process.Start(new ProcessStartInfo(exe, args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        using var bytes = new MemoryStream();
        var error = proc.StandardError.ReadToEndAsync(token);
        await proc.StandardOutput.BaseStream.CopyToAsync(bytes, token);
        await proc.WaitForExitAsync(token);
        Assert.True(proc.ExitCode == 0, await error);
        return bytes.ToArray();
    }
}
