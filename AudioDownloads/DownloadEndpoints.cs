using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.AudioDownloads;

public static class DownloadEndpoints
{
    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/downloads", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<DownloadEndpointLogCategory> logger,
            CancellationToken cancellationToken) => await QueueDownloadJobAsync(
                dbContext,
                backgroundJobClient,
                logger,
                requestedReciterName: null,
                cancellationToken))
        .WithName("StartDownloads")
        .WithSummary("Queues downloads for catalog files missing from R2 and not present locally.");

        endpoints.MapPost("/api/reciters/{normalizedName}/downloads", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<DownloadEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var requestedReciterName = normalizedName.Trim();
            if (string.IsNullOrWhiteSpace(requestedReciterName))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["normalizedName"] = ["A normalized reciter name is required."]
                });
            }

            var reciterExists = await dbContext.Reciters
                .AsNoTracking()
                .AnyAsync(reciter => reciter.NormalizedName == requestedReciterName, cancellationToken);

            if (!reciterExists)
            {
                logger.LogInformation(
                    "Download enqueue rejected because reciter {NormalizedReciterName} was not found.",
                    requestedReciterName);

                return Results.NotFound();
            }

            return await QueueDownloadJobAsync(
                dbContext,
                backgroundJobClient,
                logger,
                requestedReciterName,
                cancellationToken);
        })
        .WithName("StartReciterDownloads")
        .WithSummary("Queues downloads for one reciter's catalog files missing from R2 and not present locally.");

        endpoints.MapGet("/api/downloads/{jobId:long}", async (
            long jobId,
            QuranAudioManagerDbContext dbContext,
            ILogger<DownloadEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var job = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Id == jobId && job.Type == JobType.Download)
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
                    job.ErrorMessage
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (job is null)
            {
                logger.LogInformation("Download job {JobId} was not found.", jobId);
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

            logger.LogInformation(
                "Returned download job {JobId} with status {JobStatus} and {EventCount} events.",
                job.Id,
                job.Status,
                events.Count);

            return Results.Ok(new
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
                Events = events
            });
        })
        .WithName("GetDownloadJob")
        .WithSummary("Returns a persisted download job by id.");

        return endpoints;
    }

    private static async Task<IResult> QueueDownloadJobAsync(
        QuranAudioManagerDbContext dbContext,
        IBackgroundJobClient backgroundJobClient,
        ILogger<DownloadEndpointLogCategory> logger,
        string? requestedReciterName,
        CancellationToken cancellationToken)
    {
        var job = new AppJob
        {
            Type = JobType.Download,
            Status = JobStatus.Queued,
            RequestedReciterName = requestedReciterName
        };

        dbContext.Jobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        var hangfireJobId = backgroundJobClient.Enqueue<AudioDownloadService>(
            service => service.RunDownloadAsync(job.Id));

        job.HangfireJobId = hangfireJobId;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = requestedReciterName is null
                ? "Missing audio download job queued."
                : $"Missing audio download job queued for reciter '{requestedReciterName}'."
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Download job {JobId} queued with Hangfire job {HangfireJobId}. Requested reciter: {RequestedReciterName}.",
            job.Id,
            job.HangfireJobId,
            requestedReciterName);

        return Results.Accepted($"/api/downloads/{job.Id}", new
        {
            job.Id,
            job.HangfireJobId,
            job.Type,
            job.Status,
            job.RequestedReciterName
        });
    }
}

public sealed class DownloadEndpointLogCategory;
