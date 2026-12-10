using System.Diagnostics;
using System.Text.Json;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;
using Xunit.Abstractions;

namespace OwlRec.Core.Tests;

public sealed class DiscordLibraryExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"owlrec-discord-tests-{Guid.NewGuid():N}");

    private readonly ITestOutputHelper _output;

    public DiscordLibraryExportTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public async Task BothLibraryPresetsExportSingleAndMultiSourceClipsWithTheirRequestedFilename()
    {
        var paths = new AppPaths(_dir);
        var ff = new FfmpegProvisioner(paths).Resolve();
        Assert.True(ff.IsReady);
        var store = new SettingsStore(paths);
        var settings = store.Load();
        settings.OutputDirectory = _dir;
        settings.OutputDirectoryIsCustom = true;
        settings.CustomFfmpegPath = ff.FfmpegPath;
        settings.EncoderPreference = EncoderPreference.Nvenc;
        settings.VideoCodec = VideoCodec.H265;
        settings.Resolution = VideoResolutionPreset.P720;
        store.Save(settings);
        await using var host = new OwlRecOrchestrator(paths);
        await host.ReprobeEncodersAsync();
        var db = new SqliteClipRepository(paths.DatabasePath);
        var start = DateTimeOffset.UtcNow;
        var first = new ClipRecord {
            FilePath = Path.Combine(_dir, "dual audio odd size.mp4"), GameId = "lol", GameName = "League",
            Title = "團戰", DurationSeconds = 2, Metadata = new() { GameSessionId = "session", RecordedAtUtc = start }
        };
        var second = new ClipRecord {
            FilePath = Path.Combine(_dir, "silent.mp4"), GameId = "lol", GameName = "League",
            Title = "第二段", DurationSeconds = 2, Metadata = new() { GameSessionId = "session", RecordedAtUtc = start.AddSeconds(2) }
        };
        // Odd-sized YUV444 sources previously reached the share encoder without a YUV420-safe scale.
        await Tool(ff.FfmpegPath, "-v", "error", "-f", "lavfi", "-i", "testsrc=s=321x181:r=30:d=2",
            "-f", "lavfi", "-i", "sine=f=440:d=2", "-f", "lavfi", "-i", "sine=f=880:d=2",
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-pix_fmt", "yuv444p",
            "-c:a", "aac", first.FilePath);
        await Tool(ff.FfmpegPath, "-v", "error", "-i", first.FilePath, "-map", "0:v", "-c", "copy", second.FilePath);
        await db.InsertClipAsync(first);
        await db.InsertClipAsync(second);
        foreach (var (mb, multi) in new[] { (10, false), (25, false), (10, true), (25, true) })
        {
            List<VideoRange> cuts = multi
                ? [new(.2, 1.2, 0, 1, SourceClipId: first.Id), new(.3, 1.3, 2, 3, SourceClipId: second.Id)]
                : [new(.1, .9), new(1, 1.7)];
            var clip = await host.ExportSelectionAsync(first.Id, cuts, mb, false, null);
            Assert.EndsWith($"({mb}mb).mp4", Path.GetFileName(clip.FilePath));
            Assert.InRange(clip.FileSizeBytes, 1, mb * 1_000_000L);
            Assert.Equal(clip.FileSizeBytes, new FileInfo(clip.FilePath).Length);
            Assert.InRange(clip.DurationSeconds, multi ? 1.9 : 1.4, multi ? 2.2 : 1.7);
            Assert.Equal(clip.FilePath, (await db.GetClipByIdAsync(clip.Id))!.FilePath);
            Assert.Equal(1, clip.Metadata!.AudioTrackCount);
            Assert.Equal("libx264", clip.Metadata.EncoderUsed);
            using var info = JsonDocument.Parse(await Tool(ff.FfprobePath, "-v", "error",
                "-show_entries", "stream=codec_name,pix_fmt", "-of", "json", clip.FilePath));
            var streams = info.RootElement.GetProperty("streams");
            Assert.Equal("h264", streams[0].GetProperty("codec_name").GetString());
            Assert.Equal("yuv420p", streams[0].GetProperty("pix_fmt").GetString());
            Assert.Equal("aac", streams[1].GetProperty("codec_name").GetString());
        }
    }

    [Fact]
    public async Task LargeLibraryClipActuallyShrinksWithBothDiscordPresets()
    {
        var paths = new AppPaths(_dir);
        var ff = new FfmpegProvisioner(paths).Resolve();
        Assert.True(ff.IsReady);
        var store = new SettingsStore(paths);
        var settings = store.Load();
        settings.OutputDirectory = _dir;
        settings.OutputDirectoryIsCustom = true;
        settings.CustomFfmpegPath = ff.FfmpegPath;
        settings.VideoCodec = VideoCodec.H265;
        store.Save(settings);
        var source = new ClipRecord
        {
            FilePath = Path.Combine(_dir, "large full clip.mp4"),
            GameId = "lol",
            GameName = "League",
            Title = "Large source",
            DurationSeconds = 10
        };
        await Tool(ff.FfmpegPath, "-v", "error", "-f", "lavfi", "-i",
            "testsrc2=s=640x360:r=30:d=10,noise=alls=60:allf=t+u",
            "-f", "lavfi", "-i", "sine=f=440:d=10",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "0", "-threads", "2",
            "-c:a", "aac", source.FilePath);
        source.FileSizeBytes = new FileInfo(source.FilePath).Length;
        Assert.True(source.FileSizeBytes > 25_000_000, $"Fixture too small: {source.FileSizeBytes}");
        var db = new SqliteClipRepository(paths.DatabasePath);
        await db.InsertClipAsync(source);
        await using var host = new OwlRecOrchestrator(paths);
        await host.ReprobeEncodersAsync();

        foreach (var mb in new[] { 10, 25 })
        {
            var clip = await host.ExportSelectionAsync(source.Id, [new(0, 10)], mb, false, null);
            var actualBytes = new FileInfo(clip.FilePath).Length;
            Assert.InRange(actualBytes, 1, mb * 1_000_000L);
            Assert.True(actualBytes < source.FileSizeBytes);
            Assert.InRange(clip.DurationSeconds, 9.9, 10.1);
            Assert.EndsWith($"({mb}mb).mp4", clip.FilePath);
            Assert.Equal(source.FileSizeBytes, new FileInfo(source.FilePath).Length);
            _output.WriteLine($"{mb} MB preset: {source.FileSizeBytes} -> {actualBytes} bytes; duration {clip.DurationSeconds:F3}s");
        }
    }

    [Fact]
    public async Task OversizeReencodesAtLowerBudgetAndNeverPublishesInvalidPartialOutput()
    {
        var path = Path.Combine(_dir, "final.mp4");
        var budgets = new List<long>();
        await File.WriteAllTextAsync(path, "existing");
        await DiscordExport.EncodeAsync(path, 10, (stage, budget) =>
        {
            Assert.Equal("existing", File.ReadAllText(path));
            budgets.Add(budget!.Value);
            using var file = File.Create(stage);
            file.SetLength(budgets.Count == 1 ? 10_000_001 : 9_999_999);
            return Task.CompletedTask;
        }, default);
        Assert.Equal(2, budgets.Count);
        Assert.True(budgets[1] < budgets[0]);
        Assert.Equal(9_999_999, new FileInfo(path).Length);

        async Task Failing(string stage, long? budget) {
            await File.WriteAllBytesAsync(stage, [1]);
            throw new InvalidOperationException("encode failed");
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => DiscordExport.EncodeAsync(path, 10, Failing, default));
        Assert.Equal(9_999_999, new FileInfo(path).Length);
        Assert.Empty(Directory.GetFiles(_dir, ".owlrec-share*"));
    }

    private static async Task<string> Tool(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync());
        Assert.True(process.ExitCode == 0, await stderr);
        return await stdout;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
