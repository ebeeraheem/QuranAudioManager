using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.Reports;

public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/reports")
            .WithTags("Reports");

        group.MapGet("/summary", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var reciterCounts = await dbContext.Reciters
                .AsNoTracking()
                .GroupBy(reciter => reciter.CollectionKind)
                .Select(grouping => new
                {
                    Status = grouping.Key,
                    Count = grouping.Count()
                })
                .ToListAsync(cancellationToken);

            var fileRows = await dbContext.RecitationFiles
                .AsNoTracking()
                .Select(file => new
                {
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus
                })
                .ToListAsync(cancellationToken);

            var remoteObjectRows = await dbContext.RemoteObjects
                .AsNoTracking()
                .Select(remoteObject => new
                {
                    remoteObject.ParseStatus,
                    remoteObject.ParsedReciterName
                })
                .ToListAsync(cancellationToken);

            var jobCounts = await dbContext.Jobs
                .AsNoTracking()
                .GroupBy(job => new { job.Type, job.Status })
                .Select(grouping => new
                {
                    grouping.Key.Type,
                    grouping.Key.Status,
                    Count = grouping.Count()
                })
                .ToListAsync(cancellationToken);

            var summary = new
            {
                Reciters = new
                {
                    Total = reciterCounts.Sum(row => row.Count),
                    ByCollectionKind = ToCountMap(reciterCounts, row => row.Status.ToString(), row => row.Count)
                },
                Files = new
                {
                    Total = fileRows.Count,
                    ByLocalStatus = ToCountMap(fileRows, row => row.LocalStatus.ToString()),
                    ByValidationStatus = ToCountMap(fileRows, row => row.ValidationStatus.ToString()),
                    ByRemoteStatus = ToCountMap(fileRows, row => row.RemoteStatus.ToString()),
                    ReadyToUpload = fileRows.Count(row => row.ValidationStatus == ValidationStatus.ValidMp3 && row.RemoteStatus == RemoteStatus.UploadReady),
                    ValidationIssues = fileRows.Count(row =>
                        row.ValidationStatus != ValidationStatus.ValidMp3 &&
                        (row.RemoteStatus != RemoteStatus.Unknown || row.LocalStatus != LocalFileStatus.NotPlanned)),
                    Uploaded = fileRows.Count(row => row.RemoteStatus == RemoteStatus.Uploaded)
                },
                R2Inventory = new
                {
                    TotalObjects = remoteObjectRows.Count,
                    ParsedObjects = remoteObjectRows.Count(row => row.ParseStatus == ParseStatus.Parsed),
                    UnmatchedObjects = remoteObjectRows.Count(row => row.ParseStatus != ParseStatus.Parsed),
                    ParsedReciters = remoteObjectRows
                        .Where(row => row.ParseStatus == ParseStatus.Parsed && !string.IsNullOrWhiteSpace(row.ParsedReciterName))
                        .Select(row => row.ParsedReciterName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count()
                },
                Jobs = new
                {
                    Total = jobCounts.Sum(row => row.Count),
                    ByTypeAndStatus = jobCounts
                        .OrderBy(row => row.Type)
                        .ThenBy(row => row.Status)
                        .Select(row => new
                        {
                            Type = row.Type.ToString(),
                            Status = row.Status.ToString(),
                            row.Count
                        })
                        .ToList()
                }
            };

            logger.LogInformation("Returned report summary.");
            return Results.Ok(summary);
        })
        .WithName("GetReportSummary")
        .WithSummary("Returns high-level catalog, local file, R2, and job counts.");

        group.MapGet("/issues", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var partialReciters = await dbContext.Reciters
                .AsNoTracking()
                .Where(reciter => reciter.CollectionKind == CollectionKind.Partial)
                .OrderBy(reciter => reciter.DisplayName)
                .Select(reciter => new
                {
                    reciter.Id,
                    reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.DiscoveredSurahCount,
                    reciter.SourcePageUrl
                })
                .ToListAsync(cancellationToken);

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

            var catalogRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                orderby reciter.NormalizedName, file.SurahNumber
                select new
                {
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    file.Id,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus,
                    file.ErrorMessage
                })
                .ToListAsync(cancellationToken);

            var missingRemoteRows = catalogRows
                .Where(row => !parsedRemoteKeys.Contains(BuildRemoteLookupKey(row.NormalizedName, row.SurahNumber)))
                .ToList();

            var recitersMissingFromR2 = missingRemoteRows
                .GroupBy(row => new { row.ReciterId, row.ReciterName, row.NormalizedName })
                .Select(grouping => new
                {
                    grouping.Key.ReciterId,
                    grouping.Key.ReciterName,
                    grouping.Key.NormalizedName,
                    MissingFileCount = grouping.Count()
                })
                .OrderBy(row => row.NormalizedName)
                .ToList();

            var fileIssueRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where (
                        file.ValidationStatus != ValidationStatus.ValidMp3 &&
                        (file.RemoteStatus != RemoteStatus.Unknown ||
                            file.LocalStatus != LocalFileStatus.NotPlanned ||
                            file.LocalPath != null)
                    ) ||
                    file.LocalStatus == LocalFileStatus.DownloadFailed ||
                    file.RemoteStatus == RemoteStatus.UploadFailed
                orderby reciter.NormalizedName, file.SurahNumber
                select new FileIssueRow(
                    file.Id,
                    file.ReciterId,
                    reciter.DisplayName,
                    reciter.NormalizedName,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus,
                    file.ErrorMessage,
                    file.LastDownloadedAtUtc,
                    file.LastValidatedAtUtc,
                    file.LastUploadedAtUtc))
                .ToListAsync(cancellationToken);

            var issues = new
            {
                PartialReciters = partialReciters,
                RecitersMissingFromR2 = recitersMissingFromR2,
                FilesMissingLocally = SummarizeFileRows(fileIssueRows
                    .Where(row => row.ValidationStatus == ValidationStatus.MissingLocalFile)),
                FilesDownloadedButInvalid = SummarizeFileRows(fileIssueRows
                    .Where(row =>
                        row.LocalStatus is LocalFileStatus.Downloaded or LocalFileStatus.SkippedExisting &&
                        row.ValidationStatus is not ValidationStatus.ValidMp3 and not ValidationStatus.Pending and not ValidationStatus.MissingLocalFile)),
                PendingValidation = SummarizeFileRows(fileIssueRows
                    .Where(row => row.ValidationStatus == ValidationStatus.Pending)),
                DownloadFailures = SummarizeFileRows(fileIssueRows
                    .Where(row => row.LocalStatus == LocalFileStatus.DownloadFailed)),
                UploadFailures = SummarizeFileRows(fileIssueRows
                    .Where(row => row.RemoteStatus == RemoteStatus.UploadFailed))
            };

            logger.LogInformation(
                "Returned report issues. PartialReciters: {PartialReciterCount}; RecitersMissingFromR2: {MissingReciterCount}; FileIssueRows: {FileIssueCount}.",
                partialReciters.Count,
                recitersMissingFromR2.Count,
                fileIssueRows.Count);

            return Results.Ok(issues);
        })
        .WithName("GetReportIssues")
        .WithSummary("Returns reciter and file issues that need review or manual correction.");

        endpoints.MapGet("/api/reciters/{normalizedName}/reports/issues", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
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

            var reciter = await dbContext.Reciters
                .AsNoTracking()
                .Where(reciter => reciter.NormalizedName == requestedReciterName)
                .Select(reciter => new
                {
                    reciter.Id,
                    reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    reciter.SourcePageUrl
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (reciter is null)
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

            var catalogRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciterRow in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciterRow.Id
                where reciterRow.NormalizedName == requestedReciterName
                orderby file.SurahNumber
                select new FileIssueRow(
                    file.Id,
                    file.ReciterId,
                    reciterRow.DisplayName,
                    reciterRow.NormalizedName,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus,
                    file.ErrorMessage,
                    file.LastDownloadedAtUtc,
                    file.LastValidatedAtUtc,
                    file.LastUploadedAtUtc))
                .ToListAsync(cancellationToken);

            var missingRemoteRows = catalogRows
                .Where(row => !parsedRemoteKeys.Contains(BuildRemoteLookupKey(row.NormalizedName, row.SurahNumber)))
                .ToList();

            var fileIssueRows = catalogRows
                .Where(row =>
                    (
                        row.ValidationStatus != ValidationStatus.ValidMp3 &&
                        (row.RemoteStatus != RemoteStatus.Unknown ||
                            row.LocalStatus != LocalFileStatus.NotPlanned ||
                            row.LocalPath != null)
                    ) ||
                    row.LocalStatus == LocalFileStatus.DownloadFailed ||
                    row.RemoteStatus == RemoteStatus.UploadFailed)
                .ToList();

            var issues = new
            {
                Reciter = reciter,
                MissingFromR2 = missingRemoteRows,
                FilesMissingLocally = fileIssueRows
                    .Where(row => row.ValidationStatus == ValidationStatus.MissingLocalFile)
                    .ToList(),
                FilesDownloadedButInvalid = fileIssueRows
                    .Where(row =>
                        row.LocalStatus is LocalFileStatus.Downloaded or LocalFileStatus.SkippedExisting &&
                        row.ValidationStatus is not ValidationStatus.ValidMp3 and not ValidationStatus.Pending and not ValidationStatus.MissingLocalFile)
                    .ToList(),
                PendingValidation = fileIssueRows
                    .Where(row => row.ValidationStatus == ValidationStatus.Pending)
                    .ToList(),
                DownloadFailures = fileIssueRows
                    .Where(row => row.LocalStatus == LocalFileStatus.DownloadFailed)
                    .ToList(),
                UploadFailures = fileIssueRows
                    .Where(row => row.RemoteStatus == RemoteStatus.UploadFailed)
                    .ToList()
            };

            logger.LogInformation(
                "Returned report issues for reciter {NormalizedName}. MissingFromR2: {MissingFromR2Count}; FileIssueRows: {FileIssueCount}.",
                requestedReciterName,
                missingRemoteRows.Count,
                fileIssueRows.Count);

            return Results.Ok(issues);
        })
        .WithTags("Reports")
        .WithName("GetReciterReportIssues")
        .WithSummary("Returns file-level issues for one reciter.");

        group.MapGet("/ready-to-upload", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var readyToUploadRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where file.ValidationStatus == ValidationStatus.ValidMp3 &&
                    file.RemoteStatus == RemoteStatus.UploadReady
                orderby reciter.NormalizedName, file.SurahNumber
                select new
                {
                    file.Id,
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus,
                    file.LastValidatedAtUtc
                })
                .ToListAsync(cancellationToken);

            var readyToUpload = readyToUploadRows
                .GroupBy(row => new
                {
                    row.ReciterId,
                    row.ReciterName,
                    row.NormalizedName,
                    row.CollectionKind,
                    row.DiscoveredSurahCount
                })
                .Select(grouping => new
                {
                    grouping.Key.ReciterId,
                    grouping.Key.ReciterName,
                    grouping.Key.NormalizedName,
                    grouping.Key.CollectionKind,
                    grouping.Key.DiscoveredSurahCount,
                    ReadyToUploadCount = grouping.Count(),
                    LastValidatedAtUtc = grouping.Max(row => row.LastValidatedAtUtc)
                })
                .OrderBy(row => row.NormalizedName)
                .ToList();

            logger.LogInformation(
                "Returned {ReadyToUploadReciterCount} reciters with {ReadyToUploadFileCount} files ready to upload.",
                readyToUpload.Count,
                readyToUploadRows.Count);
            return Results.Ok(readyToUpload);
        })
        .WithName("GetReportReadyToUpload")
        .WithSummary("Returns reciter-level counts for validated local files that are ready to upload to R2.");

        endpoints.MapGet("/api/reciters/{normalizedName}/reports/ready-to-upload", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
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

            var readyToUpload = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where reciter.NormalizedName == requestedReciterName &&
                    file.ValidationStatus == ValidationStatus.ValidMp3 &&
                    file.RemoteStatus == RemoteStatus.UploadReady
                orderby file.SurahNumber
                select new
                {
                    file.Id,
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.LocalStatus,
                    file.ValidationStatus,
                    file.RemoteStatus,
                    file.LastValidatedAtUtc
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation(
                "Returned {ReadyToUploadCount} files ready to upload for reciter {NormalizedName}.",
                readyToUpload.Count,
                requestedReciterName);
            return Results.Ok(readyToUpload);
        })
        .WithTags("Reports")
        .WithName("GetReciterReportReadyToUpload")
        .WithSummary("Returns one reciter's validated local files that are ready to upload to R2.");

        group.MapGet("/uploaded", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var uploadedRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where file.RemoteStatus == RemoteStatus.Uploaded
                orderby reciter.NormalizedName, file.SurahNumber
                select new
                {
                    file.Id,
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    reciter.CollectionKind,
                    reciter.DiscoveredSurahCount,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.RemoteStatus,
                    file.LastUploadedAtUtc
                })
                .ToListAsync(cancellationToken);

            var uploaded = uploadedRows
                .GroupBy(row => new
                {
                    row.ReciterId,
                    row.ReciterName,
                    row.NormalizedName,
                    row.CollectionKind,
                    row.DiscoveredSurahCount
                })
                .Select(grouping => new
                {
                    grouping.Key.ReciterId,
                    grouping.Key.ReciterName,
                    grouping.Key.NormalizedName,
                    grouping.Key.CollectionKind,
                    grouping.Key.DiscoveredSurahCount,
                    UploadedCount = grouping.Count(),
                    LastUploadedAtUtc = grouping.Max(row => row.LastUploadedAtUtc)
                })
                .OrderBy(row => row.NormalizedName)
                .ToList();

            logger.LogInformation(
                "Returned {UploadedReciterCount} reciters with {UploadedFileCount} uploaded files.",
                uploaded.Count,
                uploadedRows.Count);
            return Results.Ok(uploaded);
        })
        .WithName("GetReportUploaded")
        .WithSummary("Returns reciter-level counts for files uploaded through the app workflow.");

        endpoints.MapGet("/api/reciters/{normalizedName}/reports/uploaded", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            ILogger<ReportEndpointLogCategory> logger,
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

            var uploaded = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where reciter.NormalizedName == requestedReciterName &&
                    file.RemoteStatus == RemoteStatus.Uploaded
                orderby file.SurahNumber
                select new
                {
                    file.Id,
                    file.ReciterId,
                    ReciterName = reciter.DisplayName,
                    reciter.NormalizedName,
                    file.SurahNumber,
                    file.SurahName,
                    file.LocalPath,
                    file.RemoteStatus,
                    file.LastUploadedAtUtc
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation(
                "Returned {UploadedCount} uploaded files for reciter {NormalizedName}.",
                uploaded.Count,
                requestedReciterName);
            return Results.Ok(uploaded);
        })
        .WithTags("Reports")
        .WithName("GetReciterReportUploaded")
        .WithSummary("Returns one reciter's files uploaded through the app workflow.");

        return endpoints;
    }

    private static Dictionary<string, int> ToCountMap<T>(
        IEnumerable<T> rows,
        Func<T, string> keySelector)
    {
        return rows
            .GroupBy(keySelector, StringComparer.OrdinalIgnoreCase)
            .OrderBy(grouping => grouping.Key)
            .ToDictionary(grouping => grouping.Key, grouping => grouping.Count(), StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, int> ToCountMap<T>(
        IEnumerable<T> rows,
        Func<T, string> keySelector,
        Func<T, int> countSelector)
    {
        return rows
            .OrderBy(keySelector)
            .ToDictionary(keySelector, countSelector, StringComparer.OrdinalIgnoreCase);
    }

    private static List<ReciterIssueSummary> SummarizeFileRows(IEnumerable<FileIssueRow> rows)
    {
        return rows
            .GroupBy(row => new { row.ReciterId, row.ReciterName, row.NormalizedName })
            .Select(grouping => new ReciterIssueSummary(
                grouping.Key.ReciterId,
                grouping.Key.ReciterName,
                grouping.Key.NormalizedName,
                grouping.Count()))
            .OrderBy(row => row.NormalizedName)
            .ToList();
    }

    private static string BuildRemoteLookupKey(string normalizedReciterName, int surahNumber)
    {
        return $"{normalizedReciterName}|{surahNumber:D3}";
    }

    public sealed record FileIssueRow(
        long Id,
        long ReciterId,
        string ReciterName,
        string NormalizedName,
        int SurahNumber,
        string SurahName,
        string? LocalPath,
        LocalFileStatus LocalStatus,
        ValidationStatus ValidationStatus,
        RemoteStatus RemoteStatus,
        string? ErrorMessage,
        DateTimeOffset? LastDownloadedAtUtc,
        DateTimeOffset? LastValidatedAtUtc,
        DateTimeOffset? LastUploadedAtUtc);

    public sealed record ReciterIssueSummary(
        long ReciterId,
        string ReciterName,
        string NormalizedName,
        int IssueCount);
}

public sealed class ReportEndpointLogCategory;
