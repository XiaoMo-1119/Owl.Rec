using Microsoft.Data.Sqlite;
using OwlRec.Core.Models;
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

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
