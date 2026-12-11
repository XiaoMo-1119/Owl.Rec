using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OwlRec.Core.Games;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;

namespace OwlRec.Core.Storage;

public sealed class SqliteClipRepository
{
    private readonly string _connectionString;

    public SqliteClipRepository(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS clips (
                id TEXT PRIMARY KEY,
                game_id TEXT NOT NULL,
                game_name TEXT NOT NULL,
                title TEXT NOT NULL,
                file_path TEXT NOT NULL,
                thumbnail_path TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                duration_seconds REAL NOT NULL,
                file_size_bytes INTEGER NOT NULL,
                clip_type TEXT NOT NULL,
                is_favorite INTEGER NOT NULL DEFAULT 0,
                metadata_json TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_clips_created ON clips(created_at_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_clips_game ON clips(game_id);

            CREATE TABLE IF NOT EXISTS timeline_events (
                id TEXT PRIMARY KEY,
                clip_id TEXT NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
                event_type TEXT NOT NULL,
                label TEXT NOT NULL,
                offset_seconds REAL NOT NULL,
                timestamp_utc TEXT NOT NULL,
                game_time_seconds REAL NULL,
                tft_owned_upgrade_json TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_events_clip ON timeline_events(clip_id, offset_seconds);

            CREATE TABLE IF NOT EXISTS tft_augment_reviews (
                clip_id TEXT PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
                result_json TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS tft_wave_goals (
                clip_id TEXT NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
                start_ms INTEGER NOT NULL,
                goals_json TEXT NOT NULL,
                PRIMARY KEY (clip_id, start_ms)
            );

            -- Private native linkage. Not joined into the serialized clips or review read models.
            CREATE TABLE IF NOT EXISTS tft_local_match_links (
                clip_id TEXT PRIMARY KEY REFERENCES clips(id) ON DELETE CASCADE,
                riot_game_id INTEGER NOT NULL CHECK(riot_game_id > 0),
                queue_id INTEGER NOT NULL CHECK(queue_id > 0),
                platform TEXT NULL,
                set_number INTEGER NULL CHECK(set_number IS NULL OR set_number > 0),
                confirmed_from_stats INTEGER NOT NULL CHECK(confirmed_from_stats IN (0, 1))
            );
            """;
        cmd.ExecuteNonQuery();

        EnsureColumnExists(conn, "tft_augment_reviews", "pending_scope", "TEXT NULL");
        EnsureColumnExists(conn, "timeline_events", "game_time_seconds", "REAL NULL");
        EnsureColumnExists(conn, "timeline_events", "tft_owned_upgrade_json", "TEXT NULL");
        EnsureColumnExists(conn, "clips", "deleted_at_utc", "TEXT NULL");
    }

    public async Task<int> MigrateClipPathsPrefixAsync(
        string oldRootDir,
        string newRootDir,
        CancellationToken ct = default)
    {
        var oldNorm = oldRootDir.Trim().TrimEnd('\\', '/');
        var newNorm = newRootDir.Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(oldNorm) || string.IsNullOrEmpty(newNorm) ||
            string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var oldPrefix = oldNorm + Path.DirectorySeparatorChar;
        var updated = 0;

        await using var conn = OpenConnection();
        await using var selectCmd = conn.CreateCommand();
        selectCmd.CommandText = "SELECT id, file_path FROM clips;";

        var rewrites = new List<(string Id, string NewPath)>();
        await using (var reader = await selectCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetString(0);
                var currentPath = reader.GetString(1);
                if (!currentPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                var rel = currentPath[oldPrefix.Length..];
                var candidate = Path.Combine(newNorm, rel);
                if (!File.Exists(currentPath) && File.Exists(candidate))
                {
                    rewrites.Add((id, candidate));
                }
            }
        }

        if (rewrites.Count == 0) return 0;

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var (id, newPath) in rewrites)
        {
            await using var updateCmd = conn.CreateCommand();
            updateCmd.Transaction = tx;
            updateCmd.CommandText = "UPDATE clips SET file_path = $path WHERE id = $id;";
            updateCmd.Parameters.AddWithValue("$path", newPath);
            updateCmd.Parameters.AddWithValue("$id", id);
            updated += await updateCmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return updated;
    }

    public async Task<int> RewriteClipPathsAsync(
        IReadOnlyDictionary<string, string> exactPathMap,
        string oldRootDir,
        string newRootDir,
        CancellationToken ct = default)
    {
        var oldNorm = oldRootDir.Trim().TrimEnd('\\', '/');
        var newNorm = newRootDir.Trim().TrimEnd('\\', '/');
        var oldPrefix = string.IsNullOrEmpty(oldNorm) ? string.Empty : oldNorm + Path.DirectorySeparatorChar;
        var hasPrefixFallback = !string.IsNullOrEmpty(oldNorm) &&
                                !string.IsNullOrEmpty(newNorm) &&
                                !string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase);

        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in exactPathMap)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
            {
                lookup[kvp.Key] = kvp.Value;
            }
        }

        await using var conn = OpenConnection();
        await using var selectCmd = conn.CreateCommand();
        selectCmd.CommandText = "SELECT id, file_path FROM clips;";

        var rewrites = new List<(string Id, string NewPath)>();
        await using (var reader = await selectCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetString(0);
                var currentPath = reader.GetString(1);
                if (lookup.TryGetValue(currentPath, out var mapped) && File.Exists(mapped))
                {
                    if (!string.Equals(currentPath, mapped, StringComparison.OrdinalIgnoreCase))
                    {
                        rewrites.Add((id, mapped));
                    }
                    continue;
                }

                if (hasPrefixFallback && currentPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var rel = currentPath[oldPrefix.Length..];
                    var candidate = Path.Combine(newNorm, rel);
                    if (!File.Exists(currentPath) && File.Exists(candidate))
                    {
                        rewrites.Add((id, candidate));
                    }
                }
            }
        }

        if (rewrites.Count == 0) return 0;

        var updated = 0;
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var (id, newPath) in rewrites)
        {
            await using var updateCmd = conn.CreateCommand();
            updateCmd.Transaction = tx;
            updateCmd.CommandText = "UPDATE clips SET file_path = $path WHERE id = $id;";
            updateCmd.Parameters.AddWithValue("$path", newPath);
            updateCmd.Parameters.AddWithValue("$id", id);
            updated += await updateCmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return updated;
    }

    private static void EnsureColumnExists(SqliteConnection conn, string table, string column, string definition)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alterCmd.ExecuteNonQuery();
    }

    public async Task InsertClipAsync(ClipRecord clip, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO clips (
                    id, game_id, game_name, title, file_path, thumbnail_path,
                    created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc
                ) VALUES (
                    $id, $gameId, $gameName, $title, $filePath, $thumbPath,
                    $createdAt, $duration, $size, $clipType, $fav, $meta, $deletedAt
                );
                """;
            cmd.Parameters.AddWithValue("$id", clip.Id);
            cmd.Parameters.AddWithValue("$gameId", clip.GameId);
            cmd.Parameters.AddWithValue("$gameName", clip.GameName);
            cmd.Parameters.AddWithValue("$title", clip.Title);
            cmd.Parameters.AddWithValue("$filePath", clip.FilePath);
            cmd.Parameters.AddWithValue("$thumbPath", clip.ThumbnailPath);
            cmd.Parameters.AddWithValue("$createdAt", clip.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$duration", clip.DurationSeconds);
            cmd.Parameters.AddWithValue("$size", clip.FileSizeBytes);
            cmd.Parameters.AddWithValue("$clipType", clip.ClipType.ToString());
            cmd.Parameters.AddWithValue("$fav", clip.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$meta", clip.Metadata is null
                ? DBNull.Value
                : JsonSerializer.Serialize(clip.Metadata, OwlJsonOptions.Default));
            cmd.Parameters.AddWithValue("$deletedAt", clip.DeletedAtUtc.HasValue
                ? clip.DeletedAtUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var ev in clip.Events)
        {
            await InsertEventInternalAsync(conn, tx, clip.Id, ev, ct);
        }

        await tx.CommitAsync(ct);
    }

    internal async Task SaveTftLocalMatchLinksAsync(IReadOnlyList<string> clipIds, TftLocalMatchLink link,
        CancellationToken ct = default)
    {
        // No platform is authoritative in the observed standalone payload. Do not
        // accept an inferred shard or persist an official ID until it is verified.
        if (clipIds.Count == 0 || link is not { GameId: > 0, QueueId: > 0, Platform: null } ||
            link.SetNumber is <= 0 || !link.ConfirmedFromStats && link.SetNumber is not null)
            return;

        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO tft_local_match_links(clip_id, riot_game_id, queue_id, set_number, confirmed_from_stats)
            SELECT id, $gameId, $queue, $set, $confirmed FROM clips
            WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL
              AND clip_type IN ('AutoHighlight', 'FullMatch', 'ManualReplay');
            """;
        cmd.Parameters.AddWithValue("$gameId", link.GameId);
        cmd.Parameters.AddWithValue("$queue", link.QueueId);
        cmd.Parameters.AddWithValue("$set", (object?)link.SetNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$confirmed", link.ConfirmedFromStats ? 1 : 0);
        var idParam = cmd.Parameters.Add("$id", SqliteType.Text);
        foreach (var id in clipIds)
        {
            idParam.Value = id;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    internal async Task<IReadOnlyList<string>> SaveTftQueueModeAsync(IReadOnlyList<string> clipIds, DateTimeOffset start,
        string mode, CancellationToken ct = default)
    {
        if (clipIds.Count == 0 || TftQueueMode.Known(mode) is null) return [];
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE clips SET metadata_json = json_set(metadata_json, '$.tftQueueMode', $mode)
            WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL
              AND clip_type IN ('AutoHighlight', 'FullMatch', 'ManualReplay')
              AND json_extract(metadata_json, '$.matchStartedAtUtc') = $start
              AND json_extract(metadata_json, '$.tftQueueMode') IS NULL;
            """;
        cmd.Parameters.AddWithValue("$start", JsonSerializer.Serialize(start, OwlJsonOptions.Default).Trim('"'));
        cmd.Parameters.AddWithValue("$mode", mode);
        var idParam = cmd.Parameters.Add("$id", SqliteType.Text);
        var updated = new List<string>();
        foreach (var id in clipIds)
        {
            idParam.Value = id;
            if (await cmd.ExecuteNonQueryAsync(ct) != 0) updated.Add(id);
        }
        await tx.CommitAsync(ct);
        return updated;
    }

    internal async Task<IReadOnlyList<string>> SaveLateTftFinalBoardAsync(IReadOnlyList<string> clipIds, TftLateFinalBoard evidence,
        CancellationToken ct = default)
    {
        if (clipIds.Count == 0 || evidence.Board.Units.Count == 0 ||
            evidence.Link is not { GameId: > 0, QueueId: > 0, Platform: null, ConfirmedFromStats: true } link ||
            link.SetNumber is <= 0)
            return [];

        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        await using var update = conn.CreateCommand();
        update.Transaction = tx;
        update.CommandText = """
            UPDATE clips AS c SET metadata_json = json_set(metadata_json, '$.tftFinalBoard', json($board))
            WHERE c.id = $id AND c.game_id = 'tft' AND c.deleted_at_utc IS NULL
              AND c.clip_type IN ('AutoHighlight', 'FullMatch', 'ManualReplay')
              AND json_extract(metadata_json, '$.matchStartedAtUtc') = $start
              AND coalesce(json_array_length(metadata_json, '$.tftFinalBoard.units'), 0) = 0
              AND NOT EXISTS (SELECT 1 FROM tft_local_match_links AS m WHERE m.clip_id = c.id
                  AND (m.riot_game_id <> $game OR m.queue_id <> $queue
                       OR ($set IS NOT NULL AND m.set_number IS NOT NULL AND m.set_number <> $set)));
            """;
        update.Parameters.AddWithValue("$start", JsonSerializer.Serialize(evidence.StartedAtUtc, OwlJsonOptions.Default).Trim('"'));
        update.Parameters.AddWithValue("$board", JsonSerializer.Serialize(evidence.Board, OwlJsonOptions.Default));
        update.Parameters.AddWithValue("$game", link.GameId);
        update.Parameters.AddWithValue("$queue", link.QueueId);
        update.Parameters.AddWithValue("$set", (object?)link.SetNumber ?? DBNull.Value);
        var updateId = update.Parameters.Add("$id", SqliteType.Text);

        await using var confirm = conn.CreateCommand();
        confirm.Transaction = tx;
        confirm.CommandText = """
            INSERT INTO tft_local_match_links (clip_id, riot_game_id, queue_id, set_number, confirmed_from_stats)
            VALUES ($id, $game, $queue, $set, 1)
            ON CONFLICT(clip_id) DO UPDATE SET confirmed_from_stats = 1,
                set_number = coalesce(tft_local_match_links.set_number, excluded.set_number);
            """;
        confirm.Parameters.AddWithValue("$game", link.GameId);
        confirm.Parameters.AddWithValue("$queue", link.QueueId);
        confirm.Parameters.AddWithValue("$set", (object?)link.SetNumber ?? DBNull.Value);
        var confirmId = confirm.Parameters.Add("$id", SqliteType.Text);
        var updated = new List<string>();
        foreach (var id in clipIds)
        {
            updateId.Value = id;
            if (await update.ExecuteNonQueryAsync(ct) == 0) continue;
            confirmId.Value = id;
            await confirm.ExecuteNonQueryAsync(ct);
            updated.Add(id);
        }
        await tx.CommitAsync(ct);
        return updated;
    }

    internal async Task<TftLocalMatchLink?> GetTftLocalMatchLinkAsync(string clipId, CancellationToken ct = default,
        bool includeProvisional = false)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.riot_game_id, m.queue_id, m.platform, m.set_number, m.confirmed_from_stats FROM tft_local_match_links AS m
            JOIN clips AS c ON c.id = m.clip_id
            WHERE m.clip_id = $id AND c.game_id = 'tft' AND c.deleted_at_utc IS NULL
              AND (m.confirmed_from_stats = 1 OR $includeProvisional = 1)
              AND c.clip_type IN ('AutoHighlight', 'FullMatch', 'ManualReplay');
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$includeProvisional", includeProvisional ? 1 : 0);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new TftLocalMatchLink(reader.GetInt64(0), reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.GetInt32(4) == 1) : null;
    }

    // Single indexed projection for saved Helper evidence. Nothing but the
    // sanitized category is materialized in the public clip record.
    private const string ConfirmedTftQueueColumn = """
        (SELECT m.queue_id FROM tft_local_match_links AS m
         WHERE m.clip_id = clips.id AND m.confirmed_from_stats = 1
           AND clips.game_id = 'tft' AND clips.clip_type IN ('AutoHighlight', 'FullMatch', 'ManualReplay'))
        """;

    public async Task<List<ClipRecord>> GetClipsAsync(ClipQueryFilter? filter = null, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        var conditions = new List<string>();
        await using var cmd = conn.CreateCommand();

        if (filter?.TrashOnly == true)
        {
            conditions.Add("deleted_at_utc IS NOT NULL");
        }
        else
        {
            conditions.Add("deleted_at_utc IS NULL");
        }

        if (!string.IsNullOrWhiteSpace(filter?.GameId) && filter.GameId != "all")
        {
            if (filter.GameId == "other")
            {
                conditions.Add("game_id NOT IN ('lol', 'darktide')");
            }
            else
            {
                conditions.Add("game_id = $gameId");
                cmd.Parameters.AddWithValue("$gameId", filter.GameId);
            }
        }

        if (filter?.ClipType is not null)
        {
            conditions.Add("clip_type = $clipType");
            cmd.Parameters.AddWithValue("$clipType", filter.ClipType.Value.ToString());
        }

        if (filter?.FavoritesOnly == true)
        {
            conditions.Add("is_favorite = 1");
        }

        if (!string.IsNullOrWhiteSpace(filter?.Search))
        {
            conditions.Add("(title LIKE $search OR game_name LIKE $search OR IFNULL(metadata_json, '') LIKE $search)");
            cmd.Parameters.AddWithValue("$search", $"%{filter.Search.Trim()}%");
        }

        var where = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
        var orderBy = filter?.TrashOnly == true ? "deleted_at_utc DESC, created_at_utc DESC" : "created_at_utc DESC";
        cmd.CommandText = $"""
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc,
                   {ConfirmedTftQueueColumn}
            FROM clips
            {where}
            ORDER BY {orderBy};
            """;

        var clips = new List<ClipRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            clips.Add(ReadClipRow(reader));
        }

        if (clips.Count > 0)
        {
            var eventsByClip = await LoadEventsForClipsAsync(conn, clips.Select(c => c.Id).ToList(), ct);
            foreach (var clip in clips)
            {
                if (eventsByClip.TryGetValue(clip.Id, out var events))
                {
                    clip.Events = events;
                }
            }
        }

        return clips;
    }

    public async Task<Dictionary<long, TftWaveGoal[]>> GetWaveGoalsAsync(string clipId)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT start_ms, goals_json FROM tft_wave_goals WHERE clip_id = $id;";
        cmd.Parameters.AddWithValue("$id", clipId);
        var result = new Dictionary<long, TftWaveGoal[]>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetInt64(0)] = JsonSerializer.Deserialize<TftWaveGoal[]>(reader.GetString(1), OwlJsonOptions.Default) ?? [];
        return result;
    }

    // Mirror shopWaves in the UI. A pair of real inputs alone must not turn a
    // narrow rescan into a scan of unrelated rounds or the entire recording.
    private static IEnumerable<(double Start, double End)> ShopWaves(IReadOnlyList<TftShopDraw> draws)
    {
        TftShopDraw? first = null, last = null;
        var count = 0;
        foreach (var d in draws.OrderBy(d => d.Input))
        {
            if (!double.IsFinite(d.Input) || d.Input < 0 || !double.IsFinite(d.Seen) || d.Seen < d.Input ||
                string.IsNullOrWhiteSpace(d.Stage) || d.Slots is null || last?.Input == d.Input) continue;
            if (last == null || d.Segment != last.Segment || d.Stage != last.Stage ||
                d.Level != last.Level || d.Input - last.Input > 8)
            {
                if (count >= 3) yield return (first!.Input, last!.Input);
                first = d;
                count = 0;
            }
            count++;
            last = d;
        }
        if (count >= 3) yield return (first!.Input, last!.Input);
    }

    internal async Task<bool> SetWaveGoalsAsync(string clipId, long startMs, TftWaveGoal[] goals)
    {
        if (startMs < 0 || goals.Length > 5 || goals.Any(g => g is null || g.Stars is not (2 or 3) ||
            g.Owned < 0 || g.Owned >= (g.Stars == 2 ? 3 : 9) || string.IsNullOrWhiteSpace(g.ChampionId) ||
            g.ChampionId.Length > 160) || goals.Select(g => g.ChampionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != goals.Length)
            return false;
        var (review, version) = await LoadTftReviewVersionAsync(clipId);
        if (review?.State != "Ready" || review.ShopLuck is not { Draws: { } draws } luck || version is null ||
            !ShopWaves(draws).Any(w => (long)Math.Floor(w.Start * 1000 + .5) == startMs) ||
            goals.Any(g => !luck.Targets.Any(t => t.ChampionId == g.ChampionId))) return false;
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tft_wave_goals (clip_id,start_ms,goals_json)
            SELECT c.id,$ms,$json FROM clips c JOIN tft_augment_reviews r ON r.clip_id=c.id
            WHERE c.id=$id AND c.game_id='tft' AND c.deleted_at_utc IS NULL
              AND r.result_json=$version AND r.pending_scope IS NULL
            ON CONFLICT(clip_id,start_ms) DO UPDATE SET goals_json=excluded.goals_json;
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$ms", startMs);
        cmd.Parameters.AddWithValue("$version", version);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(goals, OwlJsonOptions.Default));
        return await cmd.ExecuteNonQueryAsync() == 1;
    }

    internal async Task QueueTftAugmentReviewAsync(string clipId, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO tft_augment_reviews (clip_id)
            SELECT id FROM clips WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<bool> RequeueTftAugmentReviewAsync(string clipId, CancellationToken ct = default, TftReviewScope? scope = null)
    {
        string? version = null;
        if (scope?.WaveStart != null || scope?.WaveEnd != null)
        {
            if (scope is not { IncludeAugments: false, IncludeShop: true, IncludeTraits: false,
                WaveStart: double start, WaveEnd: double end }) return false;
            var (review, json) = await LoadTftReviewVersionAsync(clipId);
            if (review is not { State: "Ready", ShopLuck.Draws: { } draws } || json == null ||
                !ShopWaves(draws).Contains((start, end))) return false;
            version = json;
        }
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tft_augment_reviews (clip_id, pending_scope)
            SELECT id, $scope FROM clips WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL
                AND ($version IS NULL OR EXISTS (
                    SELECT 1 FROM tft_augment_reviews WHERE clip_id = $id AND result_json = $version))
            ON CONFLICT(clip_id) DO UPDATE SET pending_scope = $scope
            WHERE result_json IS NOT NULL AND pending_scope IS NULL;
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$version", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$scope", JsonSerializer.Serialize(scope ?? TftReviewScope.All, OwlJsonOptions.Default));
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    internal async Task<(TftReviewScope? Scope, TftAugmentReview? Previous)> LoadTftRescanAsync(string clipId, CancellationToken ct)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT pending_scope, result_json FROM tft_augment_reviews WHERE clip_id = $id AND pending_scope IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", clipId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return (null, null);
        var scope = JsonSerializer.Deserialize<TftReviewScope>(reader.GetString(0), OwlJsonOptions.Default);
        // A damaged old result must not block this clip and every job behind it.
        TftAugmentReview? previous = null;
        if (!reader.IsDBNull(1))
        {
            try { previous = JsonSerializer.Deserialize<TftAugmentReview>(reader.GetString(1), OwlJsonOptions.Default); }
            catch (JsonException) { return (TftReviewScope.All, null); }
        }
        return (scope, previous);
    }

    internal async Task<string?> NextTftAugmentReviewAsync(CancellationToken ct)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.clip_id FROM tft_augment_reviews r JOIN clips c ON c.id = r.clip_id
            WHERE (r.result_json IS NULL OR r.pending_scope IS NOT NULL) AND c.deleted_at_utc IS NULL
            ORDER BY c.created_at_utc LIMIT 1;
            """;
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    internal async Task SaveTftAugmentReviewAsync(string clipId, TftAugmentReview result, CancellationToken ct)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tft_augment_reviews SET result_json = $json, pending_scope = NULL WHERE clip_id = $id;";
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(result, OwlJsonOptions.Default));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<(TftAugmentReview? Review, string? Version)> LoadTftReviewVersionAsync(string clipId)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT result_json, pending_scope IS NOT NULL FROM tft_augment_reviews WHERE clip_id = $id;";
        cmd.Parameters.AddWithValue("$id", clipId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return (null, null);
        if (reader.IsDBNull(0)) return (new TftAugmentReview("Queued", []), null);
        var json = reader.GetString(0);
        var review = JsonSerializer.Deserialize<TftAugmentReview>(json, OwlJsonOptions.Default);
        if (reader.GetBoolean(1))
            return ((review ?? new TftAugmentReview("Queued", [])) with { State = "Queued", RescanFailed = false }, null);
        return (review, json);
    }

    internal async Task<bool> TrySaveRefreshedTftCompsAsync(string clipId, TftAugmentReview result, string expectedVersion,
        CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tft_augment_reviews SET result_json = $json WHERE clip_id = $id AND pending_scope IS NULL AND result_json = $expected
            AND EXISTS (SELECT 1 FROM clips WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL);
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$expected", expectedVersion);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(result, OwlJsonOptions.Default));
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public const int TftLibraryTraitsBatchLimit = 100;

    internal async Task<IReadOnlyList<(int, string)>> GetRecentTftReferenceScopesAsync(CancellationToken ct)
    {
        // Do not open any recording or contact Riot. Read only metadata for a bounded recent
        // window, and send the feed no player, account, clip ID, or match ID.
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            WITH recent AS MATERIALIZED (
                SELECT metadata_json AS m FROM clips WHERE game_id = 'tft' AND deleted_at_utc IS NULL
                ORDER BY created_at_utc DESC LIMIT 48
            )
            SELECT CASE WHEN json_valid(m) AND length(m)<=65536 THEN json_extract(m,'$.tftFinalBoard.setNumber') END,
                   CASE WHEN json_valid(m) AND length(m)<=65536 THEN json_extract(m,'$.tftFinalBoard.gamePatch') END FROM recent
            """;
        var scopes = new List<(int, string)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (scopes.Count < 4 && await reader.ReadAsync(ct))
            if (reader.GetValue(0) is long n and >= 1 and <= 999 && reader.GetValue(1) is string patch &&
                Services.TftReferenceProtocol.IsScope((int)n, patch) && !scopes.Contains(((int)n, patch)))
                scopes.Add(((int)n, patch));
        return scopes;
    }

