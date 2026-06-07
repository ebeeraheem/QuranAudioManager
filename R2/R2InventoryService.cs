using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed class R2InventoryService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    IOptions<ConfigR2Options> options,
    ILogger<R2InventoryService> logger)
{
    private readonly ConfigR2Options _options = options.Value;

    public async Task RunInventoryAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("R2 inventory job {JobId} was not found.", jobId);
            return;
        }
        
        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning("R2 inventory job {JobId} is in status {JobStatus} and cannot be started.", jobId, job.Status);
            return;
        }
        
        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;

        logger.LogInformation(
            "R2 inventory job {JobId} started. Bucket: {BucketName}; Prefix: {KeyPrefix}.",
            jobId,
            _options.BucketName,
            _options.KeyPrefix);
        
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = "R2 inventory started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var inventorySeenAtUtc = DateTimeOffset.UtcNow;
            var listedObjects = await ListObjectsAsync(job.Id, CancellationToken.None);

            job.TotalCount = listedObjects.Count;
            logger.LogInformation(
                "R2 inventory job {JobId} listed {ObjectCount} objects from R2.",
                jobId,
                listedObjects.Count);

            foreach (var parsedObject in listedObjects.Select(listedObject => ParseObject(listedObject, inventorySeenAtUtc)))
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                var existing = await dbContext.RemoteObjects
                    .FirstOrDefaultAsync(remoteObject =>
                        remoteObject.BucketName == parsedObject.BucketName &&
                        remoteObject.Key == parsedObject.Key);

                if (existing is null)
                {
                    dbContext.RemoteObjects.Add(parsedObject);
                }
                else
                {
                    UpdateRemoteObject(existing, parsedObject);
                }

                job.SucceededCount++;
            }

            var cancellationRequestedAtUtc = await GetCancellationRequestedAtUtcAsync(job.Id, CancellationToken.None);
            job.CancellationRequestedAtUtc = cancellationRequestedAtUtc;
            job.Status = cancellationRequestedAtUtc is not null ? JobStatus.Cancelled : JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = job.Status == JobStatus.Completed ? JobEventSeverity.Information : JobEventSeverity.Warning,
                Message = job.Status == JobStatus.Cancelled
                    ? $"R2 inventory cancelled. {job.SucceededCount} objects listed before cancellation."
                    : $"R2 inventory completed. {job.SucceededCount} objects listed."
            });

            await dbContext.SaveChangesAsync();
            logger.LogInformation("R2 inventory job {JobId} completed. Objects processed: {SucceededCount}.", jobId, job.SucceededCount);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "R2 inventory job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"R2 inventory failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<List<R2ObjectInfoResponse>> ListObjectsAsync(long jobId, CancellationToken cancellationToken)
    {
        var results = new List<R2ObjectInfoResponse>();
        string? continuationToken = null;

        do
        {
            if (await IsCancellationRequestedAsync(jobId, cancellationToken))
            {
                break;
            }

            var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
            {
                BucketName = _options.BucketName,
                Prefix = BuildListPrefix(_options.KeyPrefix),
                MaxKeys = 1000,
                ContinuationToken = continuationToken
            }, cancellationToken);

            results.AddRange(response.Objects);
            continuationToken = response.IsTruncated == true
                ? response.NextContinuationToken
                : null;
        }
        while (!string.IsNullOrWhiteSpace(continuationToken));

        return results;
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

    private RemoteObject ParseObject(R2ObjectInfoResponse listedObject, DateTimeOffset inventorySeenAtUtc)
    {
        var remoteObject = new RemoteObject
        {
            BucketName = _options.BucketName,
            Key = listedObject.Key,
            KeyPrefix = NormalizePrefix(_options.KeyPrefix),
            SizeBytes = listedObject.Size ?? 0,
            ETag = listedObject.ETag,
            LastModifiedAtUtc = listedObject.LastModified,
            InventorySeenAtUtc = inventorySeenAtUtc
        };

        ApplyKeyParse(remoteObject);
        return remoteObject;
    }

    private void ApplyKeyParse(RemoteObject remoteObject)
    {
        var prefix = NormalizePrefix(_options.KeyPrefix);
        var expectedPrefix = string.IsNullOrWhiteSpace(prefix) ? string.Empty : $"{prefix}/";

        if (!string.IsNullOrWhiteSpace(expectedPrefix) &&
            !remoteObject.Key.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            remoteObject.ParseStatus = ParseStatus.UnexpectedPrefix;
            return;
        }

        var relativeKey = string.IsNullOrWhiteSpace(expectedPrefix)
            ? remoteObject.Key
            : remoteObject.Key[expectedPrefix.Length..];

        var parts = relativeKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            remoteObject.ParseStatus = ParseStatus.Unrecognized;
            return;
        }

        var fileName = parts[1];
        var extension = Path.GetExtension(fileName);
        if (!extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            remoteObject.ParsedReciterName = parts[0];
            remoteObject.ParseStatus = ParseStatus.UnexpectedExtension;
            return;
        }

        var surahText = Path.GetFileNameWithoutExtension(fileName);
        if (!int.TryParse(surahText, out var surahNumber) || surahNumber is < 1 or > 114)
        {
            remoteObject.ParsedReciterName = parts[0];
            remoteObject.ParseStatus = ParseStatus.UnexpectedFileName;
            return;
        }

        remoteObject.ParsedReciterName = parts[0];
        remoteObject.ParsedSurahNumber = surahNumber;
        remoteObject.ParseStatus = ParseStatus.Parsed;
    }

    private static void UpdateRemoteObject(RemoteObject existing, RemoteObject current)
    {
        existing.KeyPrefix = current.KeyPrefix;
        existing.ParsedReciterName = current.ParsedReciterName;
        existing.ParsedSurahNumber = current.ParsedSurahNumber;
        existing.SizeBytes = current.SizeBytes;
        existing.ETag = current.ETag;
        existing.LastModifiedAtUtc = current.LastModifiedAtUtc;
        existing.InventorySeenAtUtc = current.InventorySeenAtUtc;
        existing.ParseStatus = current.ParseStatus;
    }

    private static string BuildListPrefix(string prefix)
    {
        var normalized = NormalizePrefix(prefix);
        return string.IsNullOrWhiteSpace(normalized) ? string.Empty : $"{normalized}/";
    }

    private static string NormalizePrefix(string prefix)
    {
        return prefix.Trim().Trim('/');
    }
}
