using System.Collections.Concurrent;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.AudioValidation;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Jobs;
using QuranAudioManager.Persistence;
using QuranAudioManager.R2;
using QuranAudioManager.Storage;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.AudioDownloads;

public sealed class AudioDownloadService(
    IR2Client r2Client,
    HttpClient httpClient,
    QuranAudioManagerDbContext dbContext,
    IServiceScopeFactory scopeFactory,
    ILocalStoragePaths storagePaths,
    IOptions<QuranicAudioOptions> quranicAudioOptions,
    IOptions<ConfigR2Options> r2Options,
    BackgroundOperationThrottles throttles,
    ILogger<AudioDownloadService> logger)
{
    private readonly QuranicAudioOptions _options = quranicAudioOptions.Value;
    private readonly ConfigR2Options _r2Options = r2Options.Value;

    public async Task RunDownloadAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("Download job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning(
                "Download job {JobId} is in status {JobStatus} and cannot be started.",
                jobId,
                job.Status);
            return;
        }

        logger.LogInformation(
            "Download job {JobId} started. Requested reciter: {RequestedReciterName}.",
            jobId,
            job.RequestedReciterName);

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = job.RequestedReciterName is null
                ? "Missing audio download started."
                : $"Missing audio download started for reciter '{job.RequestedReciterName}'."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var candidates = await LoadDownloadCandidatesAsync(
                job.RequestedReciterName,
                job.IncludePartialRecitations,
                CancellationToken.None);
            job.TotalCount = candidates.Count;
            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Download job {JobId} selected {CandidateCount} missing files.",
                jobId,
                candidates.Count);

            var results = new ConcurrentBag<DownloadResult>();
            await Parallel.ForEachAsync(
                candidates,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = _options.DownloadConcurrency
                },
                async (candidate, cancellationToken) =>
                {
                    if (await IsCancellationRequestedAsync(job.Id, cancellationToken))
                    {
                        return;
                    }

                    var result = await ProcessCandidateAsync(job.Id, candidate, cancellationToken);
                    results.Add(result);
                });

            job.SucceededCount = results.Count(result => result.Status == LocalFileStatus.Downloaded);
            job.SkippedCount = results.Count(result => result.Status == LocalFileStatus.SkippedExisting);
            job.FailedCount = results.Count(result => result.Status == LocalFileStatus.DownloadFailed);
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
                    ? $"Download cancelled. {job.SucceededCount} downloaded, {job.SkippedCount} skipped, {job.FailedCount} failed before cancellation."
                    : $"Download finished. {job.SucceededCount} downloaded, {job.SkippedCount} skipped, {job.FailedCount} failed."
            });

            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Download job {JobId} finished with status {JobStatus}. Downloaded: {SucceededCount}; Skipped: {SkippedCount}; Failed: {FailedCount}.",
                jobId,
                job.Status,
                job.SucceededCount,
                job.SkippedCount,
                job.FailedCount);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Download job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"Download failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<IReadOnlyList<DownloadCandidate>> LoadDownloadCandidatesAsync(
        string? requestedReciterName,
        bool includePartialRecitations,
        CancellationToken cancellationToken)
    {
        var catalogQuery =
            from file in dbContext.RecitationFiles
            join reciter in dbContext.Reciters
                on file.ReciterId equals reciter.Id
            select new
            {
                File = file,
                ReciterDisplayName = reciter.DisplayName,
                reciter.NormalizedName,
                reciter.CollectionKind
            };

        if (!string.IsNullOrWhiteSpace(requestedReciterName))
        {
            catalogQuery = catalogQuery.Where(row => row.NormalizedName == requestedReciterName);
        }
        else if (!includePartialRecitations)
        {
            catalogQuery = catalogQuery.Where(row => row.CollectionKind == CollectionKind.Complete);
        }

        var catalogRows = await catalogQuery
            .OrderBy(row => row.NormalizedName)
            .ThenBy(row => row.File.SurahNumber)
            .ToListAsync(cancellationToken);

        var candidates = new List<DownloadCandidate>();
        foreach (var row in catalogRows)
        {
            var objectKey = R2ObjectKeyBuilder.BuildAudioObjectKey(
                _r2Options.AudioPrefix,
                row.NormalizedName,
                row.File.SurahNumber);
            var existsInR2 = await RemoteObjectExistsAsync(objectKey, cancellationToken);
            row.File.RemoteStatus = existsInR2 ? RemoteStatus.ExistsInR2 : RemoteStatus.MissingFromR2;

            if (existsInR2)
            {
                continue;
            }

            row.File.LocalStatus = LocalFileStatus.Planned;
            candidates.Add(new DownloadCandidate(
                row.File.Id,
                row.File.SourceDownloadUrl,
                row.File.SourceExtension,
                row.File.SurahNumber,
                row.File.SurahName,
                row.ReciterDisplayName,
                row.NormalizedName,
                objectKey));
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return candidates;
    }

    private async Task<DownloadResult> ProcessCandidateAsync(
        long jobId,
        DownloadCandidate candidate,
        CancellationToken cancellationToken)
    {
        if (await IsCancellationRequestedAsync(jobId, cancellationToken))
        {
            return DownloadResult.Cancelled(candidate.FileId);
        }

        DownloadResult result;
        try
        {
            result = await DownloadCandidateAsync(candidate, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Download job {JobId} failed to process file {FileId} for {NormalizedReciterName} surah {SurahNumber}.",
                jobId,
                candidate.FileId,
                candidate.NormalizedReciterName,
                candidate.SurahNumber);

            result = DownloadResult.Failed(candidate.FileId, null, exception.Message);
        }

        await RecordDownloadResultAsync(jobId, candidate, result, cancellationToken);
        return result;
    }

    private async Task<DownloadResult> DownloadCandidateAsync(
        DownloadCandidate candidate,
        CancellationToken cancellationToken)
    {
        var targetPath = storagePaths.GetAudioFilePath(
            candidate.NormalizedReciterName,
            candidate.SurahNumber,
            candidate.SourceExtension);

        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            throw new InvalidOperationException($"Could not resolve a directory for '{targetPath}'.");
        }

        Directory.CreateDirectory(targetDirectory);

        var existingFile = new FileInfo(targetPath);
        if (existingFile.Exists && existingFile.Length > 0)
        {
            logger.LogInformation(
                "Skipping download for file {FileId}; non-empty local file already exists at {LocalPath}.",
                candidate.FileId,
                targetPath);

            return DownloadResult.Skipped(candidate.FileId, targetPath);
        }

        Exception? lastException = null;
        for (var attempt = 1; attempt <= _options.RetryCount + 1; attempt++)
        {
            try
            {
                using var throttle = await throttles.WaitForDownloadSlotAsync(cancellationToken);
                await Task.Delay(_options.RequestDelay, cancellationToken);
                var fileWrite = await DownloadToFileAsync(candidate.SourceDownloadUrl, targetPath, cancellationToken);

                if (fileWrite.SkippedExisting)
                {
                    logger.LogInformation(
                        "Skipped download for file {FileId}; non-empty local file appeared at {LocalPath}. Bytes: {BytesWritten}.",
                        candidate.FileId,
                        targetPath,
                        fileWrite.BytesWritten);

                    return DownloadResult.Skipped(candidate.FileId, targetPath);
                }

                logger.LogInformation(
                    "Downloaded file {FileId} for {NormalizedReciterName} surah {SurahNumber} to {LocalPath}. Bytes: {BytesWritten}.",
                    candidate.FileId,
                    candidate.NormalizedReciterName,
                    candidate.SurahNumber,
                    targetPath,
                    fileWrite.BytesWritten);

                return DownloadResult.Downloaded(candidate.FileId, targetPath);
            }
            catch (Exception exception) when (attempt <= _options.RetryCount)
            {
                lastException = exception;
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));

                logger.LogWarning(
                    exception,
                    "Download attempt {Attempt} failed for file {FileId}; retrying after {RetryDelay}.",
                    attempt,
                    candidate.FileId,
                    delay);

                await Task.Delay(delay, cancellationToken);
            }
            catch (Exception exception)
            {
                lastException = exception;
                break;
            }
        }

        return DownloadResult.Failed(
            candidate.FileId,
            targetPath,
            lastException?.Message ?? "Download failed for an unknown reason.");
    }

    private async Task<FileWriteResult> DownloadToFileAsync(
        string sourceDownloadUrl,
        string targetPath,
        CancellationToken cancellationToken)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            throw new InvalidOperationException($"Could not resolve a directory for '{targetPath}'.");
        }

        var tempPath = Path.Combine(
            targetDirectory,
            $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.download");

        try
        {
            using var response = await httpClient.GetAsync(
                sourceDownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"Download returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            await using (var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var targetStream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1024 * 128,
                useAsync: true))
            {
                await sourceStream.CopyToAsync(targetStream, cancellationToken);
            }

            var tempFile = new FileInfo(tempPath);
            if (!tempFile.Exists || tempFile.Length == 0)
            {
                TryDeleteFile(tempPath);
                throw new InvalidOperationException("Downloaded file was empty.");
            }

            var existingFile = new FileInfo(targetPath);
            if (existingFile.Exists && existingFile.Length > 0)
            {
                TryDeleteFile(tempPath);
                return new FileWriteResult(existingFile.Length, SkippedExisting: true);
            }

            var bytesWritten = tempFile.Length;
            File.Move(tempPath, targetPath, overwrite: true);
            return new FileWriteResult(bytesWritten, SkippedExisting: false);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private async Task RecordDownloadResultAsync(
        long jobId,
        DownloadCandidate candidate,
        DownloadResult result,
        CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var scopedDbContext = scope.ServiceProvider.GetRequiredService<QuranAudioManagerDbContext>();
        var file = await scopedDbContext.RecitationFiles
            .FirstOrDefaultAsync(file => file.Id == candidate.FileId, cancellationToken);

        if (file is null)
        {
            logger.LogError(
                "Download job {JobId} could not update missing file {FileId}; file was not found.",
                jobId,
                candidate.FileId);
            return;
        }

        file.RemoteStatus = RemoteStatus.MissingFromR2;
        file.LocalStatus = result.Status;
        file.LocalPath = result.LocalPath;
        file.ErrorMessage = result.ErrorMessage;

        if (result.Status is LocalFileStatus.Downloaded or LocalFileStatus.SkippedExisting &&
            !string.IsNullOrWhiteSpace(result.LocalPath))
        {
            var validationResult = await Mp3FileValidator.ValidateAsync(result.LocalPath, cancellationToken);
            file.LocalPath = validationResult.LocalPath;
            file.ValidationStatus = validationResult.Status;
            file.LastValidatedAtUtc = DateTimeOffset.UtcNow;
            file.ErrorMessage = validationResult.ErrorMessage;
        }
        else
        {
            file.ValidationStatus = ValidationStatus.Pending;
        }

        if (result.Status == LocalFileStatus.Downloaded)
        {
            file.LastDownloadedAtUtc = DateTimeOffset.UtcNow;
        }

        if (result.Status == LocalFileStatus.DownloadFailed)
        {
            scopedDbContext.JobEvents.Add(new JobEvent
            {
                JobId = jobId,
                Severity = JobEventSeverity.Warning,
                Message = $"Download failed for {candidate.DisplayName} surah {candidate.SurahNumber:000}: {result.ErrorMessage}",
                RelatedReciterName = candidate.NormalizedReciterName,
                RelatedSurahNumber = candidate.SurahNumber,
                RelatedFileId = candidate.FileId
            });
        }

        await scopedDbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> RemoteObjectExistsAsync(string objectKey, CancellationToken cancellationToken)
    {
        var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
        {
            BucketName = _r2Options.BucketName,
            Prefix = objectKey,
            MaxKeys = 10
        }, cancellationToken);

        return response.Objects.Any(remoteObject =>
            remoteObject.Key.Equals(objectKey, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> IsCancellationRequestedAsync(long jobId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var scopedDbContext = scope.ServiceProvider.GetRequiredService<QuranAudioManagerDbContext>();
        return await scopedDbContext.Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => job.CancellationRequestedAtUtc != null || job.Status == JobStatus.Cancelled)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<DateTimeOffset?> GetCancellationRequestedAtUtcAsync(long jobId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var scopedDbContext = scope.ServiceProvider.GetRequiredService<QuranAudioManagerDbContext>();
        return await scopedDbContext.Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => job.CancellationRequestedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort cleanup for failed temporary downloads.
        }
    }

    private sealed record DownloadCandidate(
        long FileId,
        string SourceDownloadUrl,
        string SourceExtension,
        int SurahNumber,
        string SurahName,
        string DisplayName,
        string NormalizedReciterName,
        string ObjectKey);

    private sealed record DownloadResult(
        long FileId,
        LocalFileStatus Status,
        string? LocalPath,
        string? ErrorMessage)
    {
        public static DownloadResult Downloaded(long fileId, string localPath) =>
            new(fileId, LocalFileStatus.Downloaded, localPath, null);

        public static DownloadResult Skipped(long fileId, string localPath) =>
            new(fileId, LocalFileStatus.SkippedExisting, localPath, null);

        public static DownloadResult Failed(long fileId, string? localPath, string errorMessage) =>
            new(fileId, LocalFileStatus.DownloadFailed, localPath, errorMessage);

        public static DownloadResult Cancelled(long fileId) =>
            new(fileId, LocalFileStatus.Planned, null, null);
    }

    private sealed record FileWriteResult(long BytesWritten, bool SkippedExisting);
}
