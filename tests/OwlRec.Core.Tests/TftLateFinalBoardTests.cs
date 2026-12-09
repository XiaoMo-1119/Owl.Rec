using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftLateFinalBoardTests
{
    private const long RiotId = 715031;
    private const int Queue = 1100;
    private const string Enter = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    private const string Leave = "TFT: [Standalone] TFTLobbySubsystem_123: Entering LobbyState[ETFTLobbyState::EndOfGameSummary]";
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(20700);
    private const string Units = """[{"championName":"DA_19_Jinx","starLevel":2,"itemNames":["TFT_Item_InfinityEdge"]},{"championName":"DA_19_Lux","starLevel":1}]""";

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ExactResultCanSupplyABoardAfterHudOrTheSummaryAlreadyEndedCapture(bool hudEnded, bool winner)
    {
        await using var integration = new TeamfightTacticsIntegration(new TftOptionalCaptureExtras());
        var ends = new List<MatchResultInfo>();
        var boards = new List<TftLateFinalBoard>();
        integration.MatchEnded += ends.Add;
        integration.StandaloneFinalBoardAvailable += (_, evidence) => boards.Add(evidence);
        Begin(integration, Start);
        var end = Start.AddMinutes(30);
        if (hudEnded) integration.ProcessHudObservation(TftEventParser.RegionCenterBanner, "YOU WERE ELIMINATED · 6TH PLACE", end);
        else integration.ProcessStandaloneLogLine(Stamp(end, Leave), end);
        Assert.Null(Assert.Single(ends).Metadata!.TftFinalBoard);

        if (hudEnded) integration.ProcessStandaloneLogLine(Stamp(end.AddMinutes(5), Leave), end.AddMinutes(5));
        var statsTime = hudEnded ? end.AddMinutes(6) : end.AddSeconds(7);
        var result = winner ? Snapshot(health: 30, rank: 1, otherHealth: -1) : Snapshot();
        integration.ProcessStandaloneStatsSnapshot(result, statsTime);
        integration.ProcessStandaloneStatsSnapshot(result, statsTime.AddSeconds(1));

        Assert.Single(ends);
        var board = Assert.Single(boards);
        Assert.Equal(Start, board.StartedAtUtc);
        Assert.Equal(end, board.EndedAtUtc);
        Assert.Equal(new TftLocalMatchLink(RiotId, Queue, null, 19), board.Link);
        Assert.Collection(board.Board.Units,
            unit =>
            {
                Assert.Equal("DA_19_Jinx", unit.ChampionId);
                Assert.Equal(2, unit.Stars);
                Assert.Equal(["TFT_Item_InfinityEdge"], unit.ItemIds);
            },
            unit => Assert.Equal("DA_19_Lux", unit.ChampionId));
    }

    [Theory]
    [InlineData("live")]
    [InlineData("first-not-final")]
    [InlineData("different-game")]
    [InlineData("different-queue")]
    [InlineData("different-player")]
    [InlineData("ambiguous-player")]
    [InlineData("empty-board")]
    [InlineData("duo")]
    [InlineData("older-write")]
    [InlineData("expired")]
    [InlineData("new-match")]
    [InlineData("spectated")]
    [InlineData("stale-entry")]
    [InlineData("no-helper")]
    [InlineData("removed-helper")]
    public async Task LateStatsCannotBeBorrowedGuessTheBoardOrReopenCapture(string scenario)
    {
        await using var integration = new TeamfightTacticsIntegration(scenario == "no-helper" ? null : new TftOptionalCaptureExtras());
        var boards = new List<TftLateFinalBoard>();
        var ends = new List<MatchResultInfo>();
        integration.MatchEnded += ends.Add;
        integration.StandaloneFinalBoardAvailable += (_, evidence) => boards.Add(evidence);
        Begin(integration, Start, entryAgeSeconds: scenario == "stale-entry" ? 121 : 5, spectating: scenario == "spectated");
        var end = Start.AddMinutes(30);
        integration.ProcessStandaloneLogLine(Stamp(end, Leave), end);
        if (scenario == "new-match") Begin(integration, end.AddSeconds(10), RiotId + 1);
        if (scenario == "removed-helper") await integration.RemoveCaptureExtrasAsync();

        var time = end.AddSeconds(15);
        var snapshot = scenario switch
        {
            "live" => Snapshot(health: 4),
            "first-not-final" => Snapshot(health: 20, rank: 1),
            "different-game" => Snapshot(match: RiotId + 1),
            "different-queue" => Snapshot(queue: Queue + 1),
            "different-player" => Snapshot(player: "not-self"),
            "ambiguous-player" => Snapshot(other: "self"),
            "empty-board" => Snapshot(units: "[]"),
            "duo" => Snapshot(partner: 1),
            _ => Snapshot()
        };
        if (scenario == "older-write") time = end.AddMilliseconds(-1);
        if (scenario == "expired") time = end.AddMinutes(12).AddSeconds(1);

        integration.ProcessStandaloneStatsSnapshot(snapshot, time);
        Assert.Single(ends);
        Assert.Empty(boards);
    }

    [Fact]
    public async Task HostConsumesActualLateStatsFileAndUpdatesOnlyTheAssociatedClipsAndPrivateLink()
    {
        var root = Directory.CreateTempSubdirectory("owl-late-board-tests-").FullName;
        var paths = new AppPaths(Path.Combine(root, "app"), null, Path.Combine(root, "plugin"));
        try
        {
            var profile = new GameProfile { GameId = "tft", RecordingMode = RecordingMode.ManualOnly };
            new SettingsStore(paths).Save(new AppSettings { GameProfiles = [profile], TftAugmentReviewEnabled = true });
            InstallHelperFixture(paths);
            await using var host = new OwlRecOrchestrator(paths);
            host.ActivateInstalledTftPlugin();
            Assert.True(host.TftPluginFeaturesAvailable);
            await using var integration = Assert.IsType<TeamfightTacticsIntegration>(host.CreateTftRecordingIntegration(profile.RecordingMode));
            Assert.True(integration.HasCaptureExtras);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(OwlRecOrchestrator).GetField("_currentGame", flags)!.SetValue(host,
                new ActiveGameProcess(profile, 1234, "fixture", IntPtr.Zero));
            typeof(OwlRecOrchestrator).GetField("_activeIntegration", flags)!.SetValue(host, integration);
            typeof(OwlRecOrchestrator).GetMethod("AttachIntegration", flags)!.Invoke(host, [integration]);

            var utcNow = DateTimeOffset.UtcNow;
            var start = DateTimeOffset.FromUnixTimeMilliseconds(utcNow.AddMinutes(-32).ToUnixTimeMilliseconds());
            var end = start.AddMinutes(30);
            var tracker = (TftLocalMatchCapture)typeof(OwlRecOrchestrator).GetField("_tftLocalMatchCapture", flags)!.GetValue(host)!;
            var gate = (SemaphoreSlim)typeof(OwlRecOrchestrator).GetField("_opGate", flags)!.GetValue(host)!;
            // A tagged replay may have been saved earlier. Avoid launching FFmpeg in
            // this fixture; the host receives the real result and late-board callbacks.
            Begin(integration, start, withPlaceholder: true);
            await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            try { tracker.Begin(start); }
            finally { gate.Release(); }

            ClipRecord MakeClip(string id, double partStart = 60, double partLength = 10, DateTimeOffset? taggedStart = null,
                bool alreadyHasBoard = false) => new()
            {
                Id = id, GameId = "tft", Title = "do not rename", ClipType = ClipType.AutoHighlight, FilePath = Path.Combine(root, id + ".mp4"),
                Metadata = new ClipMetadata
                {
                    MatchStartedAtUtc = taggedStart ?? start, Result = "Lose",
                    Chapters = [new("fixture", "existing cue", 0, partLength, partStart, partStart + partLength, start.AddSeconds(partStart))],
                    TftFinalBoard = alreadyHasBoard ? new([new("DA_19_Swain", 3, null)], 19) : null
                }
            };

            var exact = MakeClip("exact");
            // Real stitched buffers in the incident overhang the end cue by ~0.7–1.9 sec.
            var rounded = MakeClip("rounded", 1796, 5.9);
            var outside = MakeClip("outside", 1796, 8);
            var later = MakeClip("next-match", taggedStart: start.AddHours(1));
            var untracked = MakeClip("untracked");
            var conflict = MakeClip("conflict");
            var deleted = MakeClip("deleted");
            var existing = MakeClip("already-has-board", alreadyHasBoard: true);
            foreach (var clip in new[] { exact, rounded, outside, later, untracked, conflict, deleted, existing })
            {
                await host.Repository.InsertClipAsync(clip);
                if (clip != untracked) tracker.Track(clip, start);
            }

            await host.Repository.SaveTftLocalMatchLinksAsync([conflict.Id], new(RiotId + 1, Queue, null));
            await host.Repository.SaveTftLocalMatchLinksAsync([exact.Id], new(RiotId, Queue, null, ConfirmedFromStats: false));
            await host.Repository.SoftDeleteClipAsync(deleted.Id, end);
            var oldReview = new TftAugmentReview("Ready", [], FinalTraits: [new("fixture_jazz", "Jazz", 2, 2, 3, 2, "ocr")]);
            await host.Repository.QueueTftAugmentReviewAsync(exact.Id);
            await host.Repository.SaveTftAugmentReviewAsync(exact.Id, oldReview, default);
            var updated = new List<ClipRecord>();
            host.ClipUpdated += updated.Add;
            integration.ProcessHudObservation(TftEventParser.RegionCenterBanner, "YOU WERE ELIMINATED · 6TH PLACE", end);
            await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            gate.Release();

            var statsFile = Path.Combine(root, "TFTEoGStats.json");
            await File.WriteAllTextAsync(statsFile, Snapshot(health: 35));
            File.SetLastWriteTimeUtc(statsFile, end.UtcDateTime.AddSeconds(2));
            await integration.ReadStandaloneStatsAsync(statsFile, default);
            Assert.Empty(updated);
            await File.WriteAllTextAsync(statsFile, Snapshot());
            File.SetLastWriteTimeUtc(statsFile, end.UtcDateTime.AddSeconds(7));
            await integration.ReadStandaloneStatsAsync(statsFile, default);
            await gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            gate.Release();

            Assert.Equal(["exact", "rounded"], updated.Select(clip => clip.Id).Order(StringComparer.Ordinal));
            foreach (var id in new[] { exact.Id, rounded.Id })
            {
                var stored = Assert.IsType<ClipRecord>(await host.Repository.GetClipByIdAsync(id));
                Assert.Equal("do not rename", stored.Title);
                Assert.Equal("Lose", stored.Metadata!.Result);
                Assert.Single(stored.Metadata.Chapters!);
                Assert.Equal("DA_19_Jinx", stored.Metadata.TftFinalBoard!.Units[0].ChampionId);
                Assert.Equal(new TftLocalMatchLink(RiotId, Queue, null, 19), await host.Repository.GetTftLocalMatchLinkAsync(id));
                var bridgeJson = JsonSerializer.Serialize(stored, OwlJsonOptions.Default);
                Assert.Contains("\"tftFinalBoard\"", bridgeJson);
                Assert.DoesNotContain(RiotId.ToString(CultureInfo.InvariantCulture), bridgeJson);
            }
            foreach (var id in new[] { outside.Id, later.Id, untracked.Id, conflict.Id, deleted.Id })
                Assert.Null((await host.Repository.GetClipByIdAsync(id))?.Metadata?.TftFinalBoard);
            Assert.Equal("DA_19_Swain", (await host.Repository.GetClipByIdAsync(existing.Id))!.Metadata!.TftFinalBoard!.Units[0].ChampionId);
            var review = await host.Repository.GetTftAugmentReviewAsync(exact.Id);
            Assert.Equal("Ready", review!.State);
            Assert.Equal("Jazz", Assert.Single(review.FinalTraits!).Name);
            Assert.Equal(rounded.Id, await host.Repository.NextTftAugmentReviewAsync(default));
        }
        finally
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString());
            SqliteConnection.ClearPool(pool);
            if (Directory.Exists(root) && !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) &&
                root.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "owl-late-board-tests-")), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void InstallHelperFixture(AppPaths paths)
    {
        Directory.CreateDirectory(paths.TftAugmentPluginDir);
        File.WriteAllText(paths.TftAugmentCatalogPath, "[]");
        var bytes = File.ReadAllBytes(typeof(TftOptionalCaptureExtras).Assembly.Location);
        File.WriteAllBytes(paths.TftAugmentPluginDllPath, bytes);
        var manifest = new TftPluginManifest("2.9.22", Path.GetFileName(paths.TftAugmentPluginDllPath),
            bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
        File.WriteAllText(paths.TftAugmentPluginManifestPath, JsonSerializer.Serialize(manifest, OwlJsonOptions.Default));
    }

    private static void Begin(TeamfightTacticsIntegration integration, DateTimeOffset at, long game = RiotId,
        int entryAgeSeconds = 5, bool spectating = false, bool withPlaceholder = false)
    {
        var before = at.AddSeconds(-entryAgeSeconds);
        const string dto = "for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload ";
        if (withPlaceholder)
            integration.ProcessStandaloneLogLine(Stamp(before.AddSeconds(-1), dto + "'{\"queueId\":1100}'"), before.AddSeconds(-1));
        var line = JsonSerializer.Serialize(new
        {
            gameId = game,
            queueId = Queue,
            championSelectState = new
            {
                localPlayerCellId = 0, isSpectating = spectating,
                cells = new { alliedTeam = new[] { new { cellId = 0, puuid = "self" } } }
            }
        });
        integration.ProcessStandaloneLogLine(Stamp(before, dto + "'" + line + "'"), before);
        integration.ProcessStandaloneLogLine(Stamp(at, Enter), at);
    }

    private static string Stamp(DateTimeOffset at, string message) =>
        $"[{at.ToString("yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture)}][437]{message}";

    private static string Snapshot(long match = RiotId, int queue = Queue, string player = "self", string other = "other",
        int health = 0, int rank = 6, int partner = 0, int otherHealth = 20, string units = Units) => $$$"""
        {"gameId":{{{match}}},"queueId":{{{queue}}},"statsBlock":{"setCoreName":"TFTSet19","players":[
            {"PUUID":"{{{other}}}","ffaStanding":3,"health":{{{otherHealth}}}},
            {"PUUID":"{{{player}}}","ffaStanding":{{{rank}}},"health":{{{health}}},"partnerGroupId":{{{partner}}},"boardPieces":{{{units}}}}
        ]}}
        """;
}
