using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.App.Services;
using OwlRec.Core.Models;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftLibraryCacheTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "owlrec_tft_cache_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task OnlyRequestedReadyTftClipsReturnSavedObservedTraits()
    {
        var path = Path.Combine(_tempDir, "clips.db");
        var repo = new SqliteClipRepository(path);
        var found = await AddClip("shown");
        var notRequested = await AddClip("not-requested");
        var deleted = await AddClip("deleted");
        var noLongerTft = await AddClip("retagged");
        var pending = await AddClip("pending");
        var failed = await AddClip("failed");
        var invalid = await AddClip("bad-cache");
        var empty = await AddClip("derived-only");

        var observed = new TftFinalTrait("TFT_TRUE", "Observed", 3, 2, 5, 17, "left_bar", "ignore.png")
        {
            Description = "Unneeded detail", DescriptionSource = "ignored",
            Breakpoints = [3, 5]
        };
        var inferred = observed with { ApiName = "TFT_SHOP", Source = "deduced" };
        var review = new TftAugmentReview("Ready", [], FinalTraits: [
            observed, observed, inferred,
            observed with { ApiName = "OLD", Source = "both" },
            observed with { ApiName = "NAME_ONLY", Source = "left_bar_name", Count = 0 },
            observed with { ApiName = "BAD", Count = 50 },
        ]);
        foreach (var clip in new[] { found, notRequested, deleted, noLongerTft, invalid })
            await repo.SaveTftAugmentReviewAsync(clip.Id, review, default);
        await repo.SaveTftAugmentReviewAsync(failed.Id, review with { State = "Failed" }, default);
        await repo.SaveTftAugmentReviewAsync(empty.Id, review with { FinalTraits = [inferred] }, default);
        Assert.True(await repo.SoftDeleteClipAsync(deleted.Id, DateTimeOffset.UtcNow));

        await using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET game_id = 'lol' WHERE id = $retagged; UPDATE tft_augment_reviews SET result_json = 'broken' WHERE clip_id = $invalid;";
            cmd.Parameters.AddWithValue("$retagged", noLongerTft.Id);
            cmd.Parameters.AddWithValue("$invalid", invalid.Id);
            Assert.Equal(2, await cmd.ExecuteNonQueryAsync());
        }

        var rows = await repo.GetCachedTftLibraryTraitsAsync([
            found.Id, found.Id, deleted.Id, noLongerTft.Id, pending.Id, failed.Id, invalid.Id, empty.Id, "absent",
            "' OR 1=1 --"
        ]);
        var row = Assert.Single(rows);
        Assert.Equal(found.Id, row.Key);
        var t = Assert.Single(row.Value);
        Assert.Equal(("TFT_TRUE", "Observed", 3, 2, 17d, "left_bar"),
            (t.ApiName, t.Name, t.Count, t.ActiveStyle, t.OffsetSeconds, t.Source));
        Assert.Equal("ignore.png", t.IconFile); // Saved, validated filename only; no external lookup.
        Assert.Null(t.Description);
        Assert.Null(t.Breakpoints);
        Assert.Null(t.NextBreakpoint);
        var details = Assert.Single(await repo.GetCachedTftLibraryTraitDetailsAsync(found.Id, default));
        Assert.Equal("Unneeded detail", details.Description);
        Assert.Equal(new[] { 3, 5 }, details.Breakpoints);
        Assert.Equal(5, details.NextBreakpoint);
        Assert.Empty(await repo.GetCachedTftLibraryTraitDetailsAsync(deleted.Id, default));
        Assert.Empty(await repo.GetCachedTftLibraryTraitDetailsAsync(noLongerTft.Id, default));
        Assert.Empty(await repo.GetCachedTftLibraryTraitDetailsAsync(empty.Id, default));
        Assert.Empty(await repo.GetCachedTftLibraryTraitsAsync([]));
        Assert.Empty(await repo.GetCachedTftLibraryTraitsAsync(
            Enumerable.Repeat(found.Id, SqliteClipRepository.TftLibraryTraitsBatchLimit + 1).ToArray()));

        async Task<ClipRecord> AddClip(string id)
        {
            var clip = new ClipRecord { Id = id, GameId = "tft", FilePath = Path.Combine(_tempDir, id + ".mp4") };
            await repo.InsertClipAsync(clip);
            await repo.QueueTftAugmentReviewAsync(id);
            return clip;
        }
    }

    [Fact]
    public async Task LibraryPreservesFinalBoardSourceAndKdaStarCount()
    {
        var repo = new SqliteClipRepository(Path.Combine(_tempDir, "clips.db"));
        var clip = new ClipRecord { Id = "roster", GameId = "tft", FilePath = Path.Combine(_tempDir, "roster.mp4") };
        await repo.InsertClipAsync(clip);
        await repo.QueueTftAugmentReviewAsync(clip.Id);
        var derived = new TftFinalTrait("DA_KDA19", "K/DA", 17, 4, 21, 48, "final_board");
        await repo.SaveTftAugmentReviewAsync(clip.Id, new("Ready", [], FinalTraits:
            [derived, derived with { Source = "deduced" }, derived with { ApiName = "DA_IonicSpark19" }]), default);
        var row = Assert.Single((await repo.GetCachedTftLibraryTraitsAsync([clip.Id]))[clip.Id]);
        Assert.Equal("final_board", row.Source);
        Assert.Equal(17, row.Count);
        Assert.Equal(21, Assert.Single(await repo.GetCachedTftLibraryTraitDetailsAsync(clip.Id, default)).NextBreakpoint);
    }

    [Fact]
    public void RouteRequiresInstalledPluginAndRejectsUnboundedOrMalformedRequests()
    {
        Assert.True(TftBridgePolicy.RequiresPlugin("tft-augments:libraryTraits"));
        Assert.Null(TftBridgePolicy.UnavailableResult("tft-augments:libraryTraits"));
        Assert.True(TftBridgePolicy.RequiresPlugin("tft-augments:libraryTraitDetails"));
        Assert.Null(TftBridgePolicy.UnavailableResult("tft-augments:libraryTraitDetails"));
        Assert.True(TftBridgePolicy.TryReadTftLibraryTraitClipId(JsonSerializer.SerializeToElement(new { clipId = "id" }), out var clipId));
        Assert.Equal("id", clipId);
        Assert.False(TftBridgePolicy.TryReadTftLibraryTraitClipId(JsonSerializer.SerializeToElement(new { clipId = " " }), out _));
        Assert.False(TftBridgePolicy.TryReadTftLibraryTraitClipId(JsonSerializer.SerializeToElement(new { clipId = new string('X', 129) }), out _));
        Assert.False(TftBridgePolicy.TryReadTftLibraryTraitClipId(JsonSerializer.SerializeToElement(new { clipId = new[] { "id" } }), out _));
        Assert.True(Try(new { clipIds = new[] { "a", "a", "b" } }, out var valid));
        Assert.Equal(new[] { "a", "b" }, valid);
        Assert.True(Try(new { clipIds = Array.Empty<string>() }, out var empty));
        Assert.Empty(empty);
        Assert.False(Try(new { clipIds = new[] { new string('X', 129) } }, out _));
        Assert.False(Try(new { clipIds = Enumerable.Repeat("a", 101).ToArray() }, out _));
        Assert.False(Try(new { clipIds = new object[] { "a", 2 } }, out _));
        Assert.False(Try(new { clipIds = "a,b" }, out _));
        Assert.False(Try(null, out _));

        static bool Try(object? request, out string[] ids) =>
            TftBridgePolicy.TryReadTftLibraryClipIds(JsonSerializer.SerializeToElement(request), out ids);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }
}
