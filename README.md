\# Cross-Platform Backup Agent, VSS Snapshot \& .NET/C++ Engine



A systems-level data protection engine and backup agent combining a \*\*C++20 / OpenSSL\*\* block-level hashing, incremental delta scanner, and Volume Shadow Copy (VSS) / POSIX snapshot layer with a \*\*C# / .NET 8\*\* scheduler, REST control API, and transactional SQL restore catalog (\*\*PostgreSQL\*\*, \*\*SQLite\*\*, \*\*MSSQL\*\*).



\## Architecture Overview



1\. \*\*Snapshot Layer (`native/src/snapshot\_provider\_\*.cpp`)\*\*:

&#x20;  - \*\*Windows (`\_WIN32`)\*\*: Uses `IVssBackupComponents` (`VSS\_CTX\_BACKUP`) to create a point-in-time shadow copy of the target volume, maps the source subpath onto the shadow device object, and deletes the snapshot upon completion.

&#x20;  - \*\*POSIX / Linux\*\*: Creates a consistent staging snapshot under `/tmp/vss\_delta\_posix\_snapshots` and cleans it up after scanning.

2\. \*\*Block Hasher \& Change Scanner (`native/src/block\_hasher.cpp`, `native/src/change\_scanner.cpp`)\*\*:

&#x20;  - Splits files into fixed blocks (default `65536` bytes) and computes \*\*SHA-256\*\* digests via OpenSSL `EVP\_Digest\*`.

&#x20;  - Compares each block's SHA-256 digest against the baseline restore point and marks `changed = true` only when new or modified, computing a deterministic `manifestSha256`.

3\. \*\*C# / .NET 8 Service \& REST API (`dotnet/src/BackupAgent.Service/`)\*\*:

&#x20;  - `BackupSchedulerWorker` periodically evaluates enabled backup jobs, invokes `vss\_delta\_engine`, writes only changed blocks to the destination store, and commits restore points and block deltas in a database transaction.

&#x20;  - `BackupController` exposes endpoints under `/api/v1` to create jobs, trigger runs, list restore points, and restore/verify blocks.

4\. \*\*Transactional SQL Catalog (`sql/`)\*\*:

&#x20;  - Schemas provided for \*\*PostgreSQL\*\* (`sql/postgres\_schema.sql`), \*\*SQLite\*\* (`sql/sqlite\_schema.sql`), and \*\*Microsoft SQL Server\*\* (`sql/mssql\_schema.sql`).



\## REST API Endpoints



\- `POST /api/v1/jobs` — Create or update a backup job (`jobName`, `sourcePath`, `targetPath`, `blockSize`, `intervalSeconds`, `isEnabled`).

\- `GET /api/v1/jobs` — List configured backup jobs.

\- `POST /api/v1/jobs/{jobId}/run` — Trigger an immediate backup and delta scan.

\- `GET /api/v1/jobs/{jobId}/restore-points` — List restore points for a job.

\- `POST /api/v1/restore-points/{restorePointId}/restore` — Restore files from block deltas and verify block SHA-256 hashes via `vss\_delta\_engine verify`.



\## Building \& Packaging



\### Linux (CMake + .NET 8 + Tarball)

```bash

./packaging/build-linux-package.sh

