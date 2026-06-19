using Hangfire;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public static class R2MaintenanceEndpoints
{
    public static IEndpointRouteBuilder MapR2MaintenanceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/maintenance")
            .WithTags("R2 Maintenance");

        group.MapPost("/move-from-legacy-prefix", async (
            bool? dryRun,
            R2LegacyPrefixMoveService moveService,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<R2Options> r2Options,
            ILogger<R2MaintenanceEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before the legacy prefix move can run."]
                });
            }

            if (dryRun != false)
            {
                var plan = await moveService.BuildPlanAsync(cancellationToken);
                return Results.Ok(new
                {
                    DryRun = true,
                    plan.BucketName,
                    plan.LegacyPrefix,
                    PlannedMoveCount = plan.PlannedMoves.Count,
                    ConflictCount = plan.Conflicts.Count,
                    UnmappedObjectCount = plan.UnmappedObjects.Count,
                    plan.PlannedMoves,
                    plan.Conflicts,
                    plan.UnmappedObjects
                });
            }

            var job = new AppJob
            {
                Type = JobType.R2LegacyPrefixMove,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<R2LegacyPrefixMoveService>(
                service => service.RunMoveAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Warning,
                Message = "R2 legacy prefix move queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogWarning("R2 legacy prefix move job {JobId} queued with Hangfire job {HangfireJobId}.", job.Id, job.HangfireJobId);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status
            });
        })
        .WithName("MoveR2ObjectsFromLegacyPrefix")
        .WithSummary("Dry-runs or queues the one-time move from quran/ to root audio/photos/metadata paths.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class R2MaintenanceEndpointLogCategory;
