using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.AudioDownloads;

public static class DownloadEndpoints
{
    public static IEndpointRouteBuilder MapDownloadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/downloads")
            .WithTags("Downloads");

        group.MapPost("", async (
            bool? includePartialRecitations,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<DownloadEndpointLogCategory> logger,
            CancellationToken cancellationToken) => await QueueDownloadJobAsync(
                dbContext,
                backgroundJobClient,
                logger,
                requestedReciterName: null,
                includePartialRecitations: includePartialRecitations ?? false,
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
                logger.LogWarning(
                    "Download enqueue rejected because reciter {NormalizedReciterName} was not found.",
                    requestedReciterName);

                return Results.NotFound();
            }

            return await QueueDownloadJobAsync(
                dbContext,
                backgroundJobClient,
                logger,
                requestedReciterName,
                includePartialRecitations: true,
                cancellationToken);
        })
        .WithTags("Downloads")
        .WithName("StartReciterDownloads")
        .WithSummary("Queues downloads for one reciter's catalog files missing from R2 and not present locally.");

        return endpoints;
    }

    private static async Task<IResult> QueueDownloadJobAsync(
        QuranAudioManagerDbContext dbContext,
        IBackgroundJobClient backgroundJobClient,
        ILogger<DownloadEndpointLogCategory> logger,
        string? requestedReciterName,
        bool includePartialRecitations,
        CancellationToken cancellationToken)
    {
        var job = new AppJob
        {
            Type = JobType.Download,
            Status = JobStatus.Queued,
            RequestedReciterName = requestedReciterName,
            IncludePartialRecitations = includePartialRecitations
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
                ? $"Missing audio download job queued. Include partial recitations: {includePartialRecitations}."
                : $"Missing audio download job queued for reciter '{requestedReciterName}'."
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Download job {JobId} queued with Hangfire job {HangfireJobId}. Requested reciter: {RequestedReciterName}.",
            job.Id,
            job.HangfireJobId,
            requestedReciterName);

        return Results.Accepted($"/api/jobs/{job.Id}", new
        {
            job.Id,
            job.HangfireJobId,
            job.Type,
            job.Status,
            job.RequestedReciterName,
            job.IncludePartialRecitations
        });
    }
}

public sealed class DownloadEndpointLogCategory;
