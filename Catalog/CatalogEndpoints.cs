using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.Catalog;

public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/catalog")
            .WithTags("Catalog");

        group.MapPost("/sync", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<CatalogEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            logger.LogInformation("Catalog sync enqueue requested.");

            var job = new AppJob
            {
                Type = JobType.CatalogSync,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<QuranicAudioCatalogService>(
                service => service.RunCatalogSyncAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = "QuranicAudio catalog sync queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Catalog sync job {JobId} queued with Hangfire job {HangfireJobId}.",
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
        .WithName("StartCatalogSync")
        .WithSummary("Queues a QuranicAudio catalog sync job.")
        .WithDescription("Discovers QuranicAudio reciters and direct download links, then stores the catalog in SQL Server.");

        group.MapGet("/reciters", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<CatalogEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var reciters = await dbContext.Reciters
                .AsNoTracking()
                .OrderBy(reciter => reciter.DisplayName)
                .Select(reciter => new
                {
                    reciter.Id,
                    reciter.SourceSiteId,
                    reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.SourcePageUrl,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    reciter.FirstSeenAtUtc,
                    reciter.LastSeenAtUtc
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation("Returned {ReciterCount} catalog reciters.", reciters.Count);

            return Results.Ok(reciters);
        })
        .WithName("GetCatalogReciters")
        .WithSummary("Returns discovered QuranicAudio reciters.");

        group.MapGet("/reciters/{id:long}", async (
            long id,
            QuranAudioManagerDbContext dbContext,
            ILogger<CatalogEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var reciter = await dbContext.Reciters
                .AsNoTracking()
                .Where(reciter => reciter.Id == id)
                .Select(reciter => new
                {
                    reciter.Id,
                    reciter.SourceSiteId,
                    reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.SourcePageUrl,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    reciter.FirstSeenAtUtc,
                    reciter.LastSeenAtUtc
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (reciter is null)
            {
                logger.LogWarning("Catalog reciter {ReciterId} was not found.", id);
                return Results.NotFound();
            }

            var files = await dbContext.RecitationFiles
                .AsNoTracking()
                .Where(file => file.ReciterId == reciter.Id)
                .OrderBy(file => file.SurahNumber)
                .Select(file => new
                {
                    file.Id,
                    file.SurahNumber,
                    file.SurahName,
                    file.DurationText,
                    file.SourceDownloadUrl,
                    file.SourceExtension,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation(
                "Returned catalog reciter {ReciterId} ({NormalizedName}) with {FileCount} files.",
                reciter.Id,
                reciter.NormalizedName,
                files.Count);

            return Results.Ok(new
            {
                reciter.Id,
                reciter.SourceSiteId,
                reciter.DisplayName,
                reciter.NormalizedName,
                reciter.SourcePageUrl,
                reciter.CollectionKind,
                reciter.DiscoveredSurahCount,
                reciter.FirstSeenAtUtc,
                reciter.LastSeenAtUtc,
                Files = files
            });
        })
        .WithName("GetCatalogReciter")
        .WithSummary("Returns one discovered reciter and its discovered files.");

        return endpoints;
    }
}

public sealed class CatalogEndpointLogCategory;
