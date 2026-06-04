using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.Jobs;

public static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/jobs/{jobId:long}", async (
            long jobId,
            QuranAudioManagerDbContext dbContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("QuranAudioManager.JobEndpoints");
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
                    job.TotalCount,
                    job.SucceededCount,
                    job.SkippedCount,
                    job.FailedCount,
                    job.CreatedAtUtc,
                    job.StartedAtUtc,
                    job.CompletedAtUtc,
                    job.ErrorMessage,
                    Events = job.Events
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
                        .ToArray()
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (job is null)
            {
                logger.LogWarning("Job {JobId} was not found.", jobId);
                return Results.NotFound();
            }

            logger.LogInformation("Returned job {JobId} with status {JobStatus}.", job.Id, job.Status);
            return Results.Ok(job);
        })
        .WithName("GetJob")
        .WithSummary("Returns a persisted background job by id.");

        return endpoints;
    }
}
