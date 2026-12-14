CREATE TABLE IF NOT EXISTS backup_jobs (
    job_id          UUID PRIMARY KEY,
    job_name        VARCHAR(128) NOT NULL UNIQUE,
    source_path     TEXT NOT NULL,
    target_path     TEXT NOT NULL,
    block_size      INTEGER NOT NULL DEFAULT 65536 CHECK (block_size >= 4096),
    interval_sec    INTEGER NOT NULL DEFAULT 3600 CHECK (interval_sec >= 60),
    is_enabled      BOOLEAN NOT NULL DEFAULT TRUE,
    created_at_utc  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS restore_points (
    restore_point_id    UUID PRIMARY KEY,
    job_id              UUID NOT NULL REFERENCES backup_jobs(job_id) ON DELETE CASCADE,
    snapshot_id         VARCHAR(128) NOT NULL,
    snapshot_mount_path TEXT NOT NULL,
    status              VARCHAR(32) NOT NULL CHECK (status IN ('IN_PROGRESS', 'COMPLETED', 'VERIFIED', 'FAILED')),
    total_files         BIGINT NOT NULL DEFAULT 0,
    total_blocks        BIGINT NOT NULL DEFAULT 0,
    changed_blocks      BIGINT NOT NULL DEFAULT 0,
    bytes_transferred   BIGINT NOT NULL DEFAULT 0,
    manifest_sha256     CHAR(64) NOT NULL,
    created_at_utc      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    verified_at_utc     TIMESTAMPTZ NULL
);

CREATE TABLE IF NOT EXISTS file_block_deltas (
    delta_id            BIGSERIAL PRIMARY KEY,
    restore_point_id    UUID NOT NULL REFERENCES restore_points(restore_point_id) ON DELETE CASCADE,
    relative_path       TEXT NOT NULL,
    file_size_bytes     BIGINT NOT NULL,
    block_index         INTEGER NOT NULL CHECK (block_index >= 0),
    block_offset        BIGINT NOT NULL CHECK (block_offset >= 0),
    block_length        INTEGER NOT NULL CHECK (block_length > 0),
    block_sha256        CHAR(64) NOT NULL,
    was_changed         BOOLEAN NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_restore_points_job_created
    ON restore_points (job_id, created_at_utc DESC);

CREATE INDEX IF NOT EXISTS idx_file_block_deltas_rp_path
    ON file_block_deltas (restore_point_id, relative_path, block_index);