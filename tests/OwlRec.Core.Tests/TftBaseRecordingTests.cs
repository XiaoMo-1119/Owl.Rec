using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Capture;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftBaseRecordingTests
{
    [Fact]
    public void BaseCaptureStillMarksUpgradesWithoutOptionalOwnedUnitEvidence()
    {
        var parser = new TftEventParser();
        var at = DateTimeOffset.UtcNow;
        parser.ParseLiveClientJson("""
            {"gameData":{"gameMode":"TFT","gameTime":180},"activePlayer":{"riotId":"Fixture#TEST"},
             "allPlayers":[{"riotId":"Fixture#TEST"}]}
            """, at);
        var ev = Assert.IsType<DetectedGameEvent>(parser.ParseLogLine("Fixture#TEST upgraded Lux to 2-star", at.AddSeconds(1)));
        Assert.Equal(TimelineEventType.Multikill, ev.EventType);
        Assert.Contains("Lux", ev.Label);
        Assert.Null(ev.TftOwnedUpgrade);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FaultedOptionalSidecarCannotBlockCoreMatchEnd(bool useVerifiedStats)
    {
        var extras = new FaultingExtras();
        await using var capture = new TeamfightTacticsIntegration(extras);
        var ends = new List<MatchResultInfo>();
        capture.MatchEnded += ends.Add;
        var now = DateTimeOffset.UtcNow.AddMinutes(-3);
        capture.ProcessStandaloneLogLine("""
            RGIOPRms: Received RMS message ID '' for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '{"gameId":12345,"queueId":1100,"championSelectState":{"localPlayerCellId":0,"isSpectating":false,"cells":{"alliedTeam":[{"cellId":0,"puuid":"fixture-self"}]}}}'
            """, now);
        capture.ProcessStandaloneLogLine(TftStandaloneLobbyEvidence.EnteredMatch, now);
        Assert.Empty(capture.GetClickHints(now, 5, null, null));
        if (useVerifiedStats)
        {
            Assert.True(capture.ProcessStandaloneStatsSnapshot("""
                {"gameId":12345,"queueId":1100,"statsBlock":{"setCoreName":"TFTSet19","players":[
                    {"PUUID":"fixture-self","health":0,"ffaStanding":6},{"PUUID":"fixture-opponent","health":12,"ffaStanding":1}]}}
                """, now.AddMinutes(2)));
        }
        await capture.StopMonitoringAsync(); // Failed optional Stop must not suppress fallback terminal state either.
        var result = Assert.Single(ends);
        Assert.Null(result.Metadata?.TftFinalBoard);
        if (useVerifiedStats) Assert.Equal("Lose", result.Metadata?.Result);
        Assert.True(extras.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingHelperSavesAnActualHighlightFromTheOrdinaryCapturePath(bool verifiedQueue)
    {
        using var area = new StorageArea();
        var profile = new GameProfile { GameId = "tft", DisplayName = "TFT", RecordingMode = RecordingMode.ReplayBufferAndHighlights };
        var settings = new AppSettings { OutputDirectory = area.Paths.DataRoot, OutputDirectoryIsCustom = true, GameProfiles = [profile] };
        new SettingsStore(area.Paths).Save(settings);
        await using var host = new OwlRecOrchestrator(area.Paths);
        Assert.False(host.TftPluginFeaturesAvailable);
        Assert.IsType<GenericGameIntegration>(host.CreateTftRecordingIntegration(RecordingMode.ManualOnly));
        Assert.IsType<GenericGameIntegration>(host.CreateTftRecordingIntegration(RecordingMode.Disabled));
        var capture = Assert.IsType<TeamfightTacticsIntegration>(host.CreateTftRecordingIntegration(profile.RecordingMode));
        Assert.False(capture.HasCaptureExtras);

        var ffmpeg = new FfmpegProvisioner(area.Paths).Resolve();
        Assert.True(ffmpeg.IsReady);
        var scratch = Path.Combine(area.Paths.BufferRootDir, "synthetic-encoder");
        Directory.CreateDirectory(scratch);
        var segment = Path.Combine(scratch, "fixture.ts");
        using (var generate = Start(ffmpeg.FfmpegPath, "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
            "testsrc2=size=320x180:rate=15:duration=8", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "30", "-f", "mpegts", segment))
        {
            await generate.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, generate.ExitCode);
        }

        // Use only a fixture-created encoder and finalized synthetic buffer. No
        // desktop device, foreground window, actual process/log, or optional data.
        using var encoder = Start(ffmpeg.FfmpegPath, "-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i",
            "anullsrc=r=44100:cl=mono", "-t", "25", "-f", "null", "-");
        var recorder = Get<UnifiedSegmentRecorder>(host, "_recorder");
        var gate = Get<SemaphoreSlim>(host, "_opGate");
        Set(host, "_currentGame", new ActiveGameProcess(profile, 1234, TftStandaloneLobbyEvidence.ProcessName, IntPtr.Zero));
        Set(host, "_activeIntegration", capture);
        Set(host, "_tftIntegration", capture);
        Set(host, "_ffmpegLocation", ffmpeg);
        Set(recorder, "_ffmpegPath", ffmpeg.FfmpegPath);
        Set(recorder, "_ffprobePath", ffmpeg.FfprobePath);
        Set(recorder, "_ffmpegProcess", encoder);
        Set(recorder, "_currentGameId", "tft");
        Set(recorder, "_sessionBufferDir", scratch);
        recorder.UpdateLiveSettings(settings);
        var roll = Get<EventCoalescer>(host, "_coalescer");
        roll.PreRollSeconds = 3;
        roll.PostRollSeconds = 3;

        var at = DateTimeOffset.UtcNow.AddSeconds(-12);
        var ring = Get<RingBufferManager>(recorder, "_ringBuffer");
        ring.RegisterActiveSegment(1, segment, at.AddSeconds(-3));
        ring.FinalizeAll(at.AddSeconds(5));
        typeof(OwlRecOrchestrator).GetMethod("AttachIntegration", Flags)!.Invoke(host, [capture]);
        var created = new List<ClipRecord>();
        host.ClipCreated += created.Add;

        try
        {
            if (verifiedQueue)
                capture.ProcessStandaloneLogLine("""
                    for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '{"gameId":12345,"queueId":1100,"championSelectState":{"localPlayerCellId":0,"isSpectating":false,"cells":{"alliedTeam":[{"cellId":0,"puuid":"fixture-self"}]}}}'
                    """, at.AddMinutes(-2));
            capture.ProcessStandaloneLogLine(TftStandaloneLobbyEvidence.EnteredMatch, at.AddMinutes(-2));
            capture.ProcessHudObservation(TftEventParser.RegionStage, "2-1", at);
            capture.ProcessHudObservation(TftEventParser.RegionStage, "2-1", at.AddSeconds(1));
            if (verifiedQueue)
            {
                var toasts = 0;
                host.ToastRequested += _ => Interlocked.Increment(ref toasts);
                var scan = new[] { (TftEventParser.RegionStage, "2-1", false),
                    (TftEventParser.RegionCenterBanner, "YOU WON THE ROUND", false) };
                capture.ProcessHudScan(scan, at.AddSeconds(3.1));
                capture.ProcessHudScan(scan, at.AddSeconds(3.5));
                var unlock = at.AddSeconds(2);
                capture.ProcessStandaloneLogLine($"[{unlock.UtcDateTime:yyyy.MM.dd-HH.mm.ss:fff}][37]TFT: [Client] TFTAudioEventSubsystem: Event[A_VO_Alune19_Unlock_Cue] Plays on Actor[None] with Interrupt Channel [AC_VO_Unlock19]", unlock.AddMilliseconds(25));
                await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                gate.Release();
                Assert.Empty(created); // Evidence did not open its own highlight.
                Assert.Equal(0, toasts);

                // A marker outside the recorded window must not clamp to the
                // end of the stitched chapter merely because it is in memory.
                recorder.RecordTimelineEvent(TimelineEventType.TftRoundNonWin, "Stage 2-2", at.AddSeconds(9), 129);
                recorder.RecordTimelineEvent(TimelineEventType.TftUnlockCue, "DA_Jinx19", at.AddSeconds(9), 129);
                Assert.True(capture.ProcessStandaloneStatsSnapshot("""
                    {"gameId":12345,"queueId":1100,"statsBlock":{"players":[{"PUUID":"fixture-self","health":0,"ffaStanding":6}]}}
                    """, at.AddSeconds(4)));
            }
            else capture.ProcessStandaloneLogLine(
                "TFT: [Standalone] TFTLobbySubsystem_12: Entering LobbyState[ETFTLobbyState::EndOfGameSummary]", at.AddSeconds(2));
            await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            gate.Release();

            var clip = Assert.Single(created);
            Assert.True(File.Exists(clip.FilePath));
            Assert.Equal(ClipType.AutoHighlight, clip.ClipType);
            var stored = Assert.IsType<ClipRecord>(await host.Repository.GetClipByIdAsync(clip.Id));
            Assert.Contains(stored.Events, ev => ev.EventType == TimelineEventType.Objective && ev.Label.Contains("2-1"));
            Assert.Contains(stored.Events, ev => ev.EventType == TimelineEventType.MissionEnd);
            if (verifiedQueue)
            {
                var outcome = Assert.Single(stored.Events, ev => TftRoundOutcomeTracker.IsMarker(ev.EventType));
                Assert.Equal(TimelineEventType.TftRoundWin, outcome.EventType);
                Assert.Equal("Stage 2-1", outcome.Label);
                Assert.Equal(123.5, outcome.GameTimeSeconds!.Value, precision: 2);
                Assert.InRange(outcome.OffsetSeconds, 0, stored.DurationSeconds);
                var unlock = Assert.Single(stored.Events, ev => ev.EventType == TimelineEventType.TftUnlockCue);
                Assert.Equal("DA_Alune19", unlock.Label);
                Assert.Equal(122, unlock.GameTimeSeconds!.Value, precision: 2);
                Assert.InRange(unlock.OffsetSeconds, 0, stored.DurationSeconds);
            }
            else Assert.DoesNotContain(stored.Events, ev => TftRoundOutcomeTracker.IsMarker(ev.EventType));
            Assert.Null(stored.Metadata?.TftFinalBoard);
            Assert.Null(stored.Metadata?.TftShopActionHints);
            Assert.Equal(verifiedQueue ? "ranked" : null, stored.Metadata?.TftQueueMode);
            Assert.Null(await host.Repository.GetTftLocalMatchLinkAsync(clip.Id));
            Assert.NotNull(recorder.GameMatchClock?.DurationSeconds);
            Assert.Equal(RecorderState.Buffering, host.GetStatusSnapshot().State);
        }
        finally
        {
            await host.StopRecorderAsync();
        }
    }

    private static Process Start(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var argument in args) info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Flags)!.SetValue(owner, value);
    private static T Get<T>(object owner, string name) => (T)owner.GetType().GetField(name, Flags)!.GetValue(owner)!;

    private sealed class FaultingExtras : ITftCaptureExtras
    {
        public bool Disposed { get; private set; }
        public void Start(int processId, Func<DateTimeOffset, double?> gameClock, CancellationToken ct,
            Func<(string RerollKey, string BuyXpKey)>? hotkeys) => throw new InvalidOperationException("Optional start failed");
        public Task StopAsync() => throw new InvalidOperationException("Optional stop failed");
        public void Reset() => throw new InvalidOperationException("Optional reset failed");
        public IReadOnlyList<TftAugmentClickHint> GetClickHints(DateTimeOffset start, double duration,
            double? chapterOffset, IReadOnlyList<TimelineEvent>? clipEvents) => throw new InvalidOperationException();
        public IReadOnlyList<TftShopActionHint> GetShopActions(DateTimeOffset start, double duration, double? chapterOffset) =>
            throw new InvalidOperationException();
        public TftFinalBoard? ReadFinalBoard(JsonElement player, string? setCoreName) => throw new InvalidOperationException();
        public int? ReadSetNumber(string? setCoreName) => throw new InvalidOperationException();
        public void WriteOwnedUpgrade(DetectedGameEvent ev, string name, int stars, string source) => throw new InvalidOperationException();
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StorageArea : IDisposable
    {
        internal AppPaths Paths { get; }
        internal StorageArea()
        {
            var root = Path.Combine(Path.GetTempPath(), "owl-base-tft-capture-" + Guid.NewGuid().ToString("N"));
            Paths = new AppPaths(root, ffmpegDirOverride: null, tftPluginDirOverride: Path.Combine(root, "no-helper"));
        }
        public void Dispose()
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(pool);
            var root = Path.GetFullPath(Paths.DataRoot);
            if (root.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl-base-tft-capture-")), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(root) && !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(root, recursive: true);
        }
    }
}
