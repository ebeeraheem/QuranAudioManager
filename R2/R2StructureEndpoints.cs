using System.Text.Json.Nodes;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public static class R2StructureEndpoints
{
    public static IEndpointRouteBuilder MapR2StructureEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/structure")
            .WithTags("R2 Structure");

        group.MapPost("/scan", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<R2Options> r2Options,
            ILogger<R2StructureEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before structure scans can run."]
                });
            }

            var job = new AppJob
            {
                Type = JobType.R2StructureScan,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<R2StructureService>(
                service => service.RunScanAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = "Live R2 structure scan queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("R2 structure scan job {JobId} queued with Hangfire job {HangfireJobId}.", job.Id, job.HangfireJobId);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status
            });
        })
        .WithName("StartR2StructureScan")
        .WithSummary("Queues a live scan of the R2 bucket structure.");

        group.MapGet("/latest", async (
            QuranAudioManagerDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            var latest = await dbContext.R2StructureScans
                .AsNoTracking()
                .OrderByDescending(scan => scan.ScannedAtUtc)
                .Select(scan => scan.ResultJson)
                .FirstOrDefaultAsync(cancellationToken);

            return latest is null
                ? Results.NotFound()
                : Results.Ok(JsonNode.Parse(latest));
        })
        .WithName("GetLatestR2StructureScan")
        .WithSummary("Returns the latest stored live R2 bucket structure scan.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class R2StructureEndpointLogCategory;
