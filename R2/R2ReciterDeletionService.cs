using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed class R2ReciterDeletionService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    ILocalStoragePaths localStoragePaths,
    IOptions<ConfigR2Options> options,
    ILogger<R2ReciterDeletionService> logger)
{
    private const string JsonContentType = "application/json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ConfigR2Options _options = options.Value;

    public async Task RunDeleteAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("R2 reciter delete job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning("R2 reciter delete job {JobId} is in status {JobStatus} and cannot be started.", jobId, job.Status);
            return;
        }

        if (string.IsNullOrWhiteSpace(job.RequestedReciterName))
        {
            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = "RequestedReciterName is required.";
            await dbContext.SaveChangesAsync();
            return;
        }

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = $"R2 reciter delete started for '{job.RequestedReciterName}'."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var plan = await BuildPlanAsync(job.RequestedReciterName, CancellationToken.None);
            job.TotalCount = plan.AudioObjects.Count + plan.PhotoObjects.Count + (plan.MetadataEntryExists ? 1 : 0);
            await dbContext.SaveChangesAsync();

            var originalBytes = await DownloadMetadataAsync(CancellationToken.None);
            var document = ParseMetadata(originalBytes);
            var removed = RemoveReciterEntry(document, job.RequestedReciterName);
            var backupPath = await BackUpOriginalAsync(originalBytes, CancellationToken.None);

            if (removed)
            {
                var updatedBytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
                await r2Client.PutObjectAsync(new R2PutObjectRequest
                {
                    BucketName = _options.BucketName,
                    Key = _options.RecitersMetadataKey,
                    ContentBytes = updatedBytes,
                    ContentType = JsonContentType
                }, CancellationToken.None);
            }

            var deletedCount = 0;
            foreach (var remoteObject in plan.AudioObjects.Concat(plan.PhotoObjects))
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                await r2Client.DeleteObjectAsync(new R2DeleteObjectRequest
                {
                    BucketName = _options.BucketName,
                    Key = remoteObject.Key
                }, CancellationToken.None);
                deletedCount++;
            }

            var cancellationRequestedAtUtc = await GetCancellationRequestedAtUtcAsync(job.Id, CancellationToken.None);
            job.CancellationRequestedAtUtc = cancellationRequestedAtUtc;
            job.SucceededCount = deletedCount + (removed ? 1 : 0);
            job.Status = cancellationRequestedAtUtc is not null ? JobStatus.Cancelled : JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = job.Status == JobStatus.Completed ? JobEventSeverity.Information : JobEventSeverity.Warning,
                Message = $"R2 reciter delete {(job.Status == JobStatus.Completed ? "completed" : "cancelled")} for '{job.RequestedReciterName}'. Deleted objects: {deletedCount}; metadata entry removed: {removed}; backup: {backupPath}."
            });

            await dbContext.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "R2 reciter delete job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"R2 reciter delete failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    public async Task<R2ReciterDeletionPlan> BuildPlanAsync(
        string normalizedName,
        CancellationToken cancellationToken)
    {
        var requestedName = normalizedName.Trim();
        var audioObjects = await ListObjectsAsync(
            R2ObjectKeyBuilder.BuildReciterAudioPrefix(_options.AudioPrefix, requestedName),
            cancellationToken);
        var photoObjects = await ListObjectsAsync(
            R2ObjectKeyBuilder.BuildReciterPhotosPrefix(_options.PhotosPrefix, requestedName),
            cancellationToken);

        var metadata = await LoadMetadataEntryAsync(requestedName, cancellationToken);
        if (!string.IsNullOrWhiteSpace(metadata.PhotoKey) &&
            !photoObjects.Any(remoteObject => remoteObject.Key.Equals(metadata.PhotoKey, StringComparison.OrdinalIgnoreCase)))
        {
            var photoUrlObject = await FindObjectAsync(metadata.PhotoKey, cancellationToken);
            if (photoUrlObject is not null)
            {
                photoObjects.Add(photoUrlObject);
            }
        }

        return new R2ReciterDeletionPlan(
            requestedName,
            _options.BucketName,
            audioObjects,
            photoObjects.OrderBy(remoteObject => remoteObject.Key, StringComparer.Ordinal).ToList(),
            metadata.EntryExists,
            metadata.PhotoKey);
    }

    private async Task<List<R2ObjectSummary>> ListObjectsAsync(string prefix, CancellationToken cancellationToken)
    {
        var results = new List<R2ObjectSummary>();
        string? continuationToken = null;

        do
        {
            var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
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

        return results.OrderBy(remoteObject => remoteObject.Key, StringComparer.Ordinal).ToList();
    }

    private async Task<R2ObjectSummary?> FindObjectAsync(string key, CancellationToken cancellationToken)
    {
        var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
        {
            BucketName = _options.BucketName,
            Prefix = key,
            MaxKeys = 10
        }, cancellationToken);

        var remoteObject = response.Objects.FirstOrDefault(remoteObject =>
            remoteObject.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        return remoteObject is null ? null : R2ObjectSummary.FromObjectInfo(remoteObject);
    }

    private async Task<MetadataEntryInfo> LoadMetadataEntryAsync(string normalizedName, CancellationToken cancellationToken)
    {
        var originalBytes = await DownloadMetadataAsync(cancellationToken);
        var document = ParseMetadata(originalBytes);
        var reciters = GetReciters(document);

        foreach (var node in reciters)
        {
            if (node is not JsonObject reciter ||
                !TryGetString(reciter, "id", out var id) ||
                !id.Equals(normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var photoKey = TryGetString(reciter, "photo_url", out var photoUrl)
                ? TryExtractPhotoKey(photoUrl)
                : null;
            return new MetadataEntryInfo(true, photoKey);
        }

        return new MetadataEntryInfo(false, null);
    }

    private string? TryExtractPhotoKey(string photoUrl)
    {
        string candidate;
        if (Uri.TryCreate(photoUrl, UriKind.Absolute, out var uri))
        {
            candidate = uri.AbsolutePath.TrimStart('/');
        }
        else
        {
            candidate = photoUrl.TrimStart('/');
        }

        var photosPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.PhotosPrefix);
        if (candidate.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return candidate;
        }

        var legacyPhotosPrefix = $"{R2ObjectKeyBuilder.BuildListPrefix(_options.LegacyContentPrefix)}_photos/";
        return candidate.StartsWith(legacyPhotosPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"{photosPrefix}{candidate[legacyPhotosPrefix.Length..]}"
            : null;
    }

    private async Task<byte[]> DownloadMetadataAsync(CancellationToken cancellationToken)
    {
        var response = await r2Client.GetObjectAsync(new R2GetObjectRequest
        {
            BucketName = _options.BucketName,
            Key = _options.RecitersMetadataKey
        }, cancellationToken);

        return response.ContentBytes is { Length: > 0 }
            ? response.ContentBytes
            : throw new InvalidDataException($"R2 object '{_options.RecitersMetadataKey}' is empty.");
    }

    private async Task<string> BackUpOriginalAsync(byte[] originalBytes, CancellationToken cancellationToken)
    {
        var backupDirectory = Path.Combine(localStoragePaths.GetRuntimePaths().DataRoot, "reciters-json-backups");
        Directory.CreateDirectory(backupDirectory);

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(backupDirectory, $"reciters-delete-{timestamp}.json");
        await File.WriteAllBytesAsync(backupPath, originalBytes, cancellationToken);
        return backupPath;
    }

    private static JsonObject ParseMetadata(byte[] originalBytes)
    {
        return JsonNode.Parse(originalBytes) as JsonObject
            ?? throw new InvalidDataException("R2 reciters metadata must contain a JSON object.");
    }

    private static JsonArray GetReciters(JsonObject document)
    {
        return document["reciters"] as JsonArray
            ?? throw new InvalidDataException("R2 reciters metadata must contain a reciters array.");
    }

    private static bool RemoveReciterEntry(JsonObject document, string normalizedName)
    {
        var reciters = GetReciters(document);
        for (var index = reciters.Count - 1; index >= 0; index--)
        {
            if (reciters[index] is JsonObject reciter &&
                TryGetString(reciter, "id", out var id) &&
                id.Equals(normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                reciters.RemoveAt(index);
                document["updated_at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetString(JsonObject jsonObject, string propertyName, out string value)
    {
        value = string.Empty;
        if (jsonObject[propertyName] is not JsonValue jsonValue ||
            !jsonValue.TryGetValue<string>(out var rawValue) ||
            string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        value = rawValue;
        return true;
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

    private sealed record MetadataEntryInfo(bool EntryExists, string? PhotoKey);
}

public sealed record R2ReciterDeletionPlan(
    string NormalizedName,
    string BucketName,
    IReadOnlyList<R2ObjectSummary> AudioObjects,
    IReadOnlyList<R2ObjectSummary> PhotoObjects,
    bool MetadataEntryExists,
    string? MetadataPhotoKey);
