using BackupAgent.Service.Data;
using BackupAgent.Service.Models;
using BackupAgent.Service.Services;
using Microsoft.AspNetCore.Mvc;

namespace BackupAgent.Service.Controllers;

[ApiController]
[Route("api/v1")]
public sealed class BackupController : ControllerBase
{
    private readonly CatalogRepository _catalog;
    private readonly BackupSchedulerWorker _scheduler;

    public BackupController(CatalogRepository catalog, BackupSchedulerWorker scheduler)
    {
        _catalog = catalog;
        _scheduler = scheduler;
    }

    [HttpPost("jobs")]
    public async Task<ActionResult<BackupJobRecord>> CreateOrUpdateJob(
        [FromBody] CreateBackupJobRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.JobName) ||
            string.IsNullOrWhiteSpace(request.SourcePath) ||
            string.IsNullOrWhiteSpace(request.TargetPath))
        {
            return BadRequest("JobName, SourcePath, and TargetPath are required.");
        }

        var job = await _catalog.UpsertJobAsync(request, ct);
        return Ok(job);
    }

    [HttpGet("jobs")]
    public async Task<ActionResult<List<BackupJobRecord>>> ListJobs(CancellationToken ct)
    {
        return Ok(await _catalog.ListJobsAsync(ct));
    }

    [HttpPost("jobs/{jobId:guid}/run")]
    public async Task<ActionResult<RestorePointRecord>> RunJobNow(Guid jobId, CancellationToken ct)
    {
        var job = await _catalog.GetJobAsync(jobId, ct);
        if (job is null) return NotFound();

        var rp = await _scheduler.ExecuteBackupJobAsync(job, ct);
        return Ok(rp);
    }

    [HttpGet("jobs/{jobId:guid}/restore-points")]
    public async Task<ActionResult<List<RestorePointRecord>>> ListRestorePoints(Guid jobId, CancellationToken ct)
    {
        return Ok(await _catalog.ListRestorePointsAsync(jobId, ct));
    }

    [HttpPost("restore-points/{restorePointId:guid}/restore")]
    public async Task<ActionResult<RestoreResultResponse>> RestorePoint(
        Guid restorePointId,
        [FromBody] RestoreRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            return BadRequest("OutputDirectory is required.");
        }

        var rp = await _catalog.GetRestorePointAsync(restorePointId, ct);
        if (rp is null) return NotFound();

        var result = await _scheduler.RestoreAndVerifyAsync(rp, request, ct);
        return Ok(result);
    }
}