    internal async Task<string[]> GetRecentTftBoardItemIdsAsync(CancellationToken ct) =>
        (await GetRecentTftBoardArtIdsAsync(ct)).Items;

    internal async Task<(string[] Champions, string[] Items)> GetRecentTftBoardArtIdsAsync(CancellationToken ct, string? onlyClipId = null)
    {
        // Limit the upgrade backfill to recent, intact TFT clips; never load video or event data.
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT board FROM (
                SELECT id, created_at_utc,
                       CASE WHEN length(metadata_json) <= 65536 AND json_valid(metadata_json)
                            THEN json_extract(metadata_json, '$.tftFinalBoard') END AS board
                FROM clips WHERE game_id = 'tft' AND deleted_at_utc IS NULL AND ($clip = '' OR id = $clip)
            ) WHERE board IS NOT NULL ORDER BY created_at_utc DESC LIMIT 48;
            """;
        cmd.Parameters.AddWithValue("$clip", onlyClipId ?? "");
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        var championIds = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<string>();
        var champions = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            try
            {
                if (JsonSerializer.Deserialize<TftFinalBoard>(reader.GetString(0), OwlJsonOptions.Default) is not { Units: not null } board)
                    continue;
                foreach (var id in TftAugmentCatalog.TrustedSet19BoardChampionIds(board))
                    if (champions.Count < 64 && championIds.Add(id)) champions.Add(id);
                foreach (var id in TftAugmentCatalog.TrustedSet19BoardItemIds(board))
                {
                    if (items.Count < 64 && itemIds.Add(id)) items.Add(id);
                }
                if (items.Count == 64 && champions.Count == 64) break;
            }
            catch (JsonException) { } // Skip one malformed archived clip.
        }
        return (champions.ToArray(), items.ToArray());
    }

    internal async Task<Dictionary<string, (TftFinalBoard Board, double Duration)>> GetTftLibraryFinalBoardsAsync(
        IReadOnlyList<string> clipIds, CancellationToken ct)
    {
        var result = new Dictionary<string, (TftFinalBoard, double)>(StringComparer.Ordinal);
        if (clipIds.Count is 0 or > TftLibraryTraitsBatchLimit) return result;
        var ids = clipIds.Where(id => id is { Length: <= 128 } && !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return result;

        // Read only the verified board stored on this clip; a missing/queued
        // analysis row must never block the library from using it.
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, duration_seconds,
                CASE WHEN length(metadata_json) <= 4194304 AND json_valid(metadata_json)
                     THEN json_extract(metadata_json, '$.tftFinalBoard') END
            FROM clips
            WHERE game_id = 'tft' AND deleted_at_utc IS NULL AND id IN (SELECT value FROM json_each($ids));
            """;
        cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (reader.IsDBNull(2)) continue;
            var boardJson = reader.GetString(2);
            if (boardJson.Length > 65_536) continue;
            try
            {
                if (JsonSerializer.Deserialize<TftFinalBoard>(boardJson, OwlJsonOptions.Default)
                    is { Units: { Count: > 0 and <= 40 } } board && board.Units.All(unit => unit is
                    { ChampionId: { Length: > 0 and <= 160 } } && (unit.ItemIds?.All(item => item is { Length: > 0 and <= 160 }) ?? true)))
                    result.Add(reader.GetString(0), (board, reader.GetDouble(1)));
            }
            catch (JsonException) { } // Ignore a malformed entry, not the batch.
        }
        return result;
    }

    public Task<IReadOnlyDictionary<string, TftFinalTrait[]>> GetCachedTftLibraryTraitsAsync(
        IReadOnlyList<string> clipIds, CancellationToken ct = default) =>
        ReadCachedTftLibraryTraitsAsync(clipIds, includeDetails: false, ct);

    internal async Task<IReadOnlyList<TftFinalTrait>> GetCachedTftLibraryTraitDetailsAsync(string clipId, CancellationToken ct) =>
        (await ReadCachedTftLibraryTraitsAsync([clipId], includeDetails: true, ct)).GetValueOrDefault(clipId) ?? [];

    private async Task<IReadOnlyDictionary<string, TftFinalTrait[]>> ReadCachedTftLibraryTraitsAsync(
        IReadOnlyList<string> clipIds, bool includeDetails, CancellationToken ct)
    {
        var result = new Dictionary<string, TftFinalTrait[]>(StringComparer.Ordinal);
        if (clipIds.Count is 0 or > TftLibraryTraitsBatchLimit) return result;
        var ids = clipIds.Where(id => id is { Length: <= 128 } && !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return result;

        // Project only saved final-trait JSON, not full reviews, media, metadata, or events.
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id,
                CASE WHEN length(r.result_json) <= 8388608 AND json_valid(r.result_json)
                     THEN CASE WHEN json_extract(r.result_json, '$.state') = 'Ready'
                               THEN json_extract(r.result_json, '$.finalTraits') END
                END
            FROM clips c JOIN tft_augment_reviews r ON r.clip_id = c.id
            WHERE c.game_id = 'tft' AND c.deleted_at_utc IS NULL AND c.id IN (SELECT value FROM json_each($ids));
            """;
        cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (reader.IsDBNull(1)) continue;
            var json = reader.GetString(1);
            if (json.Length > 65_536) continue;
            try
            {
                var items = JsonSerializer.Deserialize<TftFinalTrait[]>(json, OwlJsonOptions.Default) ?? [];
                // Keep verified roster-derived rows distinct from measured sidebar rows.
                // Legacy mixed/hidden estimates still do not belong in the Library.
                var visible = items.Where(t => (t is { Source: "left_bar", Count: >= 1 and <= 15 } ||
                        t is not null && HostTraitEvidence.IsBoardTrait(t)) && t.ActiveStyle is >= 0 and <= 4 &&
                        t.ApiName is { Length: > 0 and <= 160 } && t.Name is { Length: > 0 and <= 160 } &&
                        double.IsFinite(t.OffsetSeconds) && t.OffsetSeconds >= 0)
                    .DistinctBy(t => t.ApiName, StringComparer.OrdinalIgnoreCase).Take(32)
                    .Select(t =>
                    {
                        var row = new TftFinalTrait(t.ApiName, t.Name, t.Count, t.ActiveStyle,
                            includeDetails ? t.NextBreakpoint : null, t.OffsetSeconds, t.Source,
                            TftAugmentCatalog.IsSafeArtFile(t.IconFile) ? t.IconFile : null);
                        return includeDetails ? row with
                        {
                            Breakpoints = t.Breakpoints is { Count: <= 16 } ? t.Breakpoints : null,
                            Description = t.Description is { Length: > 0 and <= 4096 } ? t.Description : null,
                            DescriptionLocale = t.DescriptionLocale is { Length: <= 16 } ? t.DescriptionLocale : null,
                            DescriptionSource = t.DescriptionSource is { Length: <= 128 } ? t.DescriptionSource : null,
                            DescriptionVersion = t.DescriptionVersion is { Length: <= 128 } ? t.DescriptionVersion : null
                        } : row;
                    })
                    .ToArray();
                if (visible.Length > 0) result.Add(reader.GetString(0), visible);
            }
            catch (JsonException)
            {
                // A malformed cached row must not hide the other visible rows or trigger an analysis.
            }
        }
        return result;
    }

    public async Task<TftAugmentReview?> GetTftAugmentReviewAsync(string clipId) =>
        (await LoadTftReviewVersionAsync(clipId)).Review;

    public async Task<ClipRecord?> GetClipByIdAsync(string clipId, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc,
                   {ConfirmedTftQueueColumn}
            FROM clips
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", clipId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var clip = ReadClipRow(reader);
        var eventsByClip = await LoadEventsForClipsAsync(conn, [clip.Id], ct);
        if (eventsByClip.TryGetValue(clip.Id, out var events))
        {
            clip.Events = events;
        }

        return clip;
    }

    public async Task UpdateClipTitleAsync(string clipId, string newTitle, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        // A deliberate title edit owns the title even if the user typed the same
        // text as the recorder's default. Mark ownership atomically with the text.
        cmd.CommandText = """
            UPDATE clips SET title = $title,
                metadata_json = CASE
                    WHEN game_id = 'tft' AND metadata_json IS NULL THEN json_set('{}', '$.tftTitleManuallyEdited', json('true'))
                    WHEN game_id = 'tft' AND json_valid(metadata_json) THEN
                        CASE WHEN json_type(metadata_json) = 'object'
                            THEN json_set(metadata_json, '$.tftTitleManuallyEdited', json('true')) ELSE metadata_json END
                    ELSE metadata_json END
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$title", newTitle.Trim());
        cmd.Parameters.AddWithValue("$id", clipId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetFavoriteAsync(string clipId, bool isFavorite, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET is_favorite = $fav WHERE id = $id;";
        cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", clipId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> SetFavoriteBatchAsync(IEnumerable<string> clipIds, bool isFavorite, CancellationToken ct = default)
    {
        var ids = clipIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0) return 0;

        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        var updated = 0;

        foreach (var id in ids)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE clips SET is_favorite = $fav WHERE id = $id;";
            cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            updated += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return updated;
    }

    public async Task UpdateClipMetadataAsync(string clipId, ClipMetadata metadata, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET metadata_json = $meta WHERE id = $id;";
        cmd.Parameters.AddWithValue("$meta", JsonSerializer.Serialize(metadata, OwlJsonOptions.Default));
        cmd.Parameters.AddWithValue("$id", clipId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateClipTitleAndMetadataAsync(string clipId, string title, ClipMetadata metadata, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE clips SET title = CASE WHEN game_id = 'tft'
                AND json_extract(metadata_json, '$.tftTitleManuallyEdited') = 1 THEN title ELSE $title END,
                metadata_json = CASE WHEN game_id = 'tft' AND json_extract(metadata_json, '$.tftTitleManuallyEdited') = 1
                THEN json_set($meta, '$.tftTitleManuallyEdited', json('true')) ELSE $meta END
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$title", title.Trim());
        cmd.Parameters.AddWithValue("$meta", JsonSerializer.Serialize(metadata, OwlJsonOptions.Default));
        cmd.Parameters.AddWithValue("$id", clipId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<bool> TryUpdateTftAutoTitleAsync(string clipId, string expectedTitle,
        string? expectedAutoTitle, string proposedTitle, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        // CAS preserves a concurrent manual edit/deletion, and json_set keeps
        // other metadata even if it changed after the title eligibility check.
        cmd.CommandText = """
            UPDATE clips
            SET title = $proposed, metadata_json = json_set(COALESCE(metadata_json, '{}'), '$.tftAutoCompTitle', $proposed)
            WHERE id = $id AND game_id = 'tft' AND deleted_at_utc IS NULL AND title = $expected COLLATE BINARY
                AND NOT EXISTS (SELECT 1 FROM tft_augment_reviews WHERE clip_id = $id AND pending_scope IS NOT NULL)
                AND CASE
                    WHEN metadata_json IS NULL THEN $expectedAuto IS NULL
                    WHEN json_valid(metadata_json) THEN json_type(metadata_json) = 'object'
                        AND json_extract(metadata_json, '$.tftAutoCompTitle') IS $expectedAuto
                        AND json_extract(metadata_json, '$.tftTitleManuallyEdited') IS NOT 1
                    ELSE 0 END;
            """;
        cmd.Parameters.AddWithValue("$id", clipId);
        cmd.Parameters.AddWithValue("$expected", expectedTitle);
        cmd.Parameters.AddWithValue("$expectedAuto", (object?)expectedAutoTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$proposed", proposedTitle.Trim());
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    internal async Task<bool> AttachLibraryThumbnailAsync(ClipRecord source, string generated, CancellationToken ct)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET thumbnail_path=$new WHERE id=$id AND file_path=$file AND thumbnail_path=$old;";
        cmd.Parameters.AddWithValue("$new", generated);
        cmd.Parameters.AddWithValue("$id", source.Id);
        cmd.Parameters.AddWithValue("$file", source.FilePath);
        cmd.Parameters.AddWithValue("$old", source.ThumbnailPath);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task UpdateClipAfterSessionAppendAsync(
        string clipId,
        string title,
        string filePath,
        string thumbnailPath,
        double durationSeconds,
        long fileSizeBytes,
        ClipMetadata metadata,
        IReadOnlyList<TimelineEvent> allEvents,
        CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE clips
                SET title = CASE WHEN game_id = 'tft' AND json_extract(metadata_json, '$.tftTitleManuallyEdited') = 1
                        THEN title ELSE $title END,
                    file_path = $filePath,
                    thumbnail_path = $thumbPath,
                    duration_seconds = $duration,
                    file_size_bytes = $size,
                    metadata_json = CASE WHEN game_id = 'tft' AND json_extract(metadata_json, '$.tftTitleManuallyEdited') = 1
                        THEN json_set($meta, '$.tftTitleManuallyEdited', json('true')) ELSE $meta END
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.Parameters.AddWithValue("$title", title.Trim());
            cmd.Parameters.AddWithValue("$filePath", filePath);
            cmd.Parameters.AddWithValue("$thumbPath", thumbnailPath);
            cmd.Parameters.AddWithValue("$duration", durationSeconds);
            cmd.Parameters.AddWithValue("$size", fileSizeBytes);
            cmd.Parameters.AddWithValue("$meta", JsonSerializer.Serialize(metadata, OwlJsonOptions.Default));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM timeline_events WHERE clip_id = $clipId;";
            delCmd.Parameters.AddWithValue("$clipId", clipId);
            await delCmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var ev in allEvents)
        {
            await InsertEventInternalAsync(conn, tx, clipId, ev, ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task AddEventsAsync(string clipId, IEnumerable<TimelineEvent> events, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var ev in events)
        {
            await InsertEventInternalAsync(conn, tx, clipId, ev, ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeleteClipAsync(string clipId, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clips WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", clipId);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        return affected > 0;
    }

    public async Task<bool> DeleteTrashedClipIfStillTrashedAsync(string clipId, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clips WHERE id = $id AND deleted_at_utc IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", clipId);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        return affected > 0;
    }

    public async Task<bool> SoftDeleteClipAsync(string clipId, DateTimeOffset deletedAtUtc, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET deleted_at_utc = $ts WHERE id = $id AND deleted_at_utc IS NULL;";
        cmd.Parameters.AddWithValue("$ts", deletedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", clipId);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        return affected > 0;
    }

    public async Task<int> SoftDeleteClipsBatchAsync(IEnumerable<string> clipIds, DateTimeOffset deletedAtUtc, CancellationToken ct = default)
    {
        var ids = clipIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0) return 0;

        var ts = deletedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        var updated = 0;

        foreach (var id in ids)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE clips SET deleted_at_utc = $ts WHERE id = $id AND deleted_at_utc IS NULL;";
            cmd.Parameters.AddWithValue("$ts", ts);
            cmd.Parameters.AddWithValue("$id", id);
            updated += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return updated;
    }

    public async Task<bool> RestoreClipAsync(string clipId, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE clips SET deleted_at_utc = NULL WHERE id = $id AND deleted_at_utc IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", clipId);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        return affected > 0;
    }

    public async Task<int> RestoreClipsBatchAsync(IEnumerable<string> clipIds, CancellationToken ct = default)
    {
        var ids = clipIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0) return 0;

        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        var restored = 0;

        foreach (var id in ids)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE clips SET deleted_at_utc = NULL WHERE id = $id AND deleted_at_utc IS NOT NULL;";
            cmd.Parameters.AddWithValue("$id", id);
            restored += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return restored;
    }

    public async Task<List<ClipRecord>> GetExpiredTrashedClipsAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc
            FROM clips
            WHERE deleted_at_utc IS NOT NULL
              AND deleted_at_utc <= $cutoff
            ORDER BY deleted_at_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$cutoff", cutoffUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

        var result = new List<ClipRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(ReadClipRow(reader));
        }
        return result;
    }

    public async Task<List<ClipRecord>> GetAllTrashedClipsAsync(CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc
            FROM clips
            WHERE deleted_at_utc IS NOT NULL
            ORDER BY deleted_at_utc DESC;
            """;

        var result = new List<ClipRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(ReadClipRow(reader));
        }
        return result;
    }

    public async Task<List<ClipRecord>> GetOldestTrashedClipsAsync(int limit = 200, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc
            FROM clips
            WHERE deleted_at_utc IS NOT NULL
            ORDER BY deleted_at_utc ASC, created_at_utc ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        var result = new List<ClipRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(ReadClipRow(reader));
        }
        return result;
    }

    public async Task<long> GetTotalStorageBytesAsync(CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT IFNULL(SUM(file_size_bytes), 0) FROM clips;";
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is long l ? l : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    public async Task<List<ClipRecord>> GetOldestUnfavoritedClipsAsync(int limit = 100, CancellationToken ct = default)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, game_id, game_name, title, file_path, thumbnail_path,
                   created_at_utc, duration_seconds, file_size_bytes, clip_type, is_favorite, metadata_json, deleted_at_utc
            FROM clips
            WHERE deleted_at_utc IS NULL AND is_favorite = 0
            ORDER BY created_at_utc ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        var result = new List<ClipRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(ReadClipRow(reader));
        }

        return result;
    }

    private static async Task InsertEventInternalAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string clipId,
        TimelineEvent ev,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO timeline_events (id, clip_id, event_type, label, offset_seconds, timestamp_utc, game_time_seconds, tft_owned_upgrade_json)
            VALUES ($id, $clipId, $eventType, $label, $offset, $ts, $gameTime, $tftOwnedUpgrade);
            """;
        cmd.Parameters.AddWithValue("$id", ev.Id);
        cmd.Parameters.AddWithValue("$clipId", clipId);
        cmd.Parameters.AddWithValue("$eventType", ev.EventType.ToString());
        cmd.Parameters.AddWithValue("$label", ev.Label);
        cmd.Parameters.AddWithValue("$offset", ev.OffsetSeconds);
        cmd.Parameters.AddWithValue("$ts", ev.TimestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$gameTime", ev.GameTimeSeconds.HasValue ? ev.GameTimeSeconds.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$tftOwnedUpgrade", ev.TftOwnedUpgrade is { } upgrade
            ? JsonSerializer.Serialize(upgrade, OwlJsonOptions.Default) : DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Dictionary<string, List<TimelineEvent>>> LoadEventsForClipsAsync(
        SqliteConnection conn,
        List<string> clipIds,
        CancellationToken ct)
    {
        var map = new Dictionary<string, List<TimelineEvent>>(StringComparer.Ordinal);
        if (clipIds.Count == 0)
        {
            return map;
        }

        await using var cmd = conn.CreateCommand();
        var paramNames = new List<string>(clipIds.Count);
        for (var i = 0; i < clipIds.Count; i++)
        {
            var p = $"$c{i}";
            paramNames.Add(p);
            cmd.Parameters.AddWithValue(p, clipIds[i]);
        }

        cmd.CommandText = $"""
            SELECT id, clip_id, event_type, label, offset_seconds, timestamp_utc, game_time_seconds, tft_owned_upgrade_json
            FROM timeline_events
            WHERE clip_id IN ({string.Join(",", paramNames)})
            ORDER BY offset_seconds ASC;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var clipId = reader.GetString(1);
            if (!map.TryGetValue(clipId, out var list))
            {
                list = [];
                map[clipId] = list;
            }

            Enum.TryParse<TimelineEventType>(reader.GetString(2), out var evType);
            DateTimeOffset.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ts);
            double? gameTime = reader.IsDBNull(6) ? null : reader.GetDouble(6);

            list.Add(new TimelineEvent(
                reader.GetString(0),
                clipId,
                evType,
                reader.GetString(3),
                reader.GetDouble(4),
                ts,
                gameTime
            ) { TftOwnedUpgrade = reader.IsDBNull(7) ? null : ReadTftOwnedUpgrade(reader.GetString(7)) });
        }

        return map;
    }

    private static TftOwnedUpgradeObservation? ReadTftOwnedUpgrade(string json)
    {
        try { return JsonSerializer.Deserialize<TftOwnedUpgradeObservation>(json, OwlJsonOptions.Default); }
        catch (JsonException) { return null; }
    }

    private static ClipRecord ReadClipRow(SqliteDataReader reader)
    {
        Enum.TryParse<ClipType>(reader.GetString(9), out var clipType);
        DateTimeOffset.TryParse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt);

        ClipMetadata? metadata = null;
        if (!reader.IsDBNull(11))
        {
            var json = reader.GetString(11);
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    metadata = JsonSerializer.Deserialize<ClipMetadata>(json, OwlJsonOptions.Default);
                }
                catch
                {
                    metadata = null;
                }
            }
        }

        string? queueMode = null;
        var gameId = reader.GetString(1);
        if (gameId == "tft" && clipType is ClipType.AutoHighlight or ClipType.FullMatch or ClipType.ManualReplay)
        {
            queueMode = TftQueueMode.Known(metadata?.TftQueueMode);
            if (reader.FieldCount > 13 && !reader.IsDBNull(13))
            {
                var historic = reader.GetInt64(13);
                var confirmed = historic is > 0 and <= int.MaxValue ? TftQueueMode.FromRiotQueue((int)historic) : null;
                queueMode = queueMode is null || queueMode == confirmed ? confirmed : null;
            }
        }
        if (queueMode is not null) metadata ??= new();
        if (metadata is not null) metadata.TftQueueMode = queueMode;

        DateTimeOffset? deletedAt = null;
        if (reader.FieldCount > 12 && !reader.IsDBNull(12))
        {
            if (DateTimeOffset.TryParse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDeleted))
            {
                deletedAt = parsedDeleted;
            }
        }

        return new ClipRecord
        {
            Id = reader.GetString(0),
            GameId = gameId,
            GameName = reader.GetString(2),
            Title = reader.GetString(3),
            FilePath = reader.GetString(4),
            ThumbnailPath = reader.GetString(5),
            CreatedAtUtc = createdAt,
            DurationSeconds = reader.GetDouble(7),
            FileSizeBytes = reader.GetInt64(8),
            ClipType = clipType,
            IsFavorite = reader.GetInt32(10) != 0,
            DeletedAtUtc = deletedAt,
            Metadata = metadata
        };
    }
}
