using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;

namespace QuranAudioManager.AudioValidation;

public sealed class LocalAudioValidationService(
    QuranAudioManagerDbContext dbContext,
    ILocalStoragePaths storagePaths,
    ILogger<LocalAudioValidationService> logger)
{
    public async Task RunValidationAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("Validation job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning(
                "Validation job {JobId} is in status {JobStatus} and cannot be started.",
                jobId,
                job.Status);
            return;
        }

        logger.LogInformation("Validation job {JobId} started.", jobId);

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = "Local audio validation started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var candidates = await LoadValidationCandidatesAsync(CancellationToken.None);
            job.TotalCount = candidates.Count;

            var results = new List<ValidationResult>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                var result = await ValidateCandidateAsync(candidate, CancellationToken.None);
                results.Add(result);

                var file = await dbContext.RecitationFiles
                    .FirstOrDefaultAsync(file => file.Id == candidate.FileId);
                if (file is null)
                {
                    logger.LogWarning(
                        "Validation job {JobId} could not update file {FileId}; file was not found.",
                        jobId,
                        candidate.FileId);
                    continue;
                }

                file.LocalPath = result.LocalPath;
                file.ValidationStatus = result.Status;
                file.ErrorMessage = result.ErrorMessage;
                file.LastValidatedAtUtc = DateTimeOffset.UtcNow;

                if (result.Status == ValidationStatus.ValidMp3)
                {
                    file.LocalStatus = LocalFileStatus.Downloaded;
                    if (file.RemoteStatus is RemoteStatus.MissingFromR2 or RemoteStatus.UploadReady)
                    {
                        file.RemoteStatus = RemoteStatus.UploadReady;
                    }
                }
                else if (file.RemoteStatus == RemoteStatus.UploadReady)
                {
                    file.RemoteStatus = RemoteStatus.MissingFromR2;
                }

                if (result.Status != ValidationStatus.ValidMp3)
                {
                    dbContext.JobEvents.Add(new JobEvent
                    {
                        JobId = job.Id,
                        Severity = JobEventSeverity.Warning,
                        Message = $"Validation issue for {candidate.DisplayName} surah {candidate.SurahNumber:000}: {result.Status}. {result.ErrorMessage}",
                        RelatedReciterName = candidate.NormalizedReciterName,
                        RelatedSurahNumber = candidate.SurahNumber,
                        RelatedFileId = candidate.FileId
                    });
                }
            }

            job.SucceededCount = results.Count(result => result.Status == ValidationStatus.ValidMp3);
            job.FailedCount = results.Count - job.SucceededCount;
            job.SkippedCount = 0;
            var cancellationRequestedAtUtc = await GetCancellationRequestedAtUtcAsync(job.Id, CancellationToken.None);
            job.CancellationRequestedAtUtc = cancellationRequestedAtUtc;
            job.Status = cancellationRequestedAtUtc is not null ? JobStatus.Cancelled : JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;

            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = job.Status == JobStatus.Completed && job.FailedCount == 0
                    ? JobEventSeverity.Information
                    : JobEventSeverity.Warning,
                Message = job.Status == JobStatus.Cancelled
                    ? $"Local audio validation cancelled. {job.SucceededCount} valid, {job.FailedCount} issues before cancellation."
                    : $"Local audio validation finished. {job.SucceededCount} valid, {job.FailedCount} issues."
            });

            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Validation job {JobId} finished. Valid: {ValidCount}; Issues: {IssueCount}.",
                jobId,
                job.SucceededCount,
                job.FailedCount);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Validation job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"Local audio validation failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<IReadOnlyList<ValidationCandidate>> LoadValidationCandidatesAsync(CancellationToken cancellationToken)
    {
        var rows = await (
            from file in dbContext.RecitationFiles.AsNoTracking()
            join reciter in dbContext.Reciters.AsNoTracking()
                on file.ReciterId equals reciter.Id
            where file.RemoteStatus == RemoteStatus.MissingFromR2 ||
                file.RemoteStatus == RemoteStatus.UploadReady ||
                file.LocalStatus == LocalFileStatus.Downloaded ||
                file.LocalStatus == LocalFileStatus.SkippedExisting ||
                file.LocalPath != null
            orderby reciter.NormalizedName, file.SurahNumber
            select new
            {
                file.Id,
                file.LocalPath,
                file.SourceExtension,
                file.SurahNumber,
                file.SurahName,
                ReciterDisplayName = reciter.DisplayName,
                reciter.NormalizedName
            })
            .ToListAsync(cancellationToken);

        var candidates = new List<ValidationCandidate>(rows.Count);
        foreach (var row in rows)
        {
            var localPath = row.LocalPath;
            if (string.IsNullOrWhiteSpace(localPath))
            {
                localPath = storagePaths.GetAudioFilePath(row.NormalizedName, row.SurahNumber, row.SourceExtension);
            }

            candidates.Add(new ValidationCandidate(
                row.Id,
                localPath,
                row.SourceExtension,
                row.SurahNumber,
                row.SurahName,
                row.ReciterDisplayName,
                row.NormalizedName));
        }

        return candidates;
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

    private static async Task<ValidationResult> ValidateCandidateAsync(
        ValidationCandidate candidate,
        CancellationToken cancellationToken)
    {
        var localPath = Path.GetFullPath(candidate.LocalPath);
        var extension = Path.GetExtension(localPath);

        if (!extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Issue(
                localPath,
                ValidationStatus.NonMp3Extension,
                $"Expected an .mp3 file but found '{extension}'.");
        }

        var fileInfo = new FileInfo(localPath);
        if (!fileInfo.Exists)
        {
            return ValidationResult.Issue(
                localPath,
                ValidationStatus.MissingLocalFile,
                "Local file was not found.");
        }

        if (fileInfo.Length == 0)
        {
            return ValidationResult.Issue(
                localPath,
                ValidationStatus.EmptyFile,
                "Local file is empty.");
        }

        try
        {
            await using var stream = new FileStream(
                localPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16,
                useAsync: true);

            var header = new byte[Math.Min(16, fileInfo.Length)];
            var bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
            if (!HasMp3Header(header.AsSpan(0, bytesRead)))
            {
                return ValidationResult.Issue(
                    localPath,
                    ValidationStatus.InvalidMp3Header,
                    "Local file does not start with an ID3 tag or MP3 frame header.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ValidationResult.Issue(
                localPath,
                ValidationStatus.UnreadableFile,
                exception.Message);
        }

        return ValidationResult.Valid(localPath);
    }

    private static bool HasMp3Header(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 &&
            header[0] == (byte)'I' &&
            header[1] == (byte)'D' &&
            header[2] == (byte)'3')
        {
            return true;
        }

        return header.Length >= 2 &&
            header[0] == 0xFF &&
            (header[1] & 0xE0) == 0xE0;
    }

    private sealed record ValidationCandidate(
        long FileId,
        string LocalPath,
        string SourceExtension,
        int SurahNumber,
        string SurahName,
        string DisplayName,
        string NormalizedReciterName);

    private sealed record ValidationResult(
        string LocalPath,
        ValidationStatus Status,
        string? ErrorMessage)
    {
        public static ValidationResult Valid(string localPath) =>
            new(localPath, ValidationStatus.ValidMp3, null);

        public static ValidationResult Issue(
            string localPath,
            ValidationStatus status,
            string errorMessage) =>
            new(localPath, status, errorMessage);
    }
}
