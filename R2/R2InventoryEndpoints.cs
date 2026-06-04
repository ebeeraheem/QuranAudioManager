using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public static class R2InventoryEndpoints
{
    public static IEndpointRouteBuilder MapR2InventoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/inventory")
            .WithTags("R2 Inventory");

        group.MapPost("", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            Microsoft.Extensions.Options.IOptions<R2Options> r2Options,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("QuranAudioManager.R2InventoryEndpoints");
            var options = r2Options.Value;
            if (!IsR2Configured(options))
            {
                logger.LogWarning(
                    "R2 inventory enqueue rejected because configuration is incomplete. BucketConfigured: {BucketConfigured}; AccountConfigured: {AccountConfigured}; CredentialsConfigured: {CredentialsConfigured}.",
                    !string.IsNullOrWhiteSpace(options.BucketName),
                    !string.IsNullOrWhiteSpace(options.AccountId),
                    options.HasCredentials);

                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before inventory can run."]
                });
            }

            var job = new AppJob
            {
                Type = JobType.R2Inventory,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<R2InventoryService>(
                service => service.RunInventoryAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = "R2 inventory job queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "R2 inventory job {JobId} queued with Hangfire job {HangfireJobId}. Bucket: {BucketName}; Prefix: {KeyPrefix}.",
                job.Id,
                job.HangfireJobId,
                options.BucketName,
                options.KeyPrefix);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status
            });
        })
        .WithName("StartR2Inventory")
        .WithSummary("Queues an R2 inventory sync job.")
        .WithDescription("Lists configured R2 bucket objects under the configured key prefix and stores the latest inventory in SQL Server.");

        group.MapGet("/reciters", async (
            QuranAudioManagerDbContext dbContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var reciters = await dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject =>
                    remoteObject.ParseStatus == ParseStatus.Parsed &&
                    remoteObject.ParsedReciterName != null &&
                    remoteObject.ParsedSurahNumber != null)
                .Select(remoteObject => new
                {
                    ParsedReciterName = remoteObject.ParsedReciterName ?? string.Empty,
                    ParsedSurahNumber = remoteObject.ParsedSurahNumber.GetValueOrDefault(),
                    remoteObject.SizeBytes,
                    remoteObject.InventorySeenAtUtc
                })
                .GroupBy(remoteObject => remoteObject.ParsedReciterName)
                .Select(grouping => new
                {
                    NormalizedName = grouping.Key,
                    SurahCount = grouping.Select(remoteObject => remoteObject.ParsedSurahNumber).Distinct().Count(),
                    Surahs = grouping
                        .Select(remoteObject => remoteObject.ParsedSurahNumber)
                        .Distinct()
                        .OrderBy(surahNumber => surahNumber)
                        .ToArray(),
                    TotalSizeBytes = grouping.Sum(remoteObject => remoteObject.SizeBytes),
                    LastInventorySeenAtUtc = grouping.Max(remoteObject => remoteObject.InventorySeenAtUtc)
                })
                .OrderBy(reciter => reciter.NormalizedName)
                .ToListAsync(cancellationToken);

            loggerFactory
                .CreateLogger("QuranAudioManager.R2InventoryEndpoints")
                .LogInformation("Returned {ReciterCount} parsed R2 inventory reciters.", reciters.Count);

            return Results.Ok(reciters);
        })
        .WithName("GetR2InventoryReciters")
        .WithSummary("Returns parsed reciters found in the latest R2 inventory.");

        group.MapGet("/unmatched", async (
            QuranAudioManagerDbContext dbContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var unmatched = await dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject => remoteObject.ParseStatus != ParseStatus.Parsed)
                .OrderBy(remoteObject => remoteObject.Key)
                .Select(remoteObject => new
                {
                    remoteObject.BucketName,
                    remoteObject.Key,
                    remoteObject.SizeBytes,
                    remoteObject.ETag,
                    remoteObject.LastModifiedAtUtc,
                    remoteObject.InventorySeenAtUtc,
                    remoteObject.ParseStatus
                })
                .ToListAsync(cancellationToken);

            loggerFactory
                .CreateLogger("QuranAudioManager.R2InventoryEndpoints")
                .LogInformation("Returned {UnmatchedObjectCount} unmatched R2 inventory objects.", unmatched.Count);

            return Results.Ok(unmatched);
        })
        .WithName("GetR2InventoryUnmatched")
        .WithSummary("Returns R2 objects that did not match the expected Quran key shape.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}
