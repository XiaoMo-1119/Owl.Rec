using System.IO.Compression;
using System.Security.Cryptography;
using OwlRec.Core.Capture;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class FfmpegProvisionerTests : IDisposable
{
    private const string Stable = "9.1-essentials_build-www.gyan.dev";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "owl_ffmpeg_check_" + Guid.NewGuid().ToString("N"));
    private string Tools => Path.Combine(_root, "tools", "ffmpeg");
    private string Exe => Path.Combine(Tools, "ffmpeg.exe");
    private string Probe => Path.Combine(Tools, "ffprobe.exe");
    private int _downloads;

    [Theory]
    [InlineData(Stable, Stable, "current")]
    [InlineData("9.1.0", "9.2.1", "current")]
    [InlineData("10.0", "10.0", "current")]
    [InlineData("N-127000-git-custom", "N-127000-git-custom", "versionUnknown")]
    [InlineData("N-127000-git-custom", "8.0", "versionUnknown")]
    public async Task WorkingCurrentOrUnorderedPairNeverUsesNetwork(string exe, string probe, string outcome)
    {
        WriteLocal(exe, probe);
        var provisioner = Create(Archive());
        var result = await provisioner.CheckAsync();
        Assert.Equal(outcome, result.Outcome);
        Assert.True(result.Location.IsReady);
        Assert.Equal(Exe, result.Location.FfmpegPath);
        Assert.Equal(Probe, result.Location.FfprobePath);
        Assert.Equal(0, _downloads);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(Stable, null)]
    [InlineData("8.1", "8.1")]
    [InlineData(Stable, "8.1")]
    [InlineData("broken", Stable)]
    public async Task MissingOlderOrBrokenPairInstallsOneVerifiedGeneration(string? exe, string? probe)
    {
        WriteLocal(exe, probe);
        var provisioner = Create(Archive());
        var result = await provisioner.CheckAsync();

        Assert.Equal("updated", result.Outcome);
        Assert.Equal(1, _downloads);
        Assert.Equal(Stable, result.FfmpegVersion);
        Assert.Equal(Stable, result.FfprobeVersion);
        Assert.Equal(Path.GetDirectoryName(result.Location.FfmpegPath), Path.GetDirectoryName(result.Location.FfprobePath));
        Assert.StartsWith(Tools + Path.DirectorySeparatorChar, result.Location.FfmpegPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(result.Location, provisioner.Resolve());
        Assert.Equal(exe, File.Exists(Exe) ? File.ReadAllText(Exe) : null);
        Assert.Equal(probe, File.Exists(Probe) ? File.ReadAllText(Probe) : null);
        Assert.Equal("current", (await provisioner.CheckAsync()).Outcome);
        Assert.Equal(1, _downloads);
    }

    [Fact]
    public async Task CustomPathIsNeverReplacedRegardlessOfVersionOrMissingProbe()
    {
        WriteLocal(Stable, Stable);
        var other = Path.Combine(_root, "custom");
        Directory.CreateDirectory(other);
        var customExe = Path.Combine(other, "custom.exe");
        File.WriteAllText(customExe, "8.1");
        var customProbe = Path.Combine(other, "ffprobe.exe");
        var provisioner = Create(Archive());

        var missingProbe = await provisioner.CheckAsync(customExe);
        Assert.Equal("customUnavailable", missingProbe.Outcome);
        Assert.False(missingProbe.Location.IsReady);
        File.WriteAllText(customProbe, "8.1");
        var found = await provisioner.CheckAsync(customExe);
        Assert.Equal("customKept", found.Outcome);
        Assert.True(found.Location.IsReady);
        Assert.Equal(customExe, found.Location.FfmpegPath);
        Assert.Equal("8.1", File.ReadAllText(customExe));
        Assert.Equal("8.1", File.ReadAllText(customProbe));
        Assert.Equal(0, _downloads);
    }

    [Theory]
    [InlineData("badHash")]
    [InlineData("partial")]
    [InlineData("brokenProbe")]
    [InlineData("unexpectedVersion")]
    [InlineData("networkFailure")]
    public async Task FailedCheckAndRepairLeaveBothWorkingFilesUnchanged(string mode)
    {
        WriteLocal("8.1", "8.1");
        var archive = Archive(probe: mode == "brokenProbe" ? "broken" : mode == "unexpectedVersion" ? "9.2" : Stable,
            includeProbe: mode != "partial");
        var provisioner = Create(archive, invalidHash: mode == "badHash",
            beforeTransfer: mode == "networkFailure" ? _ => throw new HttpRequestException("offline") : null);
        await Assert.ThrowsAnyAsync<Exception>(() => provisioner.CheckAsync());

        Assert.Equal("8.1", File.ReadAllText(Exe));
        Assert.Equal("8.1", File.ReadAllText(Probe));
        Assert.Equal(Exe, provisioner.Resolve().FfmpegPath);
        Assert.Equal(Probe, provisioner.Resolve().FfprobePath);
        Assert.False(File.Exists(Path.Combine(Tools, ".owlrec-ffmpeg-active")));
    }

    [Fact]
    public async Task CancellationDuringDownloadPreservesPriorGeneration()
    {
        WriteLocal("8.1", "8.1");
        using var cts = new CancellationTokenSource();
        var provisioner = Create(Archive(), beforeTransfer: ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provisioner.CheckAsync(ct: cts.Token));
        Assert.Equal("8.1", File.ReadAllText(Exe));
        Assert.Equal("8.1", File.ReadAllText(Probe));
        Assert.Equal(Exe, provisioner.Resolve().FfmpegPath);
    }

    [Fact]
    public async Task ParallelClicksAcrossInstancesTriggerOnlyOneDownload()
    {
        WriteLocal("8.1", "8.1");
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bytes = Archive();
        var first = Create(bytes, beforeTransfer: ct => { requested.TrySetResult(); return wait.Task.WaitAsync(ct); });
        var second = Create(bytes);
        var pending = first.CheckAsync();
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var parallel = second.CheckAsync();
        wait.TrySetResult();

        var results = await Task.WhenAll(pending, parallel);
        Assert.Equal(["updated", "current"], results.Select(x => x.Outcome));
        Assert.Equal(results[0].Location, results[1].Location);
        Assert.Equal(1, _downloads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransientProbeFailureIsNotTreatedAsCorruption(bool accessDenied)
    {
        WriteLocal(Stable, Stable);
        var provisioner = new FfmpegProvisioner(new AppPaths(ffmpegDirOverride: Tools),
            (_, tool, _) => tool == "ffprobe" ? Task.FromResult<string?>(Stable) :
                Task.FromException<string?>(accessDenied ? new UnauthorizedAccessException() : new TimeoutException()),
            (_, _, _) => throw new Xunit.Sdk.XunitException("Do not download on an inconclusive local check."),
            "");
        Assert.Equal("probeUnverified", (await provisioner.CheckAsync()).Outcome);
        Assert.Equal(Stable, File.ReadAllText(Exe));
        Assert.Equal(Stable, File.ReadAllText(Probe));
    }

    [Fact]
    public async Task LocalCorruptBinaryFailsCapabilityProbeWithoutLaunchingOtherTools()
    {
        Directory.CreateDirectory(Tools);
        File.WriteAllText(Exe, "plain text, not a Windows executable");
        Assert.Null(await FfmpegProvisioner.ProbeExecutableAsync(Exe, "ffmpeg", default));
    }

    private FfmpegProvisioner Create(byte[] archive, bool invalidHash = false, Func<CancellationToken, Task>? beforeTransfer = null) =>
        new(new AppPaths(Path.Combine(_root, "state"), Tools), async (path, _, ct) =>
        {
            var banner = await File.ReadAllTextAsync(path, ct);
            return banner == "broken" ? null : banner;
        }, async (dest, _, ct) =>
        {
            Interlocked.Increment(ref _downloads);
            if (beforeTransfer is not null) await beforeTransfer(ct);
            await File.WriteAllBytesAsync(dest, archive, ct);
        }, invalidHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(archive)));

    private void WriteLocal(string? ffmpeg, string? ffprobe)
    {
        Directory.CreateDirectory(Tools);
        if (ffmpeg is not null) File.WriteAllText(Exe, ffmpeg);
        if (ffprobe is not null) File.WriteAllText(Probe, ffprobe);
    }

    private static byte[] Archive(string probe = Stable, bool includeProbe = true)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("bin/ffmpeg.exe", Stable);
            if (includeProbe) Add("bin/ffprobe.exe", probe);
            Add("LICENSE", "license");
            void Add(string name, string value)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(value);
            }
        }
        return memory.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
