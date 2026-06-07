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

        group.MapGet("/missing-from-r2", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<CatalogEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var parsedRemoteObjects = await dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject =>
                    remoteObject.ParseStatus == ParseStatus.Parsed &&
                    remoteObject.ParsedReciterName != null &&
                    remoteObject.ParsedSurahNumber != null)
                .Select(remoteObject => new
                {
                    remoteObject.ParsedReciterName,
                    remoteObject.ParsedSurahNumber
                })
                .ToListAsync(cancellationToken);

            var parsedRemoteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var remoteObject in parsedRemoteObjects)
            {
                if (string.IsNullOrWhiteSpace(remoteObject.ParsedReciterName) ||
                    remoteObject.ParsedSurahNumber is not { } surahNumber)
                {
                    continue;
                }

                parsedRemoteKeys.Add(BuildRemoteLookupKey(remoteObject.ParsedReciterName, surahNumber));
            }

            var catalogFiles = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                orderby reciter.NormalizedName, file.SurahNumber
                select new
                {
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    file.Id,
                    file.SurahNumber,
                    file.SurahName,
                    file.DurationText,
                    file.SourceDownloadUrl,
                    file.SourceExtension
                })
                .ToListAsync(cancellationToken);

            var missing = catalogFiles
                .Where(file => !parsedRemoteKeys.Contains(BuildRemoteLookupKey(file.NormalizedName, file.SurahNumber)))
                .ToList();

            var reciters = missing
                .GroupBy(file => new
                {
                    file.ReciterId,
                    file.ReciterName,
                    file.NormalizedName,
                    file.CollectionKind,
                    file.DiscoveredSurahCount
                })
                .Select(grouping => new
                {
                    grouping.Key.ReciterId,
                    grouping.Key.ReciterName,
                    grouping.Key.NormalizedName,
                    grouping.Key.CollectionKind,
                    grouping.Key.DiscoveredSurahCount,
                    MissingFileCount = grouping.Count()
                })
                .OrderBy(row => row.NormalizedName)
                .ToList();

            logger.LogInformation(
                "Returned {MissingReciterCount} reciters with {MissingFileCount} catalog files missing from parsed R2 inventory.",
                reciters.Count,
                missing.Count);

            return Results.Ok(reciters);
        })
        .WithName("GetCatalogMissingFromR2")
        .WithSummary("Returns reciter-level counts for catalog files that are not present in parsed R2 inventory.");

        endpoints.MapGet("/api/reciters/{normalizedName}/catalog/missing-from-r2", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            ILogger<CatalogEndpointLogCategory> logger,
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
                return Results.NotFound();
            }

            var parsedRemoteObjects = await dbContext.RemoteObjects
                .AsNoTracking()
                .Where(remoteObject =>
                    remoteObject.ParseStatus == ParseStatus.Parsed &&
                    remoteObject.ParsedReciterName != null &&
                    remoteObject.ParsedSurahNumber != null)
                .Select(remoteObject => new
                {
                    remoteObject.ParsedReciterName,
                    remoteObject.ParsedSurahNumber
                })
                .ToListAsync(cancellationToken);

            var parsedRemoteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var remoteObject in parsedRemoteObjects)
            {
                if (string.IsNullOrWhiteSpace(remoteObject.ParsedReciterName) ||
                    remoteObject.ParsedSurahNumber is not { } surahNumber)
                {
                    continue;
                }

                parsedRemoteKeys.Add(BuildRemoteLookupKey(remoteObject.ParsedReciterName, surahNumber));
            }

            var catalogFiles = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where reciter.NormalizedName == requestedReciterName
                orderby file.SurahNumber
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

            var missing = catalogFiles
                .Where(file => !parsedRemoteKeys.Contains(BuildRemoteLookupKey(file.NormalizedName, file.SurahNumber)))
                .ToList();

            logger.LogInformation(
                "Returned {MissingFileCount} catalog files missing from parsed R2 inventory for reciter {NormalizedName}.",
                missing.Count,
                requestedReciterName);

            return Results.Ok(missing);
        })
        .WithTags("Catalog")
        .WithName("GetReciterCatalogMissingFromR2")
        .WithSummary("Returns one reciter's catalog files that are not present in parsed R2 inventory.");

        return endpoints;
    }

    private static string BuildRemoteLookupKey(string normalizedReciterName, int surahNumber)
    {
        return $"{normalizedReciterName}|{surahNumber:D3}";
    }
}

public sealed class CatalogEndpointLogCategory;
