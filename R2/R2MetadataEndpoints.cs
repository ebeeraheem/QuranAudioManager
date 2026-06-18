using Hangfire;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;

namespace QuranAudioManager.R2;

public static class R2MetadataEndpoints
{
    public static IEndpointRouteBuilder MapR2MetadataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/metadata")
            .WithTags("R2 Metadata");

        group.MapPost("/reciters", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<R2Options> r2Options,
            ILogger<R2MetadataEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before reciters metadata can be updated."]
                });
            }

            var job = new AppJob
            {
                Type = JobType.R2Metadata,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<R2RecitersMetadataService>(
                service => service.RunUpdateAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = "R2 reciters metadata update queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "R2 reciters metadata update job {JobId} queued with Hangfire job {HangfireJobId}.",
                job.Id,
                job.HangfireJobId);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status
            });
        })
        .WithName("UpdateR2RecitersMetadata")
        .WithSummary("Queues an update of the root reciters.json from complete live R2 recitations.")
        .WithDescription("Backs up the current root reciters.json locally, appends complete live R2 reciters that are not already present, updates the timestamp, and uploads it back to R2.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class R2MetadataEndpointLogCategory;
