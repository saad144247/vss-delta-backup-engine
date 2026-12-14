# Cross-Platform Backup Agent, VSS Snapshot & .NET/C++ Engine

A systems-level data protection engine and cross-platform backup agent combining a **C++20 / OpenSSL** block-level hashing engine, incremental delta scanner, and **Windows Volume Shadow Copy (VSS)** / **POSIX** snapshot layer with a **C# / .NET** scheduler, REST control API, and transactional SQL restore catalog (**PostgreSQL**, **SQLite**, **MSSQL**).

## Key Highlights for Engineering & Systems Teams

- **Point-in-Time Snapshot Abstraction (`native/include/snapshot_provider.hpp`)**: Uses Windows COM/VSS (`IVssBackupComponents`, `VSS_CTX_BACKUP`) on Windows (`_WIN32`) to create volume shadow copies and maps subpaths onto the shadow device object, with a POSIX staging snapshot implementation on Linux/macOS and automatic cleanup after scanning.
- **SHA-256 Block-Level Delta Engine (`native/src/block_hasher.cpp`, `native/src/change_scanner.cpp`)**: Partitions files into fixed-size blocks (default `65536` bytes), computes **SHA-256** digests via OpenSSL `EVP_Digest*`, compares against prior restore-point baselines, flags only modified/new blocks (`changed: true`), and produces a deterministic `manifestSha256`.
- **Automated Block Verification (`native/src/engine_cli.cpp`)**: Supports `scan` and `verify` subcommands returning structured JSON so restored files can be verified block-by-block (`blockIndex`, `offset`, `length`, `sha256`).
- **Background Scheduler & REST Control Plane (`dotnet/src/BackupAgent.Service/`)**: `BackupSchedulerWorker` runs periodic jobs, writes only changed byte ranges to destination files, commits metadata atomically, and coordinates block-verified restores, while `BackupController` exposes `/api/v1` endpoints.
- **Transactional SQL Catalog (`sql/`)**: Ready-to-deploy schemas for **PostgreSQL** (`sql/postgres_schema.sql`), **SQLite** (`sql/sqlite_schema.sql`), and **Microsoft SQL Server** (`sql/mssql_schema.sql`) tracking `backup_jobs`, `restore_points`, and `file_block_deltas`.
- **Cross-Platform Packaging (`packaging/`)**: Includes PowerShell + CMake + .NET + WiX v4 MSI packaging for Windows (`packaging/build-windows-msi.ps1`), a Linux tarball builder (`packaging/build-linux-package.sh`), and a `systemd` service unit (`packaging/backup-agent.service`).

## Repository Structure

```text
vss-delta-backup-engine/
├── CMakeLists.txt
├── sql/
│   ├── postgres_schema.sql
│   ├── sqlite_schema.sql
│   └── mssql_schema.sql
├── native/
│   ├── include/
│   │   ├── block_hasher.hpp
│   │   ├── change_scanner.hpp
│   │   └── snapshot_provider.hpp
│   └── src/
│       ├── block_hasher.cpp
│       ├── change_scanner.cpp
│       ├── snapshot_provider_win32_vss.cpp
│       ├── snapshot_provider_posix.cpp
│       └── engine_cli.cpp
├── dotnet/
│   ├── BackupEngine.sln
│   └── src/
│       └── BackupAgent.Service/
│           ├── BackupAgent.Service.csproj
│           ├── Program.cs
│           ├── Models/BackupModels.cs
│           ├── Data/CatalogRepository.cs
│           ├── Services/NativeEngineBridge.cs
│           ├── Services/BackupSchedulerWorker.cs
│           └── Controllers/BackupController.cs
└── packaging/
    ├── build-windows-msi.ps1
    ├── build-linux-package.sh
    └── backup-agent.service
```

How It Works

1. Snapshot Acquisition: create_platform_snapshot_provider() acquires a consistent volume shadow copy on Windows via VSS or a staging snapshot on POSIX systems.

2. Block Hashing & Delta Diffing: ChangeScanner::scan_and_diff() hashes each file block-by-block with OpenSSL SHA-256 and compares against the baseline block map from the latest completed/verified restore point.

3. Incremental Transfer & Transactional Commit: Only changed blocks are written to the backup target, and restore_points plus file_block_deltas rows are committed inside a database transaction.

4. Restore & Integrity Verification: Restoring a restore point reconstructs files from cataloged block deltas and invokes vss_delta_engine verify to validate block SHA-256 digests.

REST API Endpoints
POST /api/v1/jobs — Create or update a backup job (jobName, sourcePath, targetPath, blockSize, intervalSeconds, isEnabled).

GET /api/v1/jobs — List configured backup jobs.

POST /api/v1/jobs/{jobId}/run — Trigger an immediate snapshot, block delta scan, and backup run.

GET /api/v1/jobs/{jobId}/restore-points — List restore points and delta statistics for a job.

POST /api/v1/restore-points/{restorePointId}/restore — Restore files to outputDirectory and run block-level SHA-256 verification.


Build, Verification & Packaging
1. C++ Native Engine (CMake + OpenSSL + MSVC / GCC / Clang)

cmake -S . -B build-win-x64 -A x64
cmake --build build-win-x64 --config Release

2. .NET Agent Service

dotnet build dotnet/BackupEngine.sln -c Release

3. SQL Schema Verification (PostgreSQL Example)

psql -U postgres -d postgres -f sql/postgres_schema.sql

4. Packaging Scripts
Linux (CMake + .NET + Tarball + systemd unit):

./packaging/build-linux-package.sh

Windows (PowerShell + CMake + .NET + WiX MSI):

.\packaging\build-windows-msi.ps1 -Configuration Release

