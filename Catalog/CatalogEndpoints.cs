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
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("QuranAudioManager.CatalogEndpoints");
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
            ILoggerFactory loggerFactory,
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

            loggerFactory
                .CreateLogger("QuranAudioManager.CatalogEndpoints")
                .LogInformation("Returned {ReciterCount} catalog reciters.", reciters.Count);

            return Results.Ok(reciters);
        })
        .WithName("GetCatalogReciters")
        .WithSummary("Returns discovered QuranicAudio reciters.");

        group.MapGet("/reciters/{id:long}", async (
            long id,
            QuranAudioManagerDbContext dbContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("QuranAudioManager.CatalogEndpoints");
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
                    reciter.LastSeenAtUtc,
                    Files = reciter.Files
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
                        .ToArray()
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (reciter is null)
            {
                logger.LogInformation("Catalog reciter {ReciterId} was not found.", id);
                return Results.NotFound();
            }

            logger.LogInformation(
                "Returned catalog reciter {ReciterId} ({NormalizedName}) with {FileCount} files.",
                reciter.Id,
                reciter.NormalizedName,
                reciter.Files.Length);

            return Results.Ok(reciter);
        })
        .WithName("GetCatalogReciter")
        .WithSummary("Returns one discovered reciter and its discovered files.");

        group.MapGet("/missing-from-r2", async (
            QuranAudioManagerDbContext dbContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var parsedRemoteObjects = dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject => remoteObject.ParseStatus == ParseStatus.Parsed);

            var missing = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where !parsedRemoteObjects.Any(remoteObject =>
                    remoteObject.ParsedReciterName == reciter.NormalizedName &&
                    remoteObject.ParsedSurahNumber == file.SurahNumber)
                orderby reciter.NormalizedName, file.SurahNumber
                select new
                {
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    file.Id,
                    file.SurahNumber,
                    file.SurahName,
                    file.DurationText,
                    file.SourceDownloadUrl,
                    file.SourceExtension
                })
                .ToListAsync(cancellationToken);

            loggerFactory
                .CreateLogger("QuranAudioManager.CatalogEndpoints")
                .LogInformation("Returned {MissingFileCount} catalog files missing from parsed R2 inventory.", missing.Count);

            return Results.Ok(missing);
        })
        .WithName("GetCatalogMissingFromR2")
        .WithSummary("Returns discovered catalog files that are not present in parsed R2 inventory.");

        return endpoints;
    }
}
