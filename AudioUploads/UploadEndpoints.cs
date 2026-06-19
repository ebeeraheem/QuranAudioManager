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
        var group = endpoints.MapGroup("/api/uploads")
            .WithTags("Uploads");

        group.MapPost("", async (
            bool? includePartialRecitations,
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
                includePartialRecitations: includePartialRecitations ?? false,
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
                includePartialRecitations: true,
                cancellationToken);
        })
        .WithTags("Uploads")
        .WithName("StartReciterUploads")
        .WithSummary("Queues uploads for one reciter's validated local MP3 files missing from R2.");

        endpoints.MapPost("/api/reciters/{normalizedName}/local-audio/import", async (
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
        .WithTags("Uploads")
        .WithName("ImportReciterLocalAudio")
        .WithSummary("Dry-runs or imports local MP3 files for one manually sourced reciter.");

        return endpoints;
    }

    private static async Task<IResult> QueueUploadJobAsync(
        QuranAudioManagerDbContext dbContext,
        IBackgroundJobClient backgroundJobClient,
        ConfigR2Options r2Options,
        ILogger<UploadEndpointLogCategory> logger,
        string? requestedReciterName,
        bool includePartialRecitations,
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
            RequestedReciterName = requestedReciterName,
            IncludePartialRecitations = includePartialRecitations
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
                ? $"Validated audio upload job queued. Include partial recitations: {includePartialRecitations}."
                : $"Validated audio upload job queued for reciter '{requestedReciterName}'."
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Upload job {JobId} queued with Hangfire job {HangfireJobId}. Requested reciter: {RequestedReciterName}.",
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

    private static bool IsR2Configured(ConfigR2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class UploadEndpointLogCategory;
