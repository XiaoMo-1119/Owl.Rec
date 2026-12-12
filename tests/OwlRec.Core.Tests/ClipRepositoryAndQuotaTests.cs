using Microsoft.Data.Sqlite;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class ClipRepositoryAndQuotaTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "owlrec_db_" + Guid.NewGuid().ToString("N"));
    private readonly SqliteClipRepository _repo;

    public ClipRepositoryAndQuotaTests()
    {
        Directory.CreateDirectory(_tempDir);
        _repo = new SqliteClipRepository(Path.Combine(_tempDir, "test.db"));
    }

    [Fact]
    public async Task PosterRepairOnlyAttachesToTheSameExistingClipAndSource()
    {
        var clip = new ClipRecord { FilePath = Path.Combine(_tempDir, "video.mp4"), Title = "Custom title", IsFavorite = true };
        await _repo.InsertClipAsync(clip);
        Assert.True(await _repo.AttachLibraryThumbnailAsync(clip, "new-poster.jpg", CancellationToken.None));
        Assert.False(await _repo.AttachLibraryThumbnailAsync(clip, "racing.jpg", CancellationToken.None));
        var saved = Assert.IsType<ClipRecord>(await _repo.GetClipByIdAsync(clip.Id));
        Assert.Equal("new-poster.jpg", saved.ThumbnailPath);
        Assert.True(saved.IsFavorite);
        Assert.Equal(clip.Title, saved.Title);
        saved.FilePath += ".moved";
        Assert.False(await _repo.AttachLibraryThumbnailAsync(saved, "stale-source.jpg", CancellationToken.None));
        await _repo.DeleteClipAsync(saved.Id);
        Assert.False(await _repo.AttachLibraryThumbnailAsync(clip, "gone.jpg", CancellationToken.None));
    }

    [Fact]
    public async Task WaveGoalsAreClipScopedAndCannotRaceAQueuedReview()
    {
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "wave.mp4") };
        await _repo.InsertClipAsync(clip);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        var luck = new TftShopLuckReview(6, null, 0, 0, "noCompleteSamples", null,
            [new("mel", "Mel", new Dictionary<string,string>(), 4, null, null, null)])
        {
            Draws = [new(9.18, 9.5, "4-2", 0, 8, null, new string?[5], "focused"),
                new(11, 11.5, "4-2", 0, 8, null, new string?[5], "focused"),
                new(12, 12.5, "4-2", 0, 8, null, new string?[5], "focused"),
                new(13, 13.5, "4-2", 0, 9, null, new string?[5], "focused"),
                new(14, 14.5, "4-2", 0, 9, null, new string?[5], "focused"),
                new(15, 15.5, "4-2", 0, 9, null, new string?[5], "focused")]
        };
        await _repo.SaveTftAugmentReviewAsync(clip.Id, new("Ready", []) { ShopLuck = luck }, default);
        TftWaveGoal mel = new("mel", 3, 7);
        Assert.False(await _repo.SetWaveGoalsAsync(clip.Id, 9181, [mel]));
        Assert.False(await _repo.SetWaveGoalsAsync(clip.Id, 9180, [mel, mel]));
        Assert.False(await _repo.SetWaveGoalsAsync(clip.Id, 9180, [mel with { Stars = 2 }]));
        Assert.False(await _repo.SetWaveGoalsAsync(clip.Id, 9180, [mel with { ChampionId = "other" }]));
        Assert.True(await _repo.SetWaveGoalsAsync(clip.Id, 9180, [mel]));
        var reopened = new SqliteClipRepository(Path.Combine(_tempDir, "test.db"));
        Assert.Equal(mel, Assert.Single((await reopened.GetWaveGoalsAsync(clip.Id))[9180]));
        Assert.Empty(await reopened.GetWaveGoalsAsync("other"));
        var scope = new TftReviewScope(false, true, false) { WaveStart = 9.18, WaveEnd = 12 };
        Assert.False(await reopened.SetWaveGoalsAsync(clip.Id, 11000, [mel]));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync(clip.Id, scope: scope with { WaveStart = 11 }));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync(clip.Id, scope: scope with { WaveEnd = 15 }));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync(clip.Id, scope: scope with { WaveEnd = null }));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync(clip.Id, scope: scope with { IncludeTraits = true }));
        Assert.True(await reopened.RequeueTftAugmentReviewAsync(clip.Id, scope: scope));
        Assert.False(await _repo.SetWaveGoalsAsync(clip.Id, 9180, []));
        Assert.Equal(scope, (await _repo.LoadTftRescanAsync(clip.Id, default)).Item1);
    }

    [Fact]
    public void RescanRetainsIndividuallyConfirmedLossesAndDoesNotTrustFailedResults()
    {
        var old = new TftAugmentReview("Ready", [new("2-1", 1, [], null)])
            { ReplayLosses = [new("2-6", 20), new("3-1", 30)] };
        var retry = new TftAugmentReview("Ready", []) { ReplayLosses = [new("3-1", 31), new("3-5", 45)] };
        var combined = OwlRecOrchestrator.ProtectTftRescan(old, retry, TftReviewScope.All);
        Assert.Equal(new[] { 20.0, 31.0, 45.0 }, combined.ReplayLosses!.Select(x => x.OffsetSeconds));
        Assert.Single(combined.Rounds);
        var shop = new TftReviewScope(false, true, false);
        var merged = OwlRecOrchestrator.MergeTftReviewWithScope(old, retry, shop);
        var shopRetry = OwlRecOrchestrator.ProtectTftRescan(old, merged, shop);
        Assert.Equal(combined.ReplayLosses, shopRetry.ReplayLosses);
        Assert.Same(old.ReplayLosses, OwlRecOrchestrator.MergeTftReviewWithScope(old,
            retry with { ReplayLosses = null }, shop).ReplayLosses);
        Assert.Same(retry, OwlRecOrchestrator.ProtectTftRescan(old with { State = "Failed" }, retry, TftReviewScope.All));
    }

    [Fact]
    public async Task RescanSurvivesRestartAndDoesNotReplaceAnActiveJob()
    {
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "review.mp4") };
        await _repo.InsertClipAsync(clip);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        Assert.False(await _repo.RequeueTftAugmentReviewAsync(clip.Id));
        var original = new TftAugmentReview("Ready", [new("2-1", 2, [], new("Card A", null, 3))]);
        await _repo.SaveTftAugmentReviewAsync(clip.Id, original, default);
        var shopOnly = new TftReviewScope(false, true, false);
        Assert.True(await _repo.RequeueTftAugmentReviewAsync(clip.Id, scope: shopOnly));
        var reopened = new SqliteClipRepository(Path.Combine(_tempDir, "test.db"));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync(clip.Id));
        Assert.Equal(clip.Id, await reopened.NextTftAugmentReviewAsync(default));
        var queued = await reopened.GetTftAugmentReviewAsync(clip.Id);
        Assert.Equal("Queued", queued!.State);
        Assert.Equal("Card A", Assert.Single(queued.Rounds).Selected?.Name);
        var (scope, previous) = await reopened.LoadTftRescanAsync(clip.Id, default);
        Assert.Equal(shopOnly, scope);
        Assert.False(await reopened.TryUpdateTftAutoTitleAsync(clip.Id, clip.Title, null, "New title"));
        var recovered = OwlRecOrchestrator.ProtectTftRescan(previous, new("Failed", []), scope!);
        await reopened.SaveTftAugmentReviewAsync(clip.Id, recovered, default);
        Assert.Null(await reopened.NextTftAugmentReviewAsync(default));
        var restored = await reopened.GetTftAugmentReviewAsync(clip.Id);
        Assert.True(restored!.RescanFailed);
        Assert.Equal("Ready", restored.State);
        Assert.Equal("Card A", Assert.Single(restored.Rounds).Selected?.Name);
        Assert.True(await reopened.RequeueTftAugmentReviewAsync(clip.Id));
        Assert.False(await reopened.RequeueTftAugmentReviewAsync("missing"));
    }

    [Fact]
    public async Task UpgradePreservesExistingResultsAndOriginalQueue()
    {
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "old.mp4") };
        var queued = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "queued.mp4") };
        await _repo.InsertClipAsync(clip);
        await _repo.InsertClipAsync(queued);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        await _repo.QueueTftAugmentReviewAsync(queued.Id);
        await _repo.SaveTftAugmentReviewAsync(clip.Id, new("Ready", [new("3-2", 60, [], null)]), default);
        var path = Path.Combine(_tempDir, "test.db");
        await using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE tft_augment_reviews DROP COLUMN pending_scope;";
            await command.ExecuteNonQueryAsync();
        }

        var upgraded = new SqliteClipRepository(path);
        Assert.Equal("3-2", Assert.Single((await upgraded.GetTftAugmentReviewAsync(clip.Id))!.Rounds).Stage);
        Assert.Equal(queued.Id, await upgraded.NextTftAugmentReviewAsync(default));
        Assert.True(await upgraded.RequeueTftAugmentReviewAsync(clip.Id));
    }

    [Fact]
    public void EmptyAugmentPassKeepsPreviousPicksAndSuccessfulRetryClearsWarning()
    {
        var previous = new TftAugmentReview("Ready", [new("2-1", 2, [], new("Card A", null, 3))]);
        var recovered = OwlRecOrchestrator.ProtectTftRescan(previous, new("Ready", []), TftReviewScope.All);
        Assert.True(recovered.RescanFailed);
        Assert.Equal("Card A", Assert.Single(recovered.Rounds).Selected?.Name);
        var fresh = new TftAugmentReview("Ready", [new("2-1", 2, [], new("Card B", null, 3))]);
        Assert.Same(fresh, OwlRecOrchestrator.ProtectTftRescan(recovered, fresh, TftReviewScope.All));
    }

    [Fact]
    public async Task KeepsOneAugmentReviewPerClipAndRemovesItWhenTheClipIsDeleted()
    {
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "tft.mp4") };
        await _repo.InsertClipAsync(clip);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        Assert.Equal("Queued", (await _repo.GetTftAugmentReviewAsync(clip.Id))?.State);
        Assert.Equal(clip.Id, await _repo.NextTftAugmentReviewAsync(CancellationToken.None));

        await _repo.SaveTftAugmentReviewAsync(clip.Id, new("Ready", [new("2-1", 2, [], new("Card A", null, 3))]),
            CancellationToken.None);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        Assert.Null(await _repo.NextTftAugmentReviewAsync(CancellationToken.None));
        Assert.Equal("Card A", Assert.Single((await _repo.GetTftAugmentReviewAsync(clip.Id))!.Rounds).Selected?.Name);

        await _repo.RequeueTftAugmentReviewAsync(clip.Id);
        Assert.Equal("Queued", (await _repo.GetTftAugmentReviewAsync(clip.Id))?.State);
        Assert.Equal(clip.Id, await _repo.NextTftAugmentReviewAsync(CancellationToken.None));

        Assert.True(await _repo.DeleteClipAsync(clip.Id));
        Assert.Null(await _repo.GetTftAugmentReviewAsync(clip.Id));
    }

    [Fact]
    public async Task CompRefreshDoesNotQueueOcrOrOverwriteNewerReview()
    {
        var clip = new ClipRecord { GameId = "tft", FilePath = Path.Combine(_tempDir, "tft.mp4"), Title = "Manual title" };
        await _repo.InsertClipAsync(clip);
        await _repo.QueueTftAugmentReviewAsync(clip.Id);
        await _repo.SaveTftAugmentReviewAsync(clip.Id, new("Ready", [new("2-1", 2, [], new("Card A", null, 3))]), default);
        var (original, version) = await _repo.LoadTftReviewVersionAsync(clip.Id);
        Assert.NotNull(original);
        Assert.NotNull(version);
        var refresh = original with { CompProviderReviews = [new("tftacademy", "cached"), new("chokomkp", "stale")] };
        Assert.True(await _repo.TrySaveRefreshedTftCompsAsync(clip.Id, refresh, version));
        Assert.False(await _repo.TrySaveRefreshedTftCompsAsync(clip.Id, original, version));
        Assert.Null(await _repo.NextTftAugmentReviewAsync(default));
        var (saved, newVersion) = await _repo.LoadTftReviewVersionAsync(clip.Id);
        Assert.Equal("Card A", Assert.Single(saved!.Rounds).Selected?.Name);
        Assert.Equal(2, saved.CompProviderReviews!.Count);
        Assert.Equal("Manual title", (await _repo.GetClipByIdAsync(clip.Id))!.Title);
        await _repo.RequeueTftAugmentReviewAsync(clip.Id);
        Assert.False(await _repo.TrySaveRefreshedTftCompsAsync(clip.Id, refresh, newVersion!));
        Assert.Equal(clip.Id, await _repo.NextTftAugmentReviewAsync(default));
    }

    [Fact]
    public async Task KeepsTftOwnerProofInSqlButNotInSerializedClipTimeline()
    {
        var first = new TimelineEvent("typed", "tft-proof", TimelineEventType.Multikill, "二星升級 · Ahri", 14, DateTimeOffset.UtcNow)
        {
            TftOwnedUpgrade = new("Ahri", 2, "ownedLog")
        };
        var legacy = new TimelineEvent("legacy", "tft-proof", TimelineEventType.Multikill, "二星升級 · Mel", 16, DateTimeOffset.UtcNow);
        var clip = new ClipRecord
        {
            Id = "tft-proof", GameId = "tft", FilePath = Path.Combine(_tempDir, "proof.mp4"), DurationSeconds = 20,
            Events = [first, legacy]
        };
        await _repo.InsertClipAsync(clip);
        var stored = await _repo.GetClipByIdAsync(clip.Id);
        Assert.NotNull(stored);
        Assert.Equal(first.TftOwnedUpgrade, Assert.Single(stored.Events, item => item.Id == "typed").TftOwnedUpgrade);
        Assert.Null(Assert.Single(stored.Events, item => item.Id == "legacy").TftOwnedUpgrade);
        Assert.DoesNotContain("tftOwnedUpgrade", System.Text.Json.JsonSerializer.Serialize(stored, OwlJsonOptions.Default));
    }

    [Fact]
    public async Task InsertsQueriesAndCascadeDeletesEvents()
    {
        var clip = new ClipRecord
        {
            Id = "clip_1",
            GameId = "lol",
            GameName = "英雄聯盟",
            Title = "Jinx 五殺",
            FilePath = Path.Combine(_tempDir, "a.mp4"),
            ThumbnailPath = Path.Combine(_tempDir, "a.jpg"),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = 42.5,
            FileSizeBytes = 10_000_000,
            ClipType = ClipType.AutoHighlight,
            IsFavorite = false,
            Metadata = new ClipMetadata { ChampionName = "Jinx", Kills = 5, Deaths = 0, Assists = 2, Result = "Win" },
            Events =
            [
                new TimelineEvent("ev_1", "clip_1", TimelineEventType.Multikill, "五殺 PENTA", 14.2, DateTimeOffset.UtcNow)
            ]
        };

        await _repo.InsertClipAsync(clip);
        var fetched = await _repo.GetClipByIdAsync("clip_1");
        Assert.NotNull(fetched);
        Assert.Single(fetched.Events);
        Assert.Equal("Jinx", fetched.Metadata?.ChampionName);

        var filtered = await _repo.GetClipsAsync(new ClipQueryFilter { GameId = "lol", Search = "五殺" });
        Assert.Single(filtered);

        Assert.True(await _repo.DeleteClipAsync("clip_1"));
        Assert.Null(await _repo.GetClipByIdAsync("clip_1"));
    }

    [Fact]
    public async Task UpdatesUnifiedSessionWithAppendedChaptersAndEvents()
    {
        var clip = new ClipRecord
        {
            Id = "session_clip",
            GameId = "lol",
            GameName = "英雄聯盟",
            Title = "英雄聯盟 · Jinx 對局精華 (1 個片段)",
            FilePath = Path.Combine(_tempDir, "match.mp4"),
            ThumbnailPath = Path.Combine(_tempDir, "match.jpg"),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            DurationSeconds = 22.0,
            FileSizeBytes = 5_000_000,
            ClipType = ClipType.AutoHighlight,
            Metadata = new ClipMetadata
            {
                SessionId = "s1",
                ChampionName = "Jinx",
                Chapters = [new HighlightChapter("ch1", "擊殺 Lux", 0, 22.0)]
            },
            Events = [new TimelineEvent("e1", "session_clip", TimelineEventType.Kill, "擊殺 Lux", 14.0, DateTimeOffset.UtcNow)]
        };

        await _repo.InsertClipAsync(clip);

        var updatedMeta = new ClipMetadata
        {
            SessionId = "s1",
            ChampionName = "Jinx",
            Chapters =
            [
                new HighlightChapter("ch1", "擊殺 Lux", 0, 22.0),
                new HighlightChapter("ch2", "搶下巴龍", 22.0, 45.0)
            ]
        };

        var allEvents = new List<TimelineEvent>
        {
            new("e1", "session_clip", TimelineEventType.Kill, "擊殺 Lux", 14.0, DateTimeOffset.UtcNow),
            new("e2", "session_clip", TimelineEventType.Objective, "搶下巴龍", 36.5, DateTimeOffset.UtcNow)
        };

        await _repo.UpdateClipAfterSessionAppendAsync(
            "session_clip",
            "英雄聯盟 · Jinx 對局精華 (2 個片段)",
            clip.FilePath,
            clip.ThumbnailPath,
            45.0,
            10_500_000,
            updatedMeta,
            allEvents);

        var fetched = await _repo.GetClipByIdAsync("session_clip");
        Assert.NotNull(fetched);
        Assert.Equal(45.0, fetched.DurationSeconds);
        Assert.Equal(2, fetched.Events.Count);
        Assert.Equal(2, fetched.Metadata?.Chapters.Count);
        Assert.Equal(36.5, fetched.Events[1].OffsetSeconds);
    }

    [Fact]
    public async Task BatchDeleteRemovesMultipleSelectedClips()
    {
        for (var i = 1; i <= 3; i++)
        {
            await _repo.InsertClipAsync(new ClipRecord
            {
                Id = $"batch_{i}",
                GameId = "lol",
                GameName = "英雄聯盟",
                Title = $"Clip {i}",
                FilePath = Path.Combine(_tempDir, $"b{i}.mp4"),
                ThumbnailPath = string.Empty,
                CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(i),
                DurationSeconds = 30,
                FileSizeBytes = 1000,
                ClipType = ClipType.ManualReplay
            });
        }

        Assert.True(await _repo.DeleteClipAsync("batch_1"));
        Assert.True(await _repo.DeleteClipAsync("batch_3"));

        var remaining = await _repo.GetClipsAsync();
        Assert.Single(remaining);
        Assert.Equal("batch_2", remaining[0].Id);
    }

    [Fact]
    public async Task QuotaCleanerDeletesOldestUnfavoritedButProtectsFavorites()
    {
        // 3 clips of 1 GB each = 3 GB; quota = 2 GB
        for (var i = 1; i <= 3; i++)
        {
            var mp4 = Path.Combine(_tempDir, $"clip_{i}.mp4");
            File.WriteAllText(mp4, "dummy");
            await _repo.InsertClipAsync(new ClipRecord
            {
                Id = $"c{i}",
                GameId = "generic",
                GameName = "Game",
                Title = $"Clip {i}",
                FilePath = mp4,
                ThumbnailPath = string.Empty,
                CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10 + i),
                DurationSeconds = 60,
                FileSizeBytes = 1024L * 1024L * 1024L,
                ClipType = ClipType.ManualReplay,
                IsFavorite = i == 1 // Oldest clip is favorited!
            });
        }

        var cleaner = new StorageQuotaCleaner(_repo);
        var deleted = await cleaner.EnforceQuotaAsync(2.0);

        Assert.Contains("c2", deleted); // Oldest unfavorited deleted
        Assert.DoesNotContain("c1", deleted); // Favorited clip strictly preserved
        Assert.NotNull(await _repo.GetClipByIdAsync("c1"));
        Assert.Null(await _repo.GetClipByIdAsync("c2"));
    }

    [Fact]
    public async Task SoftDeleteRestoreAndExpirationWorkEndToEnd()
    {
        var now = DateTimeOffset.UtcNow;
        var mp4Expired = Path.Combine(_tempDir, "expired.mp4");
        var mp4Recent = Path.Combine(_tempDir, "recent.mp4");
        await File.WriteAllBytesAsync(mp4Expired, [1, 2]);
        await File.WriteAllBytesAsync(mp4Recent, [3, 4]);

        await _repo.InsertClipAsync(new ClipRecord
        {
            Id = "exp_1",
            GameId = "lol",
            GameName = "LoL",
            Title = "Expired Clip",
            FilePath = mp4Expired,
            FileSizeBytes = 2000
        });
        await _repo.InsertClipAsync(new ClipRecord
        {
            Id = "rec_1",
            GameId = "lol",
            GameName = "LoL",
            Title = "Recent Trash",
            FilePath = mp4Recent,
            FileSizeBytes = 2000
        });

        Assert.Equal(1, await _repo.SoftDeleteClipsBatchAsync(["exp_1"], now.AddDays(-10)));
        Assert.True(await _repo.SoftDeleteClipAsync("rec_1", now.AddDays(-2)));

        // Normal query excludes trashed clips; TrashOnly returns them
        Assert.Empty(await _repo.GetClipsAsync(new ClipQueryFilter { TrashOnly = false }));
        var trashed = await _repo.GetClipsAsync(new ClipQueryFilter { TrashOnly = true });
        Assert.Equal(2, trashed.Count);

        // Restore rec_1 moves it back to live clips
        Assert.True(await _repo.RestoreClipAsync("rec_1"));
        Assert.Single(await _repo.GetClipsAsync(new ClipQueryFilter { TrashOnly = false }));

        // Expired query returns only exp_1 when retention = 7 days
        var expired = await _repo.GetExpiredTrashedClipsAsync(now.AddDays(-7));
        var onlyExpired = Assert.Single(expired);
        Assert.Equal("exp_1", onlyExpired.Id);
    }

    [Fact]
    public async Task QuotaCleanerPurgesTrashedClipsBeforeLiveClips()
    {
        var oneGb = 1024L * 1024L * 1024L;
        await _repo.InsertClipAsync(new ClipRecord
        {
            Id = "live_old",
            GameId = "lol",
            GameName = "LoL",
            Title = "Live Clip",
            FilePath = Path.Combine(_tempDir, "live.mp4"),
            CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-5),
            FileSizeBytes = oneGb
        });
        await _repo.InsertClipAsync(new ClipRecord
        {
            Id = "trash_clip",
            GameId = "lol",
            GameName = "LoL",
            Title = "Trashed Clip",
            FilePath = Path.Combine(_tempDir, "trash.mp4"),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            FileSizeBytes = oneGb
        });
        await _repo.SoftDeleteClipAsync("trash_clip", DateTimeOffset.UtcNow.AddDays(-1));

        var cleaner = new StorageQuotaCleaner(_repo);
        var purged = await cleaner.EnforceQuotaAsync(1.2);

        Assert.Contains("trash_clip", purged);
        Assert.DoesNotContain("live_old", purged);
        Assert.NotNull(await _repo.GetClipByIdAsync("live_old"));
        Assert.Null(await _repo.GetClipByIdAsync("trash_clip"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
