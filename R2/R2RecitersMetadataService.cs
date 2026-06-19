using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed class R2RecitersMetadataService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    ILocalStoragePaths localStoragePaths,
    IOptions<ConfigR2Options> options,
    ILogger<R2RecitersMetadataService> logger)
{
    private const string JsonContentType = "application/json";
    private static readonly SemaphoreSlim UpdateLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };
    private readonly ConfigR2Options _options = options.Value;

    public async Task RunUpdateAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("R2 reciters metadata update job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning(
                "R2 reciters metadata update job {JobId} is in status {JobStatus} and cannot be started.",
                jobId,
                job.Status);
            return;
        }

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        job.TotalCount = 1;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = "R2 reciters metadata update started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var result = await UpdateAsync(CancellationToken.None);

            job.SucceededCount = 1;
            job.Status = JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Message = $"R2 reciters metadata update completed. Complete live reciters: {result.CompleteLiveReciterCount}; existing entries: {result.ExistingReciterCount}; added entries: {result.AddedReciterCount}; backup: {result.BackupPath}."
            });

            await dbContext.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "R2 reciters metadata update job {JobId} failed.", jobId);

            job.FailedCount = 1;
            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"R2 reciters metadata update failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    public async Task<R2RecitersMetadataUpdateResult> UpdateAsync(CancellationToken cancellationToken)
    {
        await UpdateLock.WaitAsync(cancellationToken);
        try
        {
            var originalBytes = await DownloadMetadataAsync(cancellationToken);
            var document = ParseDocument(originalBytes, _options.RecitersMetadataKey);
            var reciters = GetReciters(document, _options.RecitersMetadataKey);
            var existingIds = GetExistingIds(reciters, _options.RecitersMetadataKey);
            var backupPath = await BackUpOriginalAsync(originalBytes, cancellationToken);
            NormalizeLegacyPhotoUrls(reciters, _options.LegacyContentPrefix, _options.PhotosPrefix);
            var completeReciters = await ListCompleteRecitersAsync(cancellationToken);
            var newReciters = completeReciters
                .Where(reciter => !existingIds.Contains(reciter.Id))
                .OrderBy(reciter => reciter.Id, StringComparer.Ordinal)
                .ToArray();

            var displayNames = await ResolveDisplayNamesAsync(
                newReciters.Select(reciter => reciter.Id).ToArray(),
                cancellationToken);

            foreach (var reciter in newReciters)
            {
                var displayName = displayNames.GetValueOrDefault(reciter.Id);
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = ToTitleCase(reciter.Id);
                    logger.LogWarning(
                        "No catalog display name was found for complete R2 reciter {NormalizedName}; using fallback name {FallbackName}.",
                        reciter.Id,
                        displayName);
                }

                reciters.Add(new JsonObject
                {
                    ["id"] = reciter.Id,
                    ["name"] = displayName,
                    ["photo_url"] = null,
                    ["total_size_bytes"] = reciter.TotalSizeBytes
                });
            }

            var updatedAtUtc = DateTimeOffset.UtcNow;
            document["updated_at"] = updatedAtUtc.ToString("O", CultureInfo.InvariantCulture);
            var updatedBytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);

            await r2Client.PutObjectAsync(new R2PutObjectRequest
            {
                BucketName = _options.BucketName,
                Key = _options.RecitersMetadataKey,
                ContentBytes = updatedBytes,
                ContentType = JsonContentType
            }, cancellationToken);

            logger.LogInformation(
                "Updated R2 reciters metadata. Complete live reciters: {CompleteReciterCount}; Existing entries: {ExistingCount}; Added entries: {AddedCount}; Backup: {BackupPath}.",
                completeReciters.Count,
                existingIds.Count,
                newReciters.Length,
                backupPath);

            return new R2RecitersMetadataUpdateResult(
                updatedAtUtc,
                completeReciters.Count,
                existingIds.Count,
                newReciters.Select(reciter => reciter.Id).ToArray(),
                backupPath);
        }
        finally
        {
            UpdateLock.Release();
        }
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

    private static JsonObject ParseDocument(byte[] originalBytes, string metadataKey)
    {
        try
        {
            return JsonNode.Parse(originalBytes) as JsonObject
                ?? throw new InvalidDataException($"R2 object '{metadataKey}' must contain a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"R2 object '{metadataKey}' contains invalid JSON.", exception);
        }
    }

    private static JsonArray GetReciters(JsonObject document, string metadataKey)
    {
        return document["reciters"] as JsonArray
            ?? throw new InvalidDataException($"R2 object '{metadataKey}' must contain a reciters array.");
    }

    private static HashSet<string> GetExistingIds(JsonArray reciters, string metadataKey)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in reciters)
        {
            if (node is not JsonObject reciter ||
                reciter["id"] is not JsonValue idValue ||
                !idValue.TryGetValue<string>(out var id) ||
                string.IsNullOrWhiteSpace(id))
            {
                throw new InvalidDataException($"Every entry in '{metadataKey}' must have a non-empty string id.");
            }

            ids.Add(id);
        }

        return ids;
    }

    private static void NormalizeLegacyPhotoUrls(
        JsonArray reciters,
        string legacyContentPrefix,
        string photosPrefix)
    {
        var legacySegment = $"/{R2ObjectKeyBuilder.NormalizePrefix(legacyContentPrefix)}/_photos/";
        var photosSegment = $"/{R2ObjectKeyBuilder.NormalizePrefix(photosPrefix)}/";

        foreach (var node in reciters)
        {
            if (node is not JsonObject reciter ||
                reciter["photo_url"] is not JsonValue photoUrlValue ||
                !photoUrlValue.TryGetValue<string>(out var photoUrl) ||
                string.IsNullOrWhiteSpace(photoUrl))
            {
                continue;
            }

            if (photoUrl.Contains(legacySegment, StringComparison.OrdinalIgnoreCase))
            {
                reciter["photo_url"] = photoUrl.Replace(legacySegment, photosSegment, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private async Task<string> BackUpOriginalAsync(byte[] originalBytes, CancellationToken cancellationToken)
    {
        var backupDirectory = Path.Combine(localStoragePaths.GetRuntimePaths().DataRoot, "reciters-json-backups");
        Directory.CreateDirectory(backupDirectory);

        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(backupDirectory, $"reciters-{timestamp}.json");
        await File.WriteAllBytesAsync(backupPath, originalBytes, cancellationToken);
        return backupPath;
    }

    private async Task<IReadOnlyList<CompleteReciter>> ListCompleteRecitersAsync(CancellationToken cancellationToken)
    {
        var objects = new List<R2ObjectInfoResponse>();
        string? continuationToken = null;
        var prefix = R2ObjectKeyBuilder.BuildListPrefix(_options.AudioPrefix);

        do
        {
            var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
            {
                BucketName = _options.BucketName,
                Prefix = prefix,
                MaxKeys = 1000,
                ContinuationToken = continuationToken
            }, cancellationToken);

            objects.AddRange(response.Objects);
            continuationToken = response.IsTruncated == true
                ? response.NextContinuationToken
                : null;
        }
        while (!string.IsNullOrWhiteSpace(continuationToken));

        return objects
            .Select(remoteObject => TryParseAudioObject(remoteObject, prefix))
            .OfType<ParsedAudioObject>()
            .GroupBy(remoteObject => remoteObject.ReciterId, StringComparer.Ordinal)
            .Where(group => group.Select(remoteObject => remoteObject.SurahNumber).Distinct().Count() == 114)
            .Select(group => new CompleteReciter(
                group.First().ReciterId,
                group.Sum(remoteObject => remoteObject.SizeBytes)))
            .OrderBy(reciter => reciter.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<Dictionary<string, string>> ResolveDisplayNamesAsync(
        IReadOnlyCollection<string> normalizedNames,
        CancellationToken cancellationToken)
    {
        if (normalizedNames.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var requestedNames = normalizedNames.ToArray();
        var rows = await dbContext.Reciters
            .AsNoTracking()
            .Where(reciter => requestedNames.Contains(reciter.NormalizedName))
            .Select(reciter => new { reciter.NormalizedName, reciter.DisplayName })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            reciter => reciter.NormalizedName,
            reciter => reciter.DisplayName,
            StringComparer.OrdinalIgnoreCase);
    }

    private static ParsedAudioObject? TryParseAudioObject(R2ObjectInfoResponse remoteObject, string prefix)
    {
        if (!remoteObject.Key.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var relativeKey = remoteObject.Key[prefix.Length..];
        var parts = relativeKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            parts[0].Length == 0 ||
            parts[1].Length != 7 ||
            !parts[1].EndsWith(".mp3", StringComparison.Ordinal) ||
            !int.TryParse(parts[1].AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var surahNumber) ||
            surahNumber is < 1 or > 114 ||
            parts[1][3] != '.')
        {
            return null;
        }

        return new ParsedAudioObject(parts[0], surahNumber, remoteObject.Size ?? 0);
    }

    private static string ToTitleCase(string reciterId)
    {
        var words = reciterId
            .Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(word.ToLowerInvariant()));

        return string.Join(' ', words);
    }

    private sealed record ParsedAudioObject(string ReciterId, int SurahNumber, long SizeBytes);

    private sealed record CompleteReciter(string Id, long TotalSizeBytes);
}

public sealed record R2RecitersMetadataUpdateResult(
    DateTimeOffset UpdatedAtUtc,
    int CompleteLiveReciterCount,
    int ExistingReciterCount,
    IReadOnlyList<string> AddedReciterIds,
    string BackupPath)
{
    public int AddedReciterCount => AddedReciterIds.Count;
}
