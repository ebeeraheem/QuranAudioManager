using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.AudioUploads;

public static class UploadEndpoints
{
    public static IEndpointRouteBuilder MapUploadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/uploads", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<ConfigR2Options> r2Options,
            ILogger<UploadEndpointLogCategory> logger,
            CancellationToken cancellationToken) => await QueueUploadJobAsync(
                dbContext,
                backgroundJobClient,
                r2Options.Value,
                logger,
                requestedReciterName: null,
                cancellationToken))
        .WithName("StartUploads")
        .WithSummary("Queues uploads for validated local MP3 files that are missing from R2.");

        endpoints.MapPost("/api/reciters/{normalizedName}/uploads", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<ConfigR2Options> r2Options,
            ILogger<UploadEndpointLogCategory> logger,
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
                    "Upload enqueue rejected because reciter {NormalizedReciterName} was not found.",
                    requestedReciterName);

                return Results.NotFound();
            }

            return await QueueUploadJobAsync(
                dbContext,
                backgroundJobClient,
                r2Options.Value,
                logger,
                requestedReciterName,
                cancellationToken);
        })
        .WithName("StartReciterUploads")
        .WithSummary("Queues uploads for one reciter's validated local MP3 files missing from R2.");

        endpoints.MapGet("/api/uploads/{jobId:long}", async (
            long jobId,
            QuranAudioManagerDbContext dbContext,
            ILogger<UploadEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var job = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Id == jobId && job.Type == JobType.Upload)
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
                logger.LogWarning("Upload job {JobId} was not found.", jobId);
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
                "Returned upload job {JobId} with status {JobStatus} and {EventCount} events.",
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
        .WithName("GetUploadJob")
        .WithSummary("Returns a persisted upload job by id.");

        return endpoints;
    }

    private static async Task<IResult> QueueUploadJobAsync(
        QuranAudioManagerDbContext dbContext,
        IBackgroundJobClient backgroundJobClient,
        ConfigR2Options r2Options,
        ILogger<UploadEndpointLogCategory> logger,
        string? requestedReciterName,
        CancellationToken cancellationToken)
    {
        if (!IsR2Configured(r2Options))
        {
            logger.LogWarning(
                "Upload enqueue rejected because R2 configuration is incomplete. BucketConfigured: {BucketConfigured}; AccountConfigured: {AccountConfigured}; CredentialsConfigured: {CredentialsConfigured}.",
                !string.IsNullOrWhiteSpace(r2Options.BucketName),
                !string.IsNullOrWhiteSpace(r2Options.AccountId),
                r2Options.HasCredentials);

            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before uploads can run."]
            });
        }

        var job = new AppJob
        {
            Type = JobType.Upload,
            Status = JobStatus.Queued,
            RequestedReciterName = requestedReciterName
        };

        dbContext.Jobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        var hangfireJobId = backgroundJobClient.Enqueue<AudioUploadService>(
            service => service.RunUploadAsync(job.Id));

        job.HangfireJobId = hangfireJobId;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = requestedReciterName is null
                ? "Validated audio upload job queued."
                : $"Validated audio upload job queued for reciter '{requestedReciterName}'."
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Upload job {JobId} queued with Hangfire job {HangfireJobId}. Requested reciter: {RequestedReciterName}.",
            job.Id,
            job.HangfireJobId,
            requestedReciterName);

        return Results.Accepted($"/api/uploads/{job.Id}", new
        {
            job.Id,
            job.HangfireJobId,
            job.Type,
            job.Status,
            job.RequestedReciterName
        });
    }

    private static bool IsR2Configured(ConfigR2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class UploadEndpointLogCategory;
