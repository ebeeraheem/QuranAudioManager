using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.Jobs;

public static class JobEndpoints
{
    private const int DefaultPage = 1;
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/jobs")
            .WithTags("Jobs");

        group.MapGet("", async (
            int? page,
            int? pageSize,
            QuranAudioManagerDbContext dbContext,
            ILogger<JobEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var requestedPage = Math.Max(page ?? DefaultPage, 1);
            var requestedPageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);

            var query = dbContext.Jobs.AsNoTracking();
            var totalCount = await query.CountAsync(cancellationToken);
            var jobs = await query
                .OrderByDescending(job => job.CreatedAtUtc)
                .Skip((requestedPage - 1) * requestedPageSize)
                .Take(requestedPageSize)
                .Select(job => new
                {
                    job.Id,
                    job.HangfireJobId,
                    job.Type,
                    job.Status,
                    job.RequestedReciterName,
                    job.IncludePartialRecitations,
                    job.TotalCount,
                    job.SucceededCount,
                    job.SkippedCount,
                    job.FailedCount,
                    job.CreatedAtUtc,
                    job.StartedAtUtc,
                    job.CompletedAtUtc,
                    job.CancellationRequestedAtUtc,
                    job.ErrorMessage
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation(
                "Returned {JobCount} jobs from page {Page} with page size {PageSize}. Total jobs: {TotalCount}.",
                jobs.Count,
                requestedPage,
                requestedPageSize,
                totalCount);

            return Results.Ok(new
            {
                Page = requestedPage,
                PageSize = requestedPageSize,
                TotalCount = totalCount,
                TotalPages = (int)Math.Ceiling(totalCount / (double)requestedPageSize),
                Items = jobs
            });
        })
        .WithName("ListJobs")
        .WithSummary("Returns a paginated list of persisted background jobs.");

        group.MapGet("/running", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<JobEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var jobs = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Status == JobStatus.Queued || job.Status == JobStatus.Running)
                .OrderBy(job => job.CreatedAtUtc)
                .Select(job => new
                {
                    job.Id,
                    job.HangfireJobId,
                    job.Type,
                    job.Status,
                    job.RequestedReciterName,
                    job.IncludePartialRecitations,
                    job.TotalCount,
                    job.SucceededCount,
                    job.SkippedCount,
                    job.FailedCount,
                    job.CreatedAtUtc,
                    job.StartedAtUtc,
                    job.CancellationRequestedAtUtc
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation("Returned {RunningJobCount} queued or running jobs.", jobs.Count);
            return Results.Ok(jobs);
        })
        .WithName("GetRunningJobs")
        .WithSummary("Returns queued and running background jobs.");

        group.MapPost("/{jobId:long}/stop", async (
            long jobId,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<JobEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId, cancellationToken);
            if (job is null)
            {
                logger.LogWarning("Stop rejected because job {JobId} was not found.", jobId);
                return Results.NotFound();
            }

            if (job.Status is not (JobStatus.Queued or JobStatus.Running))
            {
                return Results.Conflict(new
                {
                    Message = $"Job {job.Id} cannot be stopped because it is {job.Status}.",
                    job.Id,
                    job.Status
                });
            }

            var now = DateTimeOffset.UtcNow;
            job.CancellationRequestedAtUtc ??= now;

            if (job.Status == JobStatus.Queued)
            {
                var hangfireDeleted = !string.IsNullOrWhiteSpace(job.HangfireJobId) &&
                    backgroundJobClient.Delete(job.HangfireJobId);

                job.Status = JobStatus.Cancelled;
                job.CompletedAtUtc = now;
                dbContext.JobEvents.Add(new JobEvent
                {
                    JobId = job.Id,
                    Severity = JobEventSeverity.Warning,
                    Message = hangfireDeleted
                        ? "Queued job was cancelled before it started."
                        : "Queued job was marked cancelled. Hangfire job was not deleted or was already unavailable."
                });
            }
            else
            {
                dbContext.JobEvents.Add(new JobEvent
                {
                    JobId = job.Id,
                    Severity = JobEventSeverity.Warning,
                    Message = "Cancellation requested. The running job will stop between work items."
                });
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Stop requested for job {JobId}. Status: {JobStatus}; CancellationRequestedAtUtc: {CancellationRequestedAtUtc}.",
                job.Id,
                job.Status,
                job.CancellationRequestedAtUtc);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status,
                job.RequestedReciterName,
                job.IncludePartialRecitations,
                job.CancellationRequestedAtUtc
            });
        })
        .WithName("StopJob")
        .WithSummary("Requests cancellation for a queued or running background job.");

        group.MapGet("/{jobId:long}", async (
            long jobId,
            QuranAudioManagerDbContext dbContext,
            ILogger<JobEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var job = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Id == jobId)
                .Select(job => new
                {
                    job.Id,
                    job.HangfireJobId,
                    job.Type,
                    job.Status,
                    job.RequestedReciterName,
                    job.IncludePartialRecitations,
                    job.TotalCount,
                    job.SucceededCount,
                    job.SkippedCount,
                    job.FailedCount,
                    job.CreatedAtUtc,
                    job.StartedAtUtc,
                    job.CompletedAtUtc,
                    job.CancellationRequestedAtUtc,
                    job.ErrorMessage
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (job is null)
            {
                logger.LogWarning("Job {JobId} was not found.", jobId);
                return Results.NotFound();
            }

            var events = await dbContext.JobEvents
                .AsNoTracking()
                .Where(jobEvent => jobEvent.JobId == job.Id)
                .OrderBy(jobEvent => jobEvent.CreatedAtUtc)
                .Select(jobEvent => new
                {
                    jobEvent.Id,
                    jobEvent.CreatedAtUtc,
                    jobEvent.Severity,
                    jobEvent.Message,
                    jobEvent.RelatedReciterName,
                    jobEvent.RelatedSurahNumber,
                    jobEvent.RelatedFileId
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation("Returned job {JobId} with status {JobStatus} and {EventCount} events.", job.Id, job.Status, events.Count);
            return Results.Ok(new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status,
                job.RequestedReciterName,
                job.IncludePartialRecitations,
                job.TotalCount,
                job.SucceededCount,
                job.SkippedCount,
                job.FailedCount,
                job.CreatedAtUtc,
                job.StartedAtUtc,
                job.CompletedAtUtc,
                job.CancellationRequestedAtUtc,
                job.ErrorMessage,
                Events = events
            });
        })
        .WithName("GetJob")
        .WithSummary("Returns a persisted background job by id.");

        return endpoints;
    }
}

public sealed class JobEndpointLogCategory;
