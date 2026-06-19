using Hangfire;
using Microsoft.Extensions.Options;
using QuranAudioManager.AudioUploads;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public static class R2ReciterEndpoints
{
    public static IEndpointRouteBuilder MapR2ReciterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/reciters")
            .WithTags("R2 Reciters");

        group.MapDelete("/{normalizedName}", async (
            string normalizedName,
            bool? dryRun,
            R2ReciterDeletionService deletionService,
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            IOptions<R2Options> r2Options,
            ILogger<R2ReciterEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before reciters can be deleted."]
                });
            }

            var requestedName = normalizedName.Trim();
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["normalizedName"] = ["A normalized reciter name is required."]
                });
            }

            if (dryRun == true)
            {
                var plan = await deletionService.BuildPlanAsync(requestedName, cancellationToken);
                return Results.Ok(new
                {
                    DryRun = true,
                    plan.NormalizedName,
                    plan.BucketName,
                    plan.MetadataEntryExists,
                    plan.MetadataPhotoKey,
                    AudioObjectCount = plan.AudioObjects.Count,
                    PhotoObjectCount = plan.PhotoObjects.Count,
                    plan.AudioObjects,
                    plan.PhotoObjects
                });
            }

            var job = new AppJob
            {
                Type = JobType.R2ReciterDelete,
                Status = JobStatus.Queued,
                RequestedReciterName = requestedName
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<R2ReciterDeletionService>(
                service => service.RunDeleteAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = $"R2 reciter delete queued for '{requestedName}'."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogWarning(
                "R2 reciter delete job {JobId} queued with Hangfire job {HangfireJobId} for {NormalizedName}.",
                job.Id,
                job.HangfireJobId,
                requestedName);

            return Results.Accepted($"/api/jobs/{job.Id}", new
            {
                job.Id,
                job.HangfireJobId,
                job.Type,
                job.Status,
                job.RequestedReciterName
            });
        })
        .WithName("DeleteR2Reciter")
        .WithSummary("Dry-runs or queues deletion of one reciter's live R2 audio, photos, and metadata entry.");

        group.MapPost("/{normalizedName}/local-audio/import", async (
            string normalizedName,
            bool? dryRun,
            LocalAudioImportRequest request,
            LocalAudioImportService importService,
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

            if (dryRun != false)
            {
                var plan = await importService.BuildPlanAsync(
                    requestedReciterName,
                    request,
                    cancellationToken);
                return Results.Ok(new
                {
                    DryRun = true,
                    plan.NormalizedName,
                    plan.DisplayName,
                    plan.NormalizedDisplayName,
                    plan.SourceDirectory,
                    plan.Mp3FileCount,
                    plan.CanImport,
                    plan.Errors,
                    plan.Files
                });
            }

            var result = await importService.ImportAsync(
                requestedReciterName,
                request,
                cancellationToken);
            return result.Imported
                ? Results.Ok(result)
                : Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["import"] = result.Plan.Errors.ToArray()
                });
        })
        .WithName("ImportR2ReciterLocalAudio")
        .WithSummary("Dry-runs or imports local MP3 files for one manually sourced reciter.");

        group.MapPost("/{normalizedName}/photo", async (
            string normalizedName,
            IFormFile file,
            R2ReciterPhotoService photoService,
            IOptions<R2Options> r2Options,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before photos can be uploaded."]
                });
            }

            if (string.IsNullOrWhiteSpace(r2Options.Value.PublicBaseUrl))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2:PublicBaseUrl"] = ["PublicBaseUrl must be configured before photos can be uploaded."]
                });
            }

            var requestedName = normalizedName.Trim();
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["normalizedName"] = ["A normalized reciter name is required."]
                });
            }

            if (file.Length == 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["file"] = ["A non-empty image file is required."]
                });
            }

            try
            {
                var result = await photoService.UpdatePhotoAsync(requestedName, file, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (InvalidDataException exception)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["file"] = [exception.Message]
                });
            }
            catch (InvalidOperationException exception)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["reciter"] = [exception.Message]
                });
            }
        })
        .DisableAntiforgery()
        .WithName("UploadR2ReciterPhoto")
        .WithSummary("Uploads one reciter photo to R2 and updates reciters.json.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class R2ReciterEndpointLogCategory;
