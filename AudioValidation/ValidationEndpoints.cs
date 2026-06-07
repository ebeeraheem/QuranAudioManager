using Hangfire;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;

namespace QuranAudioManager.AudioValidation;

public static class ValidationEndpoints
{
    public static IEndpointRouteBuilder MapValidationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/validation")
            .WithTags("Validation");

        group.MapPost("/run", async (
            QuranAudioManagerDbContext dbContext,
            IBackgroundJobClient backgroundJobClient,
            ILogger<ValidationEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var job = new AppJob
            {
                Type = JobType.Validation,
                Status = JobStatus.Queued
            };

            dbContext.Jobs.Add(job);
            await dbContext.SaveChangesAsync(cancellationToken);

            var hangfireJobId = backgroundJobClient.Enqueue<LocalAudioValidationService>(
                service => service.RunValidationAsync(job.Id));

            job.HangfireJobId = hangfireJobId;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = "Local audio validation job queued."
            });

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Validation job {JobId} queued with Hangfire job {HangfireJobId}.",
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
        .WithName("StartValidation")
        .WithSummary("Queues local audio validation for downloaded or manually supplied files.");

        group.MapGet("/issues", async (
            QuranAudioManagerDbContext dbContext,
            ILogger<ValidationEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var issueRows = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where file.ValidationStatus != ValidationStatus.ValidMp3 &&
                    (file.RemoteStatus == RemoteStatus.MissingFromR2 ||
                        file.RemoteStatus == RemoteStatus.UploadReady ||
                        file.LocalStatus != LocalFileStatus.NotPlanned ||
                        file.LocalPath != null)
                orderby file.ValidationStatus, reciter.NormalizedName, file.SurahNumber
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
                    file.ErrorMessage,
                    file.LastDownloadedAtUtc,
                    file.LastValidatedAtUtc
                })
                .ToListAsync(cancellationToken);

            var issues = issueRows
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
                    IssueCount = grouping.Count()
                })
                .OrderBy(row => row.NormalizedName)
                .ToList();

            logger.LogInformation(
                "Returned {ValidationIssueReciterCount} reciters with {ValidationIssueCount} validation issues.",
                issues.Count,
                issueRows.Count);
            return Results.Ok(issues);
        })
        .WithName("GetValidationIssues")
        .WithSummary("Returns reciter-level counts for local audio files that are missing, invalid, unreadable, or still pending validation.");

        endpoints.MapGet("/api/reciters/{normalizedName}/validation/issues", async (
            string normalizedName,
            QuranAudioManagerDbContext dbContext,
            ILogger<ValidationEndpointLogCategory> logger,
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

            var issues = await (
                from file in dbContext.RecitationFiles.AsNoTracking()
                join reciter in dbContext.Reciters.AsNoTracking()
                    on file.ReciterId equals reciter.Id
                where reciter.NormalizedName == requestedReciterName &&
                    file.ValidationStatus != ValidationStatus.ValidMp3 &&
                    (file.RemoteStatus == RemoteStatus.MissingFromR2 ||
                        file.RemoteStatus == RemoteStatus.UploadReady ||
                        file.LocalStatus != LocalFileStatus.NotPlanned ||
                        file.LocalPath != null)
                orderby file.ValidationStatus, file.SurahNumber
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
                    file.ErrorMessage,
                    file.LastDownloadedAtUtc,
                    file.LastValidatedAtUtc
                })
                .ToListAsync(cancellationToken);

            logger.LogInformation(
                "Returned {ValidationIssueCount} validation issues for reciter {NormalizedName}.",
                issues.Count,
                requestedReciterName);
            return Results.Ok(issues);
        })
        .WithTags("Validation")
        .WithName("GetReciterValidationIssues")
        .WithSummary("Returns one reciter's local audio files that are missing, invalid, unreadable, or still pending validation.");

        endpoints.MapPatch("/api/files/{id:long}/manual-status", async (
            long id,
            ManualFileStatusRequest request,
            QuranAudioManagerDbContext dbContext,
            ILocalStoragePaths storagePaths,
            ILogger<ValidationEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            var file = await dbContext.RecitationFiles
                .FirstOrDefaultAsync(file => file.Id == id, cancellationToken);
            if (file is null)
            {
                logger.LogInformation("Manual file status update rejected because file {FileId} was not found.", id);
                return Results.NotFound();
            }

            var changed = false;
            if (request.LocalPath is not null)
            {
                if (!TryResolveAudioPath(request.LocalPath, storagePaths, out var resolvedPath, out var error))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["localPath"] = [error]
                    });
                }

                file.LocalPath = resolvedPath;
                changed = true;
            }

            if (request.LocalStatus is not null)
            {
                if (!TryParseEnum<LocalFileStatus>(request.LocalStatus, out var localStatus))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["localStatus"] = [$"'{request.LocalStatus}' is not a valid local file status."]
                    });
                }

                file.LocalStatus = localStatus;
                changed = true;
            }

            if (request.ValidationStatus is not null)
            {
                if (!TryParseEnum<ValidationStatus>(request.ValidationStatus, out var validationStatus))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["validationStatus"] = [$"'{request.ValidationStatus}' is not a valid validation status."]
                    });
                }

                file.ValidationStatus = validationStatus;
                file.LastValidatedAtUtc = DateTimeOffset.UtcNow;
                changed = true;
            }

            if (request.ErrorMessage is not null)
            {
                file.ErrorMessage = string.IsNullOrWhiteSpace(request.ErrorMessage)
                    ? null
                    : request.ErrorMessage.Trim();
                changed = true;
            }

            if (!changed)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["request"] = ["At least one supported field must be supplied."]
                });
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Manual file status updated for file {FileId}. LocalStatus: {LocalStatus}; ValidationStatus: {ValidationStatus}.",
                file.Id,
                file.LocalStatus,
                file.ValidationStatus);

            return Results.Ok(new
            {
                file.Id,
                file.LocalPath,
                file.LocalStatus,
                file.ValidationStatus,
                file.RemoteStatus,
                file.ErrorMessage,
                file.LastValidatedAtUtc
            });
        })
        .WithTags("Validation")
        .WithName("UpdateManualFileStatus")
        .WithSummary("Updates local file status metadata after manual correction.");

        return endpoints;
    }

    private static bool TryResolveAudioPath(
        string rawPath,
        ILocalStoragePaths storagePaths,
        out string resolvedPath,
        out string error)
    {
        resolvedPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Local path cannot be empty.";
            return false;
        }

        var audioRoot = Path.GetFullPath(storagePaths.GetRuntimePaths().AudioRoot);
        var candidatePath = Path.IsPathRooted(rawPath)
            ? rawPath
            : Path.Combine(audioRoot, rawPath);

        resolvedPath = Path.GetFullPath(candidatePath);
        if (!IsPathUnderRoot(resolvedPath, audioRoot))
        {
            error = "Local path must resolve under the configured audio root.";
            return false;
        }

        return true;
    }

    private static bool IsPathUnderRoot(string path, string root)
    {
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseEnum<TEnum>(string rawValue, out TEnum value)
        where TEnum : struct, Enum
    {
        return Enum.TryParse(rawValue.Trim(), ignoreCase: true, out value) &&
            Enum.IsDefined(value);
    }

    private sealed record ManualFileStatusRequest(
        string? LocalPath,
        string? LocalStatus,
        string? ValidationStatus,
        string? ErrorMessage);
}

public sealed class ValidationEndpointLogCategory;
