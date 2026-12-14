PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS backup_jobs (
    job_id          TEXT PRIMARY KEY,
    job_name        TEXT NOT NULL UNIQUE,
    source_path     TEXT NOT NULL,
    target_path     TEXT NOT NULL,
    block_size      INTEGER NOT NULL DEFAULT 65536 CHECK (block_size >= 4096),
    interval_sec    INTEGER NOT NULL DEFAULT 3600 CHECK (interval_sec >= 60),
    is_enabled      INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
    created_at_utc  TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS restore_points (
    restore_point_id    TEXT PRIMARY KEY,
    job_id              TEXT NOT NULL REFERENCES backup_jobs(job_id) ON DELETE CASCADE,
    snapshot_id         TEXT NOT NULL,
    snapshot_mount_path TEXT NOT NULL,
    status              TEXT NOT NULL CHECK (status IN ('IN_PROGRESS', 'COMPLETED', 'VERIFIED', 'FAILED')),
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
    block_index         INTEGER NOT NULL CHECK (block_index >= 0),
    block_offset        INTEGER NOT NULL CHECK (block_offset >= 0),
    block_length        INTEGER NOT NULL CHECK (block_length > 0),
    block_sha256        TEXT NOT NULL,
    was_changed         INTEGER NOT NULL CHECK (was_changed IN (0, 1))
);

CREATE INDEX IF NOT EXISTS idx_restore_points_job_created
    ON restore_points (job_id, created_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_file_block_deltas_rp_path
    ON file_block_deltas (restore_point_id, relative_path, block_index);