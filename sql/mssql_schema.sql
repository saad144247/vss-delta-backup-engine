IF OBJECT_ID(N'dbo.file_block_deltas', N'U') IS NOT NULL DROP TABLE dbo.file_block_deltas;
IF OBJECT_ID(N'dbo.restore_points', N'U') IS NOT NULL DROP TABLE dbo.restore_points;
IF OBJECT_ID(N'dbo.backup_jobs', N'U') IS NOT NULL DROP TABLE dbo.backup_jobs;
GO

CREATE TABLE dbo.backup_jobs (
    job_id          UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    job_name        NVARCHAR(128)    NOT NULL UNIQUE,
    source_path     NVARCHAR(2048)   NOT NULL,
    target_path     NVARCHAR(2048)   NOT NULL,
    block_size      INT              NOT NULL CONSTRAINT DF_backup_jobs_block_size DEFAULT (65536) CHECK (block_size >= 4096),
    interval_sec    INT              NOT NULL CONSTRAINT DF_backup_jobs_interval DEFAULT (3600) CHECK (interval_sec >= 60),
    is_enabled      BIT              NOT NULL CONSTRAINT DF_backup_jobs_enabled DEFAULT (1),
    created_at_utc  DATETIME2(7)     NOT NULL CONSTRAINT DF_backup_jobs_created DEFAULT (SYSUTCDATETIME())
);
GO

CREATE TABLE dbo.restore_points (
    restore_point_id    UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    job_id              UNIQUEIDENTIFIER NOT NULL REFERENCES dbo.backup_jobs(job_id) ON DELETE CASCADE,
    snapshot_id         NVARCHAR(128)    NOT NULL,
    snapshot_mount_path NVARCHAR(2048)   NOT NULL,
    status              NVARCHAR(32)     NOT NULL CHECK (status IN (N'IN_PROGRESS', N'COMPLETED', N'VERIFIED', N'FAILED')),
    total_files         BIGINT           NOT NULL CONSTRAINT DF_rp_total_files DEFAULT (0),
    total_blocks        BIGINT           NOT NULL CONSTRAINT DF_rp_total_blocks DEFAULT (0),
    changed_blocks      BIGINT           NOT NULL CONSTRAINT DF_rp_changed_blocks DEFAULT (0),
    bytes_transferred   BIGINT           NOT NULL CONSTRAINT DF_rp_bytes DEFAULT (0),
    manifest_sha256     CHAR(64)         NOT NULL,
    created_at_utc      DATETIME2(7)     NOT NULL CONSTRAINT DF_rp_created DEFAULT (SYSUTCDATETIME()),
    verified_at_utc     DATETIME2(7)     NULL
);
GO

CREATE TABLE dbo.file_block_deltas (
    delta_id            BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    restore_point_id    UNIQUEIDENTIFIER     NOT NULL REFERENCES dbo.restore_points(restore_point_id) ON DELETE CASCADE,
    relative_path       NVARCHAR(2048)       NOT NULL,
    file_size_bytes     BIGINT               NOT NULL,
    block_index         INT                  NOT NULL CHECK (block_index >= 0),
    block_offset        BIGINT               NOT NULL CHECK (block_offset >= 0),
    block_length        INT                  NOT NULL CHECK (block_length > 0),
    block_sha256     CHAR(64)             NOT NULL,
    was_changed         BIT                  NOT NULL
);
GO

CREATE INDEX IX_restore_points_job_created
    ON dbo.restore_points (job_id, created_at_utc DESC);
GO

CREATE INDEX IX_file_block_deltas_rp_path
    ON dbo.file_block_deltas (restore_point_id, relative_path, block_index);
GO