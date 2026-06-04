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
            CancellationToken cancellationToken) =>
        {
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

            return Results.Ok(reciters);
        })
        .WithName("GetCatalogReciters")
        .WithSummary("Returns discovered QuranicAudio reciters.");

        group.MapGet("/reciters/{id:long}", async (
            long id,
            QuranAudioManagerDbContext dbContext,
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
                .SingleOrDefaultAsync(cancellationToken);

            return reciter is null ? Results.NotFound() : Results.Ok(reciter);
        })
        .WithName("GetCatalogReciter")
        .WithSummary("Returns one discovered reciter and its discovered files.");

        group.MapGet("/missing-from-r2", async (
            QuranAudioManagerDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            var remoteKeys = dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject => remoteObject.ParseStatus == ParseStatus.Parsed)
                .Select(remoteObject => new
                {
                    remoteObject.ParsedReciterName,
                    remoteObject.ParsedSurahNumber
                });

            var missing = await dbContext.RecitationFiles
                .AsNoTracking()
                .Where(file => !remoteKeys.Any(remoteObject =>
                    remoteObject.ParsedReciterName == file.Reciter!.NormalizedName &&
                    remoteObject.ParsedSurahNumber == file.SurahNumber))
                .OrderBy(file => file.Reciter!.NormalizedName)
                .ThenBy(file => file.SurahNumber)
                .Select(file => new
                {
                    file.ReciterId,
                    ReciterName = file.Reciter!.DisplayName,
                    file.Reciter.NormalizedName,
                    file.Id,
                    file.SurahNumber,
                    file.SurahName,
                    file.DurationText,
                    file.SourceDownloadUrl,
                    file.SourceExtension
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(missing);
        })
        .WithName("GetCatalogMissingFromR2")
        .WithSummary("Returns discovered catalog files that are not present in parsed R2 inventory.");

        return endpoints;
    }
}
