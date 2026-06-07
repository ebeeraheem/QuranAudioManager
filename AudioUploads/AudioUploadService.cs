using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Domain;
using QuranAudioManager.Jobs;
using QuranAudioManager.Persistence;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.AudioUploads;

public sealed class AudioUploadService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    IOptions<ConfigR2Options> options,
    BackgroundOperationThrottles throttles,
    ILogger<AudioUploadService> logger)
{
    private const string AudioMpegContentType = "audio/mpeg";
    private readonly ConfigR2Options _options = options.Value;

    public async Task RunUploadAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("Upload job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning(
                "Upload job {JobId} is in status {JobStatus} and cannot be started.",
                jobId,
                job.Status);
            return;
        }

        logger.LogInformation(
            "Upload job {JobId} started. Requested reciter: {RequestedReciterName}.",
            jobId,
            job.RequestedReciterName);

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = job.RequestedReciterName is null
                ? "Validated audio upload started."
                : $"Validated audio upload started for reciter '{job.RequestedReciterName}'."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var candidates = await LoadUploadCandidatesAsync(
                job.RequestedReciterName,
                job.IncludePartialRecitations,
                CancellationToken.None);
            job.TotalCount = candidates.Count;
            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Upload job {JobId} selected {CandidateCount} upload-ready files.",
                jobId,
                candidates.Count);

            var results = new List<UploadResult>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                var result = await ProcessCandidateAsync(job.Id, candidate, CancellationToken.None);
                results.Add(result);
            }

            job.SucceededCount = results.Count(result => result.Status == RemoteStatus.Uploaded);
            job.SkippedCount = results.Count(result => result.Status == RemoteStatus.ExistsInR2);
            job.FailedCount = results.Count(result => result.Status == RemoteStatus.UploadFailed);
            var cancellationRequestedAtUtc = await GetCancellationRequestedAtUtcAsync(job.Id, CancellationToken.None);
            job.CancellationRequestedAtUtc = cancellationRequestedAtUtc;
            job.Status = cancellationRequestedAtUtc is not null
                ? JobStatus.Cancelled
                : job.FailedCount == 0 ? JobStatus.Completed : JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;

            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = job.Status == JobStatus.Completed ? JobEventSeverity.Information : JobEventSeverity.Warning,
                Message = job.Status == JobStatus.Cancelled
                    ? $"Upload cancelled. {job.SucceededCount} uploaded, {job.SkippedCount} skipped, {job.FailedCount} failed before cancellation."
                    : $"Upload finished. {job.SucceededCount} uploaded, {job.SkippedCount} skipped, {job.FailedCount} failed."
            });

            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Upload job {JobId} finished with status {JobStatus}. Uploaded: {SucceededCount}; Skipped: {SkippedCount}; Failed: {FailedCount}.",
                jobId,
                job.Status,
                job.SucceededCount,
                job.SkippedCount,
                job.FailedCount);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Upload job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"Upload failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<IReadOnlyList<UploadCandidate>> LoadUploadCandidatesAsync(
        string? requestedReciterName,
        bool includePartialRecitations,
        CancellationToken cancellationToken)
    {
        var query =
            from file in dbContext.RecitationFiles.AsNoTracking()
            join reciter in dbContext.Reciters.AsNoTracking()
                on file.ReciterId equals reciter.Id
            where file.ValidationStatus == ValidationStatus.ValidMp3 &&
                file.RemoteStatus == RemoteStatus.UploadReady &&
                file.LocalPath != null
            select new
            {
                file.Id,
                file.LocalPath,
                file.SurahNumber,
                file.SurahName,
                ReciterDisplayName = reciter.DisplayName,
                reciter.NormalizedName,
                reciter.CollectionKind
            };

        if (!string.IsNullOrWhiteSpace(requestedReciterName))
        {
            query = query.Where(row => row.NormalizedName == requestedReciterName);
        }
        else if (!includePartialRecitations)
        {
            query = query.Where(row => row.CollectionKind == CollectionKind.Complete);
        }

        var rows = await query
            .OrderBy(row => row.NormalizedName)
            .ThenBy(row => row.SurahNumber)
            .ToListAsync(cancellationToken);

        var candidates = new List<UploadCandidate>(rows.Count);
        
        foreach (var row in rows.Where(row => !string.IsNullOrWhiteSpace(row.LocalPath)))
        {
            candidates.Add(new UploadCandidate(
                row.Id,
                row.LocalPath,
                BuildObjectKey(_options.KeyPrefix, row.NormalizedName, row.SurahNumber),
                row.SurahNumber,
                row.SurahName,
                row.ReciterDisplayName,
                row.NormalizedName));
        }

        return candidates;
    }

    private async Task<UploadResult> ProcessCandidateAsync(
        long jobId,
        UploadCandidate candidate,
        CancellationToken cancellationToken)
    {
        var file = await dbContext.RecitationFiles
            .FirstOrDefaultAsync(file => file.Id == candidate.FileId, cancellationToken);
        if (file is null)
        {
            logger.LogWarning(
                "Upload job {JobId} could not update file {FileId}; file was not found.",
                jobId,
                candidate.FileId);

            return UploadResult.Failed("File was not found in the database.");
        }

        try
        {
            using var throttle = await throttles.WaitForUploadSlotAsync(cancellationToken);
            var existingObject = await FindRemoteObjectAsync(candidate.ObjectKey, cancellationToken);
            if (existingObject is not null)
            {
                file.RemoteStatus = RemoteStatus.ExistsInR2;
                file.ErrorMessage = null;
                await UpsertRemoteObjectAsync(candidate, existingObject, DateTimeOffset.UtcNow, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);

                logger.LogInformation(
                    "Upload job {JobId} skipped file {FileId}; R2 object {ObjectKey} already exists.",
                    jobId,
                    candidate.FileId,
                    candidate.ObjectKey);

                return UploadResult.SkippedExisting();
            }

            var fileInfo = new FileInfo(candidate.LocalPath);
            if (!fileInfo.Exists)
            {
                return await MarkUploadFailureAsync(
                    jobId,
                    file,
                    candidate,
                    "Local file was not found.",
                    cancellationToken);
            }

            if (fileInfo.Length == 0)
            {
                return await MarkUploadFailureAsync(
                    jobId,
                    file,
                    candidate,
                    "Local file is empty.",
                    cancellationToken);
            }

            if (!Path.GetExtension(fileInfo.FullName).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                return await MarkUploadFailureAsync(
                    jobId,
                    file,
                    candidate,
                    "Local file extension is not .mp3.",
                    cancellationToken);
            }

            var uploadedAtUtc = DateTimeOffset.UtcNow;
            var response = await r2Client.PutObjectAsync(new R2PutObjectRequest
            {
                BucketName = _options.BucketName,
                Key = candidate.ObjectKey,
                FilePath = fileInfo.FullName,
                ContentType = AudioMpegContentType
            }, cancellationToken);

            file.RemoteStatus = RemoteStatus.Uploaded;
            file.LastUploadedAtUtc = uploadedAtUtc;
            file.ErrorMessage = null;

            await UpsertRemoteObjectAsync(
                candidate,
                new RemoteObjectUploadResult(response.ETag, fileInfo.Length),
                uploadedAtUtc,
                cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Upload job {JobId} uploaded file {FileId} to R2 object {ObjectKey}. Bytes: {SizeBytes}; ETag: {ETag}.",
                jobId,
                candidate.FileId,
                candidate.ObjectKey,
                fileInfo.Length,
                response.ETag);

            return UploadResult.Uploaded();
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Upload job {JobId} failed to upload file {FileId} to R2 object {ObjectKey}.",
                jobId,
                candidate.FileId,
                candidate.ObjectKey);

            return await MarkUploadFailureAsync(
                jobId,
                file,
                candidate,
                exception.Message,
                cancellationToken);
        }
    }

    private async Task<UploadResult> MarkUploadFailureAsync(
        long jobId,
        RecitationFile file,
        UploadCandidate candidate,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        file.RemoteStatus = RemoteStatus.UploadFailed;
        file.ErrorMessage = errorMessage;

        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = jobId,
            Severity = JobEventSeverity.Warning,
            Message = $"Upload failed for {candidate.DisplayName} surah {candidate.SurahNumber:000}: {errorMessage}",
            RelatedReciterName = candidate.NormalizedReciterName,
            RelatedSurahNumber = candidate.SurahNumber,
            RelatedFileId = candidate.FileId
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return UploadResult.Failed(errorMessage);
    }

    private async Task<bool> IsCancellationRequestedAsync(long jobId, CancellationToken cancellationToken)
    {
        return await dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => job.CancellationRequestedAtUtc != null || job.Status == JobStatus.Cancelled)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<DateTimeOffset?> GetCancellationRequestedAtUtcAsync(long jobId, CancellationToken cancellationToken)
    {
        return await dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => job.CancellationRequestedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<R2ObjectInfoResponse?> FindRemoteObjectAsync(
        string objectKey,
        CancellationToken cancellationToken)
    {
        var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
        {
            BucketName = _options.BucketName,
            Prefix = objectKey,
            MaxKeys = 10
        }, cancellationToken);

        return response.Objects.FirstOrDefault(remoteObject =>
            remoteObject.Key.Equals(objectKey, StringComparison.OrdinalIgnoreCase));
    }

    private async Task UpsertRemoteObjectAsync(
        UploadCandidate candidate,
        R2ObjectInfoResponse existingObject,
        DateTimeOffset seenAtUtc,
        CancellationToken cancellationToken)
    {
        await UpsertRemoteObjectAsync(
            candidate,
            new RemoteObjectUploadResult(existingObject.ETag, existingObject.Size ?? 0),
            seenAtUtc,
            cancellationToken);
    }

    private async Task UpsertRemoteObjectAsync(
        UploadCandidate candidate,
        RemoteObjectUploadResult uploadResult,
        DateTimeOffset seenAtUtc,
        CancellationToken cancellationToken)
    {
        var remoteObject = await dbContext.RemoteObjects
            .FirstOrDefaultAsync(remoteObject =>
                remoteObject.BucketName == _options.BucketName &&
                remoteObject.Key == candidate.ObjectKey,
                cancellationToken);

        if (remoteObject is null)
        {
            remoteObject = new RemoteObject
            {
                BucketName = _options.BucketName,
                Key = candidate.ObjectKey
            };

            dbContext.RemoteObjects.Add(remoteObject);
        }

        remoteObject.KeyPrefix = NormalizePrefix(_options.KeyPrefix);
        remoteObject.ParsedReciterName = candidate.NormalizedReciterName;
        remoteObject.ParsedSurahNumber = candidate.SurahNumber;
        remoteObject.SizeBytes = uploadResult.SizeBytes;
        remoteObject.ETag = uploadResult.ETag;
        remoteObject.LastModifiedAtUtc = seenAtUtc;
        remoteObject.InventorySeenAtUtc = seenAtUtc;
        remoteObject.ParseStatus = ParseStatus.Parsed;
    }

    private static string BuildObjectKey(string prefix, string normalizedReciterName, int surahNumber)
    {
        var normalizedPrefix = NormalizePrefix(prefix);
        var fileName = $"{surahNumber:000}.mp3";
        return string.IsNullOrWhiteSpace(normalizedPrefix)
            ? $"{normalizedReciterName}/{fileName}"
            : $"{normalizedPrefix}/{normalizedReciterName}/{fileName}";
    }

    private static string NormalizePrefix(string prefix)
    {
        return prefix.Trim().Trim('/');
    }

    private sealed record UploadCandidate(
        long FileId,
        string LocalPath,
        string ObjectKey,
        int SurahNumber,
        string SurahName,
        string DisplayName,
        string NormalizedReciterName);

    private sealed record UploadResult(RemoteStatus Status, string? ErrorMessage)
    {
        public static UploadResult Uploaded() =>
            new(RemoteStatus.Uploaded, null);

        public static UploadResult SkippedExisting() =>
            new(RemoteStatus.ExistsInR2, null);

        public static UploadResult Failed(string errorMessage) =>
            new(RemoteStatus.UploadFailed, errorMessage);
    }

    private sealed record RemoteObjectUploadResult(string? ETag, long SizeBytes);
}
