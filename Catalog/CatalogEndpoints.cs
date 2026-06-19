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

        group.MapGet("/summary", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<CatalogEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var reciterCounts = await dbContext.Reciters
                .AsNoTracking()
                .GroupBy(reciter => reciter.CollectionKind)
                .Select(grouping => new
                {
                    CollectionKind = grouping.Key,
                    Count = grouping.Count()
                })
                .ToListAsync(cancellationToken);

            var lastSyncAttemptAtUtc = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Type == JobType.CatalogSync)
                .OrderByDescending(job => job.CreatedAtUtc)
                .Select(job => (DateTimeOffset?)job.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            var lastSuccessfulSyncAtUtc = await dbContext.Jobs
                .AsNoTracking()
                .Where(job => job.Type == JobType.CatalogSync && job.Status == JobStatus.Completed)
                .OrderByDescending(job => job.CompletedAtUtc ?? job.CreatedAtUtc)
                .Select(job => job.CompletedAtUtc ?? job.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            var completeReciters = reciterCounts
                .Where(row => row.CollectionKind == CollectionKind.Complete)
                .Sum(row => row.Count);
            var partialReciters = reciterCounts
                .Where(row => row.CollectionKind != CollectionKind.Complete)
                .Sum(row => row.Count);
            var totalReciters = reciterCounts.Sum(row => row.Count);

            logger.LogInformation(
                "Returned catalog summary. Total: {TotalReciters}; Complete: {CompleteReciters}; Partial: {PartialReciters}.",
                totalReciters,
                completeReciters,
                partialReciters);

            return Results.Ok(new
            {
                TotalReciters = totalReciters,
                CompleteReciters = completeReciters,
                PartialReciters = partialReciters,
                LastSyncAttemptAtUtc = lastSyncAttemptAtUtc,
                LastSuccessfulSyncAtUtc = lastSuccessfulSyncAtUtc
            });
        })
        .WithName("GetCatalogSummary")
        .WithSummary("Returns catalog reciter counts and catalog sync timestamps.");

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
