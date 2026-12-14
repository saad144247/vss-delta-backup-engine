using System.Data;
using BackupAgent.Service.Models;
using Microsoft.Data.Sqlite;

namespace BackupAgent.Service.Data;

public sealed class CatalogRepository
{
    private readonly string _connectionString;

    public CatalogRepository(IConfiguration configuration)
    {
        var dbPath = configuration["Catalog:SqlitePath"] ?? "/var/lib/vss-delta-engine/catalog.db";
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string ddl = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS backup_jobs (
                job_id          TEXT PRIMARY KEY,
                job_name        TEXT NOT NULL UNIQUE,
                source_path     TEXT NOT NULL,
                target_path     TEXT NOT NULL,
                block_size      INTEGER NOT NULL DEFAULT 65536,
                interval_sec    INTEGER NOT NULL DEFAULT 3600,
                is_enabled      INTEGER NOT NULL DEFAULT 1,
                created_at_utc  TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS restore_points (
                restore_point_id    TEXT PRIMARY KEY,
                job_id              TEXT NOT NULL REFERENCES backup_jobs(job_id) ON DELETE CASCADE,
                snapshot_id         TEXT NOT NULL,
                snapshot_mount_path TEXT NOT NULL,
                status              TEXT NOT NULL,
                total_files         INTEGER NOT NULL DEFAULT 0,
                total_blocks        INTEGER NOT NULL DEFAULT 0,
                changed_blocks      INTEGER NOT NULL DEFAULT 0,
                bytes_transferred   INTEGER NOT NULL DEFAULT 0,
                manifest_sha256     TEXT NOT NULL,
                created_at_utc      TEXT NOT NULL,
                verified_at_utc     TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS file_block_deltas (
                delta_id            INTEGER PRIMARY KEY AUTOINCREMENT,
                restore_point_id    TEXT NOT NULL REFERENCES restore_points(restore_point_id) ON DELETE CASCADE,
                relative_path       TEXT NOT NULL,
                file_size_bytes     INTEGER NOT NULL,
                block_index         INTEGER NOT NULL,
                block_offset        INTEGER NOT NULL,
                block_length        INTEGER NOT NULL,
                block_sha256        TEXT NOT NULL,
                was_changed         INTEGER NOT NULL
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = ddl;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<BackupJobRecord> UpsertJobAsync(CreateBackupJobRequest req, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        var jobId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        const string sql = """
            INSERT INTO backup_jobs (job_id, job_name, source_path, target_path, block_size, interval_sec, is_enabled, created_at_utc)
            VALUES ($job_id, $job_name, $source_path, $target_path, $block_size, $interval_sec, $is_enabled, $created_at_utc)
            ON CONFLICT(job_name) DO UPDATE SET
                source_path = excluded.source_path,
                target_path = excluded.target_path,
                block_size = excluded.block_size,
                interval_sec = excluded.interval_sec,
                is_enabled = excluded.is_enabled
            RETURNING job_id, job_name, source_path, target_path, block_size, interval_sec, is_enabled, created_at_utc;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$job_id", jobId.ToString());
        cmd.Parameters.AddWithValue("$job_name", req.JobName);
        cmd.Parameters.AddWithValue("$source_path", req.SourcePath);
        cmd.Parameters.AddWithValue("$target_path", req.TargetPath);
        cmd.Parameters.AddWithValue("$block_size", req.BlockSize);
        cmd.Parameters.AddWithValue("$interval_sec", req.IntervalSeconds);
        cmd.Parameters.AddWithValue("$is_enabled", req.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$created_at_utc", now.ToString("O"));

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return ReadJob(reader);
    }

    public async Task<List<BackupJobRecord>> ListJobsAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT job_id, job_name, source_path, target_path, block_size, interval_sec, is_enabled, created_at_utc FROM backup_jobs ORDER BY created_at_utc DESC;";

        var list = new List<BackupJobRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadJob(reader));
        }
        return list;
    }

    public async Task<BackupJobRecord?> GetJobAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT job_id, job_name, source_path, target_path, block_size, interval_sec, is_enabled, created_at_utc FROM backup_jobs WHERE job_id = $id;";
        cmd.Parameters.AddWithValue("$id", jobId.ToString());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return ReadJob(reader);
    }

    public async Task<Dictionary<string, Dictionary<int, string>>> GetLatestBaselineHashesAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var rpCmd = conn.CreateCommand();
        rpCmd.CommandText = """
            SELECT restore_point_id
            FROM restore_points
            WHERE job_id = $job_id AND status IN ('COMPLETED', 'VERIFIED')
            ORDER BY created_at_utc DESC
            LIMIT 1;
            """;
        rpCmd.Parameters.AddWithValue("$job_id", jobId.ToString());

        var rpObj = await rpCmd.ExecuteScalarAsync(ct);
        var result = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
        if (rpObj is null || rpObj == DBNull.Value)
        {
            return result;
        }

        var latestRpId = rpObj.ToString()!;

        await using var deltaCmd = conn.CreateCommand();
        deltaCmd.CommandText = """
            SELECT relative_path, block_index, block_sha256
            FROM file_block_deltas
            WHERE restore_point_id = $rp_id
            ORDER BY relative_path, block_index;
            """;
        deltaCmd.Parameters.AddWithValue("$rp_id", latestRpId);

        await using var reader = await deltaCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var relPath = reader.GetString(0);
            var blockIdx = reader.GetInt32(1);
            var sha = reader.GetString(2);

            if (!result.TryGetValue(relPath, out var blockMap))
            {
                blockMap = new Dictionary<int, string>();
                result[relPath] = blockMap;
            }
            blockMap[blockIdx] = sha;
        }

        return result;
    }

    public async Task<RestorePointRecord> CommitRestorePointTransactionAsync(
        Guid jobId,
        string snapshotMountPath,
        NativeScanOutputDto scan,
        CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            var rpId = Guid.NewGuid();
            var createdAt = DateTime.UtcNow;

            const string insertRp = """
                INSERT INTO restore_points (
                    restore_point_id, job_id, snapshot_id, snapshot_mount_path, status,
                    total_files, total_blocks, changed_blocks, bytes_transferred,
                    manifest_sha256, created_at_utc, verified_at_utc
                )
                VALUES (
                    $rp_id, $job_id, $snap_id, $mount_path, $status,
                    $total_files, $total_blocks, $changed_blocks, $bytes_transferred,
                    $manifest_sha256, $created_at_utc, NULL
                );
                """;

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = insertRp;
                cmd.Parameters.AddWithValue("$rp_id", rpId.ToString());
                cmd.Parameters.AddWithValue("$job_id", jobId.ToString());
                cmd.Parameters.AddWithValue("$snap_id", scan.SnapshotId);
                cmd.Parameters.AddWithValue("$mount_path", snapshotMountPath);
                cmd.Parameters.AddWithValue("$status", "COMPLETED");
                cmd.Parameters.AddWithValue("$total_files", scan.TotalFiles);
                cmd.Parameters.AddWithValue("$total_blocks", scan.TotalBlocks);
                cmd.Parameters.AddWithValue("$changed_blocks", scan.ChangedBlocks);
                cmd.Parameters.AddWithValue("$bytes_transferred", scan.BytesToTransfer);
                cmd.Parameters.AddWithValue("$manifest_sha256", scan.ManifestSha256);
                cmd.Parameters.AddWithValue("$created_at_utc", createdAt.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            const string insertDelta = """
                INSERT INTO file_block_deltas (
                    restore_point_id, relative_path, file_size_bytes, block_index,
                    block_offset, block_length, block_sha256, was_changed
                )
                VALUES (
                    $rp_id, $rel_path, $file_size, $block_idx,
                    $block_off, $block_len, $block_sha, $was_changed
                );
                """;

            foreach (var file in scan.Files)
            {
                foreach (var blk in file.Blocks)
                {
                    await using var dCmd = conn.CreateCommand();
                    dCmd.Transaction = tx;
                    dCmd.CommandText = insertDelta;
                    dCmd.Parameters.AddWithValue("$rp_id", rpId.ToString());
                    dCmd.Parameters.AddWithValue("$rel_path", file.RelativePath);
                    dCmd.Parameters.AddWithValue("$file_size", file.FileSizeBytes);
                    dCmd.Parameters.AddWithValue("$block_idx", blk.BlockIndex);
                    dCmd.Parameters.AddWithValue("$block_off", blk.Offset);
                    dCmd.Parameters.AddWithValue("$block_len", blk.Length);
                    dCmd.Parameters.AddWithValue("$block_sha", blk.Sha256);
                    dCmd.Parameters.AddWithValue("$was_changed", blk.Changed ? 1 : 0);
                    await dCmd.ExecuteNonQueryAsync(ct);
                }
            }

            await tx.CommitAsync(ct);

            return new RestorePointRecord(
                rpId,
                jobId,
                scan.SnapshotId,
                snapshotMountPath,
                "COMPLETED",
                scan.TotalFiles,
                scan.TotalBlocks,
                scan.ChangedBlocks,
                scan.BytesToTransfer,
                scan.ManifestSha256,
                createdAt,
                null
            );
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task MarkRestorePointVerifiedAsync(Guid restorePointId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE restore_points
            SET status = 'VERIFIED', verified_at_utc = $verified_at
            WHERE restore_point_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", restorePointId.ToString());
        cmd.Parameters.AddWithValue("$verified_at", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<RestorePointRecord>> ListRestorePointsAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT restore_point_id, job_id, snapshot_id, snapshot_mount_path, status,
                   total_files, total_blocks, changed_blocks, bytes_transferred,
                   manifest_sha256, created_at_utc, verified_at_utc
            FROM restore_points
            WHERE job_id = $job_id
            ORDER BY created_at_utc DESC;
            """;
        cmd.Parameters.AddWithValue("$job_id", jobId.ToString());

        var results = new List<RestorePointRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(ReadRestorePoint(reader));
        }
        return results;
    }

    public async Task<RestorePointRecord?> GetRestorePointAsync(Guid restorePointId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT restore_point_id, job_id, snapshot_id, snapshot_mount_path, status,
                   total_files, total_blocks, changed_blocks, bytes_transferred,
                   manifest_sha256, created_at_utc, verified_at_utc
            FROM restore_points
            WHERE restore_point_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", restorePointId.ToString());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return ReadRestorePoint(reader);
    }

    public async Task<List<FileBlockDeltaRecord>> GetDeltasForRestorePointAsync(Guid restorePointId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT delta_id, restore_point_id, relative_path, file_size_bytes,
                   block_index, block_offset, block_length, block_sha256, was_changed
            FROM file_block_deltas
            WHERE restore_point_id = $rp_id
            ORDER BY relative_path, block_index;
            """;
        cmd.Parameters.AddWithValue("$rp_id", restorePointId.ToString());

        var list = new List<FileBlockDeltaRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new FileBlockDeltaRecord(
                reader.GetInt64(0),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt32(4),
                reader.GetInt64(5),
                reader.GetInt32(6),
                reader.GetString(7),
                reader.GetInt32(8) != 0
            ));
        }
        return list;
    }

    private static BackupJobRecord ReadJob(IDataRecord r) => new(
        Guid.Parse(r.GetString(0)),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetInt32(4),
        r.GetInt32(5),
        r.GetInt32(6) != 0,
        DateTime.Parse(r.GetString(7)).ToUniversalTime()
    );

    private static RestorePointRecord ReadRestorePoint(IDataRecord r) => new(
        Guid.Parse(r.GetString(0)),
        Guid.Parse(r.GetString(1)),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetInt64(5),
        r.GetInt64(6),
        r.GetInt64(7),
        r.GetInt64(8),
        r.GetString(9),
        DateTime.Parse(r.GetString(10)).ToUniversalTime(),
        r.IsDBNull(11) ? null : DateTime.Parse(r.GetString(11)).ToUniversalTime()
    );
}