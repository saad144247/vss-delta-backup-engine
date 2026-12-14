using BackupAgent.Service.Data;
using BackupAgent.Service.Models;

namespace BackupAgent.Service.Services;

public sealed class BackupSchedulerWorker : BackgroundService
{
    private readonly CatalogRepository _catalog;
    private readonly NativeEngineBridge _engine;
    private readonly ILogger<BackupSchedulerWorker> _logger;
    private readonly Dictionary<Guid, DateTime> _lastRunUtc = new();

    public BackupSchedulerWorker(
        CatalogRepository catalog,
        NativeEngineBridge engine,
        ILogger<BackupSchedulerWorker> logger)
    {
        _catalog = catalog;
        _engine = engine;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _catalog.InitializeAsync(stoppingToken);
        _logger.LogInformation("BackupSchedulerWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var jobs = await _catalog.ListJobsAsync(stoppingToken);
                var now = DateTime.UtcNow;

                foreach (var job in jobs.Where(j => j.IsEnabled))
                {
                    var due = !_lastRunUtc.TryGetValue(job.JobId, out var prev)
                              || (now - prev).TotalSeconds >= job.IntervalSeconds;

                    if (due)
                    {
                        _lastRunUtc[job.JobId] = now;
                        await ExecuteBackupJobAsync(job, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during scheduler tick.");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    public async Task<RestorePointRecord> ExecuteBackupJobAsync(BackupJobRecord job, CancellationToken ct = default)
    {
        _logger.LogInformation("Running delta backup job {JobName} ({JobId}) on {Source}", job.JobName, job.JobId, job.SourcePath);

        var baseline = await _catalog.GetLatestBaselineHashesAsync(job.JobId, ct);
        var scan = await _engine.RunDeltaScanAsync(
            job.SourcePath,
            job.BlockSize,
            baseline,
            useSnapshot: true,
            ct);

        Directory.CreateDirectory(job.TargetPath);

        foreach (var file in scan.Files)
        {
            var srcFile = Path.Combine(job.SourcePath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var dstFile = Path.Combine(job.TargetPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var dstDir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(dstDir))
            {
                Directory.CreateDirectory(dstDir);
            }

            if (!File.Exists(dstFile) || new FileInfo(dstFile).Length != file.FileSizeBytes)
            {
                using var fsOut = new FileStream(dstFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                fsOut.SetLength(file.FileSizeBytes);
            }

            await using var fsIn = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var fsOutWrite = new FileStream(dstFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

            foreach (var blk in file.Blocks.Where(b => b.Changed))
            {
                var buffer = new byte[blk.Length];
                fsIn.Seek(blk.Offset, SeekOrigin.Begin);
                var read = await fsIn.ReadAsync(buffer.AsMemory(0, blk.Length), ct);

                fsOutWrite.Seek(blk.Offset, SeekOrigin.Begin);
                await fsOutWrite.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }

        var committed = await _catalog.CommitRestorePointTransactionAsync(
            job.JobId,
            job.SourcePath,
            scan,
            ct);

        _logger.LogInformation(
            "Committed restore point {RestorePointId}: {Changed}/{Total} blocks changed ({Bytes} bytes)",
            committed.RestorePointId,
            committed.ChangedBlocks,
            committed.TotalBlocks,
            committed.BytesTransferred);

        return committed;
    }

    public async Task<RestoreResultResponse> RestoreAndVerifyAsync(
        RestorePointRecord restorePoint,
        RestoreRequest request,
        CancellationToken ct = default)
    {
        var job = await _catalog.GetJobAsync(restorePoint.JobId, ct)
            ?? throw new InvalidOperationException($"Job {restorePoint.JobId} not found");

        var deltas = await _catalog.GetDeltasForRestorePointAsync(restorePoint.RestorePointId, ct);
        var groupedByFile = deltas.GroupBy(d => d.RelativePath).ToList();

        Directory.CreateDirectory(request.OutputDirectory);

        int filesRestored = 0;
        int blocksWritten = 0;
        bool allVerified = true;

        foreach (var fileGroup in groupedByFile)
        {
            var relPath = fileGroup.Key;
            var fileSize = fileGroup.First().FileSizeBytes;
            var backupSourceFile = Path.Combine(job.TargetPath, relPath.Replace('/', Path.DirectorySeparatorChar));
            var restoredFile = Path.Combine(request.OutputDirectory, relPath.Replace('/', Path.DirectorySeparatorChar));

            var outDir = Path.GetDirectoryName(restoredFile);
            if (!string.IsNullOrWhiteSpace(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            using (var outStream = new FileStream(restoredFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                outStream.SetLength(fileSize);
                using var inStream = new FileStream(backupSourceFile, FileMode.Open, FileAccess.Read, FileShare.Read);

                foreach (var delta in fileGroup.OrderBy(d => d.BlockIndex))
                {
                    var buf = new byte[delta.BlockLength];
                    inStream.Seek(delta.BlockOffset, SeekOrigin.Begin);
                    var bytesRead = await inStream.ReadAsync(buf.AsMemory(0, delta.BlockLength), ct);

                    outStream.Seek(delta.BlockOffset, SeekOrigin.Begin);
                    await outStream.WriteAsync(buf.AsMemory(0, bytesRead), ct);
                    blocksWritten++;
                }
            }

            if (request.VerifyAfterRestore)
            {
                foreach (var delta in fileGroup.OrderBy(d => d.BlockIndex))
                {
                    var ok = await _engine.VerifyBlockAsync(
                        restoredFile,
                        delta.BlockIndex,
                        delta.BlockOffset,
                        delta.BlockLength,
                        delta.BlockSha256,
                        job.BlockSize,
                        ct);
                    if (!ok)
                    {
                        allVerified = false;
                    }
                }
            }

            filesRestored++;
        }

        if (request.VerifyAfterRestore && allVerified)
        {
            await _catalog.MarkRestorePointVerifiedAsync(restorePoint.RestorePointId, ct);
        }

        return new RestoreResultResponse(
            restorePoint.RestorePointId,
            request.OutputDirectory,
            filesRestored,
            blocksWritten,
            allVerified
        );
    }
}