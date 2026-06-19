using System.Text.Json;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public sealed class R2StructureService(
    Ebee.Cloudflare.R2.IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    IOptions<R2Options> options,
    ILogger<R2StructureService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly R2Options _options = options.Value;

    public async Task RunScanAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("R2 structure scan job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning("R2 structure scan job {JobId} is in status {JobStatus} and cannot be started.", jobId, job.Status);
            return;
        }

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = "Live R2 structure scan started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var scannedAtUtc = DateTimeOffset.UtcNow;
            var objects = await ListObjectsAsync(prefix: string.Empty, CancellationToken.None);
            job.TotalCount = objects.Count;

            var categorized = Categorize(objects, scannedAtUtc, job.Id);
            var resultJson = JsonSerializer.Serialize(categorized, JsonOptions);

            dbContext.R2StructureScans.Add(new R2StructureScan
            {
                JobId = job.Id,
                ScannedAtUtc = scannedAtUtc,
                BucketName = _options.BucketName,
                TotalObjectCount = categorized.TotalObjectCount,
                MetadataObjectCount = categorized.Metadata.Count,
                AudioObjectCount = categorized.Audio.Count,
                PhotoObjectCount = categorized.Photos.Count,
                LegacyObjectCount = categorized.Legacy.Count,
                OtherObjectCount = categorized.Other.Count,
                ResultJson = resultJson
            });

            job.SucceededCount = objects.Count;
            job.Status = JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = $"Live R2 structure scan completed. {objects.Count} objects scanned."
            });

            await dbContext.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "R2 structure scan job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"Live R2 structure scan failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<List<R2ObjectSummary>> ListObjectsAsync(string prefix, CancellationToken cancellationToken)
    {
        var results = new List<R2ObjectSummary>();
        string? continuationToken = null;

        do
        {
            var response = await r2Client.ListObjectsAsync(new Ebee.Cloudflare.R2.Objects.Models.R2ListObjectsRequest
            {
                BucketName = _options.BucketName,
                Prefix = prefix,
                MaxKeys = 1000,
                ContinuationToken = continuationToken
            }, cancellationToken);

            results.AddRange(response.Objects.Select(R2ObjectSummary.FromObjectInfo));
            continuationToken = response.IsTruncated == true
                ? response.NextContinuationToken
                : null;
        }
        while (!string.IsNullOrWhiteSpace(continuationToken));

        return results;
    }

    private R2StructureScanResult Categorize(IReadOnlyList<R2ObjectSummary> objects, DateTimeOffset scannedAtUtc, long jobId)
    {
        var metadataKey = _options.RecitersMetadataKey.Trim().TrimStart('/');
        var audioPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.AudioPrefix);
        var photosPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.PhotosPrefix);
        var legacyPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.LegacyContentPrefix);

        var metadata = new List<R2ObjectSummary>();
        var audio = new List<R2ObjectSummary>();
        var photos = new List<R2ObjectSummary>();
        var legacy = new List<R2ObjectSummary>();
        var other = new List<R2ObjectSummary>();

        foreach (var remoteObject in objects.OrderBy(remoteObject => remoteObject.Key, StringComparer.Ordinal))
        {
            if (remoteObject.Key.Equals(metadataKey, StringComparison.OrdinalIgnoreCase))
            {
                metadata.Add(remoteObject);
            }
            else if (!string.IsNullOrWhiteSpace(audioPrefix) &&
                remoteObject.Key.StartsWith(audioPrefix, StringComparison.OrdinalIgnoreCase))
            {
                audio.Add(remoteObject);
            }
            else if (!string.IsNullOrWhiteSpace(photosPrefix) &&
                remoteObject.Key.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase))
            {
                photos.Add(remoteObject);
            }
            else if (!string.IsNullOrWhiteSpace(legacyPrefix) &&
                remoteObject.Key.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                legacy.Add(remoteObject);
            }
            else
            {
                other.Add(remoteObject);
            }
        }

        return new R2StructureScanResult(
            scannedAtUtc,
            jobId,
            _options.BucketName,
            objects.Count,
            metadata.Count,
            audio.Count,
            photos.Count,
            legacy.Count,
            other.Count,
            metadata,
            audio,
            photos,
            legacy,
            other);
    }
}

public sealed record R2StructureScanResult(
    DateTimeOffset ScannedAtUtc,
    long JobId,
    string BucketName,
    int TotalObjectCount,
    int MetadataObjectCount,
    int AudioObjectCount,
    int PhotoObjectCount,
    int LegacyObjectCount,
    int OtherObjectCount,
    IReadOnlyList<R2ObjectSummary> Metadata,
    IReadOnlyList<R2ObjectSummary> Audio,
    IReadOnlyList<R2ObjectSummary> Photos,
    IReadOnlyList<R2ObjectSummary> Legacy,
    IReadOnlyList<R2ObjectSummary> Other);
