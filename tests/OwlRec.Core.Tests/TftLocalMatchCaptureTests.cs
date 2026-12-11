using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftLocalMatchCaptureTests
{
    private const long RiotId = 4535342565;
    private const int Queue = 1090;
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(20000);
    private const string Enter = "LogGlobalStatus: UPendingNetGame::TravelCompleted Pending net game travel completed";
    private const string Leave = "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap";
    private const string TeamBuilder = """
        for resource 'teambuilder/v1/tbdGameDtoV1/tft' service 'teambuilder' payload '{"gameId":4535342565,"queueId":1090,"championSelectState":{"isSpectating":false,"localPlayerCellId":0,"cells":{"alliedTeam":[{"cellId":0,"puuid":"synthetic-self-only"}]}}}'
        """;

    private static string Stats(long gameId = RiotId, int queue = Queue, string player = "synthetic-self-only") =>
        $$"""
        {"gameId":{{gameId}},"queueId":{{queue}},"statsBlock":{"setCoreName":"TFTSet19","players":[
            {"PUUID":"{{player}}","ffaStanding":6,"health":0}
        ]} }
        """;

    private static string Stamp(DateTimeOffset at, string line) =>
        $"[{at.ToUniversalTime().ToString("yyyy.MM.dd-HH.mm.ss:fff", System.Globalization.CultureInfo.InvariantCulture)}] {line}";

    [Theory]
    [InlineData("no-stats", true)]
    [InlineData("stale-dto", false)]
    [InlineData("conflicting-dto", false)]
    [InlineData("bootstrap-between", false)]
    [InlineData("unstamped-entry", false)]
    [InlineData("contradictory-stats-id", false)]
    [InlineData("contradictory-stats-roster", false)]
    public async Task LogOnlyIdentityIsProvisionalOnlyForUnambiguousLiveBoundaries(string scenario, bool expected)
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var dtoAt = Start.AddSeconds(scenario == "stale-dto" ? -121 : -10);
        integration.ProcessStandaloneLogLine(Stamp(dtoAt, TeamBuilder), dtoAt);
        if (scenario == "conflicting-dto")
            integration.ProcessStandaloneLogLine(Stamp(Start.AddSeconds(-9),
                TeamBuilder.Replace("4535342565", "4535342566")), Start.AddSeconds(-9));
        if (scenario == "bootstrap-between")
            integration.ProcessStandaloneLogLine(Stamp(Start.AddSeconds(-5), Leave), Start.AddSeconds(-5));
        integration.ProcessStandaloneLogLine(scenario == "unstamped-entry" ? Enter : Stamp(Start, Enter), Start);
        if (scenario == "contradictory-stats-id") integration.ProcessStandaloneStatsSnapshot(Stats(gameId: RiotId + 1), Start.AddSeconds(20));
        if (scenario == "contradictory-stats-roster") integration.ProcessStandaloneStatsSnapshot(Stats(player: "other"), Start.AddSeconds(20));
        integration.ProcessStandaloneLogLine(Stamp(Start.AddMinutes(1), Leave), Start.AddMinutes(1));
        var result = Assert.IsType<MatchResultInfo>(integration.LastMatchResult);
        Assert.Null(result.ConfirmedTftQueueMode);
        if (!expected) Assert.Null(result.TftLocalMatch);
        else Assert.Equal(new TftLocalMatchLink(RiotId, Queue, null, ConfirmedFromStats: false), result.TftLocalMatch?.Link);
    }

    [Theory]
    [InlineData("wrong-game")]
    [InlineData("wrong-queue")]
    [InlineData("wrong-player")]
    [InlineData("old-stats")]
    [InlineData("spectating")]
    [InlineData("not-entered")]
    public async Task StandaloneMatchLinkRejectsUncorroboratedIdentity(string variant)
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        integration.ProcessStandaloneLogLine(variant == "spectating" ? TeamBuilder.Replace("false", "true") : TeamBuilder, Start);
        if (variant != "not-entered") integration.ProcessStandaloneLogLine(Enter, Start);
        var when = variant == "old-stats" ? Start.AddSeconds(-1) : Start.AddMinutes(1);
        integration.ProcessStandaloneStatsSnapshot(Stats(
            variant == "wrong-game" ? RiotId + 1 : RiotId,
            variant == "wrong-queue" ? Queue + 1 : Queue,
            variant == "wrong-player" ? "not-me" : "synthetic-self-only"), when);
        integration.ProcessStandaloneLogLine(Leave, Start.AddMinutes(2));
        Assert.Null(integration.LastMatchResult?.TftLocalMatch);
        Assert.Null(integration.LastMatchResult?.ConfirmedTftQueueMode);
    }

    [Theory]
    [InlineData(1090, "normal")]
    [InlineData(1100, "ranked")]
    [InlineData(1110, null)]
    [InlineData(1160, null)]
    public async Task VerifiedStandaloneQueueHasOnlyTwoPublicCategoriesWithoutTheHelper(int queue, string? mode)
    {
        await using var integration = new TeamfightTacticsIntegration();
        var capture = new TftLocalMatchCapture();
        integration.MatchStarted += info => capture.Begin(info.TimestampUtc.AddSeconds(-(info.GameTimeSeconds ?? 0)));
        var dto = TeamBuilder.Replace("\"queueId\":1090", $"\"queueId\":{queue}");
        integration.ProcessStandaloneLogLine(Stamp(Start.AddSeconds(-1), dto), Start);
        integration.ProcessStandaloneLogLine(Stamp(Start, Enter), Start);
        capture.Track(Clip("matched"), null);
        capture.Track(Clip("wrong-session", Start.AddMinutes(-5)), null);
        capture.Track(Clip("non-tft", game: "lol"), null);
        capture.Track(Clip("outside", recordedAt: Start.AddSeconds(-4)), null);
        capture.Track(Clip("export", clipType: ClipType.TrimmedExport), null);
        Assert.True(integration.ProcessStandaloneStatsSnapshot(Stats(queue: queue), Start.AddMinutes(1)));
        var result = Assert.IsType<MatchResultInfo>(integration.LastMatchResult);
        Assert.Equal(mode, result.ConfirmedTftQueueMode);
        Assert.Null(result.TftLocalMatch);
        Assert.Null(capture.TakeCompleted(result, out var evidence));
        if (mode is null) Assert.Null(evidence);
        else
        {
            Assert.Equal(mode, evidence?.Mode);
            Assert.Equal(Start, evidence?.Start);
            Assert.Equal(new[] { "matched" }, evidence?.ClipIds);
        }
        Assert.Null(capture.TakeCompleted(result, out var again));
        Assert.Null(again);
        Assert.DoesNotContain("confirmedTftQueueMode", JsonSerializer.Serialize(result, OwlJsonOptions.Default));
    }

    [Fact]
    public async Task PublicRankedBadgeAllowsOneCrossingPrerollWithoutAddingAPrivateLink()
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var capture = new TftLocalMatchCapture();
        integration.MatchStarted += info => capture.Begin(info.TimestampUtc.AddSeconds(-(info.GameTimeSeconds ?? 0)));
        integration.ProcessStandaloneLogLine(Stamp(Start.AddSeconds(-5), TeamBuilder.Replace("1090", "1100")), Start);
        integration.ProcessStandaloneLogLine(Stamp(Start, Enter), Start);

        ClipRecord Stitched(string id, double start, double length, DateTimeOffset? match = null)
        {
            var clip = Clip(id, match, clipType: ClipType.AutoHighlight);
            clip.Metadata!.Chapters = [
                new("first", "test", 0, length, null, null, Start.AddSeconds(start)),
                new("final", "test", length, length + 10, null, null, Start.AddSeconds(51))
            ];
            return clip;
        }

        var good = Stitched("preroll", -5.419, 16);
        var earlyOnly = Stitched("no-overlap", -6, 5);
        var unrelated = Stitched("wrong-match", -4, 12, Start.AddMinutes(-1));
        var tooEarly = Stitched("long-preroll", -31, 34);
        var duplicatePrelude = Stitched("second-before-start", -3, 12);
        duplicatePrelude.Metadata!.Chapters![1] = new("second", "test", 12, 18, null, null, Start.AddSeconds(-1));
        var manual = Clip("manual-preroll", recordedAt: Start.AddSeconds(-4));
        var strict = Clip("strict-match");
        var all = new[] { good, earlyOnly, unrelated, tooEarly, duplicatePrelude, manual, strict };

        var temp = Directory.CreateTempSubdirectory("owl-tft-ranked-overlap-");
        try
        {
            var repo = new SqliteClipRepository(Path.Combine(temp.FullName, "clips.db"));
            foreach (var clip in all)
            {
                await repo.InsertClipAsync(clip);
                capture.Track(clip, Start);
            }
            Assert.True(integration.ProcessStandaloneStatsSnapshot(Stats(queue: 1100), Start.AddSeconds(60)));
            var ended = Assert.IsType<MatchResultInfo>(integration.LastMatchResult);
            var strictLinks = capture.TakeCompleted(ended, out var queue);
            Assert.Equal(new[] { strict.Id }, strictLinks?.ClipIds);
            Assert.Equal("ranked", queue?.Mode);
            Assert.Equal(new[] { good.Id, strict.Id }, queue?.ClipIds.Order(StringComparer.Ordinal));
            await repo.SaveTftQueueModeAsync(queue!.ClipIds, queue.Start, queue.Mode);
            Assert.Equal("ranked", (await repo.GetClipByIdAsync(good.Id))?.Metadata?.TftQueueMode);
            Assert.Null(await repo.GetTftLocalMatchLinkAsync(good.Id));
            foreach (var clip in all.Where(c => c != good && c != strict))
                Assert.Null((await repo.GetClipByIdAsync(clip.Id))?.Metadata?.TftQueueMode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task VerifiedLocalMatchLinksOnlyExactCapturedClipsAndNeverLeaksToClipJson()
    {
        await using var integration = new TeamfightTacticsIntegration(new OwlRec.Plugin.TftAugments.TftOptionalCaptureExtras());
        var capture = new TftLocalMatchCapture();
        integration.MatchStarted += info => capture.Begin(info.TimestampUtc.AddSeconds(-(info.GameTimeSeconds ?? 0)));
        integration.ProcessStandaloneLogLine(TeamBuilder, Start);
        integration.ProcessStandaloneLogLine(Enter, Start);

        var temp = Directory.CreateTempSubdirectory("owl-private-tft-link-");
        var path = Path.Combine(temp.FullName, "clips.db");
        try
        {
            var repo = new SqliteClipRepository(path);
            var exact = Clip("exact");
            var highlights = Clip("stitched", clipType: ClipType.AutoHighlight);
            highlights.Metadata!.Chapters = [new("first", "test", 0, 10, 2, 12, Start.AddSeconds(2))];
            var otherMatch = Clip("another-match", Start.AddMinutes(-5));
            var derived = Clip("export", clipType: ClipType.TrimmedExport);
            var legacy = Clip("legacy"); // Never registered by this capture.
            var otherGame = Clip("other-game", game: "lol");
            var beginsBeforeMatch = Clip("starts-outside", recordedAt: Start.AddSeconds(-1));
            var endsAfterMatch = Clip("ends-outside", duration: 90);
            var mixedHighlight = Clip("mixed", clipType: ClipType.AutoHighlight);
            mixedHighlight.Metadata!.Chapters = [new("first", "test", 0, 10, 2, 12, Start.AddSeconds(2))];
            foreach (var clip in new[] { exact, highlights, otherMatch, derived, legacy, otherGame, beginsBeforeMatch, endsAfterMatch, mixedHighlight })
            {
                await repo.InsertClipAsync(clip);
                if (clip != legacy) capture.Track(clip, Start);
            }
            mixedHighlight.Metadata.Chapters.Add(new("old", "test", 10, 11, null, null, Start.AddSeconds(-1)));
            capture.Track(mixedHighlight, Start);

            Assert.True(integration.ProcessStandaloneStatsSnapshot(Stats(), Start.AddMinutes(1)));
            var result = Assert.IsType<MatchResultInfo>(integration.LastMatchResult);
            var link = Assert.IsType<TftLocalMatchObservation>(result.TftLocalMatch).Link;
            Assert.Equal(new TftLocalMatchLink(RiotId, Queue, null, 19), link);
            var resultJson = JsonSerializer.Serialize(result, OwlJsonOptions.Default);
            Assert.DoesNotContain(RiotId.ToString(), resultJson);
            Assert.DoesNotContain("synthetic-self-only", resultJson);
            Assert.DoesNotContain("tftLocalMatch", resultJson);
            Assert.Null(capture.TakeCompleted(result with
            {
                TftLocalMatch = new(Start.AddMilliseconds(1), RiotId, Queue)
            }));
            var captured = capture.TakeCompleted(result);
            Assert.NotNull(captured);
            Assert.Equal(new[] { "exact", "stitched" }, captured.Value.ClipIds.Order(StringComparer.Ordinal));
            Assert.Null(capture.TakeCompleted(result));
            await repo.SaveTftLocalMatchLinksAsync(captured.Value.ClipIds, captured.Value.Link);
            // Explicit guesses, conflicting observations, exports and other games cannot overwrite or inject links.
            await repo.SaveTftLocalMatchLinksAsync(["legacy"], link with { Platform = "TW2" });
            await repo.SaveTftLocalMatchLinksAsync(["exact", "other-game", "export"], link with { GameId = RiotId + 1 });
            var reopened = new SqliteClipRepository(path);
            Assert.Equal(link, await reopened.GetTftLocalMatchLinkAsync("exact"));
            Assert.Equal(link, await reopened.GetTftLocalMatchLinkAsync("stitched"));
            foreach (var id in new[] { "legacy","another-match","other-game","export","starts-outside","ends-outside","mixed" })
                Assert.Null(await reopened.GetTftLocalMatchLinkAsync(id));
            var clipJson = JsonSerializer.Serialize(await reopened.GetClipByIdAsync("exact"), OwlJsonOptions.Default);
            Assert.DoesNotContain(RiotId.ToString(), clipJson);
            Assert.DoesNotContain("riotMatchId", clipJson);
            Assert.DoesNotContain("queueId", clipJson);
            Assert.DoesNotContain("synthetic-self-only", clipJson);
            Assert.Equal("normal", (await reopened.GetClipByIdAsync("exact"))?.Metadata?.TftQueueMode);
            Assert.Equal("normal", Assert.Single(await reopened.GetClipsAsync(), clip => clip.Id == "stitched").Metadata?.TftQueueMode);

            var provisionalClip = Clip("local-log-only");
            await reopened.InsertClipAsync(provisionalClip);
            var provisionalLink = link with { SetNumber = null, ConfirmedFromStats = false };
            await reopened.SaveTftLocalMatchLinksAsync([provisionalClip.Id], provisionalLink);
            Assert.Null(await reopened.GetTftLocalMatchLinkAsync(provisionalClip.Id));
            Assert.Equal(provisionalLink, await reopened.GetTftLocalMatchLinkAsync(provisionalClip.Id, includeProvisional: true));
            Assert.Null((await reopened.GetClipByIdAsync(provisionalClip.Id))?.Metadata?.TftQueueMode);

            var ranked = Clip("ranked-stored");
            var unsupported = Clip("known-special-queue");
            await reopened.InsertClipAsync(ranked);
            await reopened.InsertClipAsync(unsupported);
            await reopened.SaveTftLocalMatchLinksAsync([unsupported.Id], link with { QueueId = 1160 });
            Assert.Null((await reopened.GetClipByIdAsync(unsupported.Id))?.Metadata?.TftQueueMode);
            Assert.Empty(await reopened.SaveTftQueueModeAsync([ranked.Id], Start, "1100"));
            Assert.Empty(await reopened.SaveTftQueueModeAsync([ranked.Id], Start.AddSeconds(1), "ranked"));
            Assert.Equal(new[] { ranked.Id }, await reopened.SaveTftQueueModeAsync(
                [ranked.Id, "another-match", "other-game", "export"], Start, "ranked"));
            Assert.Null(await reopened.GetTftLocalMatchLinkAsync(ranked.Id));
            Assert.Equal("ranked", (await reopened.GetClipByIdAsync(ranked.Id))?.Metadata?.TftQueueMode);

            Assert.True(await reopened.SoftDeleteClipAsync("exact", Start.AddMinutes(5)));
            Assert.Null(await reopened.GetTftLocalMatchLinkAsync("exact"));
            Assert.True(await reopened.RestoreClipAsync("exact"));
            Assert.Equal(link, await reopened.GetTftLocalMatchLinkAsync("exact"));
            Assert.True(await reopened.DeleteClipAsync("exact"));
            await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tft_local_match_links WHERE clip_id='exact';";
            Assert.Equal(0L, await cmd.ExecuteScalarAsync());
        }
        finally
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true
            }.ToString());
            SqliteConnection.ClearPool(pool);
            temp.Delete(recursive: true);
        }
    }

    private static ClipRecord Clip(string id, DateTimeOffset? match = null, DateTimeOffset? recordedAt = null,
        double duration = 15, ClipType clipType = ClipType.ManualReplay, string game = "tft") =>
        new()
        {
            Id = id,
            GameId = game,
            DurationSeconds = duration,
            ClipType = clipType,
            Metadata = new ClipMetadata
            {
                MatchStartedAtUtc = match ?? Start,
                RecordedAtUtc = recordedAt ?? Start.AddSeconds(2),
                GameSessionId = "synthetic-owl-session-not-riot"
            }
        };
}
