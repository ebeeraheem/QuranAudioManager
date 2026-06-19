using System.Text.RegularExpressions;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed partial class R2LegacyPrefixMoveService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    IOptions<ConfigR2Options> options,
    ILogger<R2LegacyPrefixMoveService> logger)
{
    private readonly ConfigR2Options _options = options.Value;

    public async Task RunMoveAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("R2 legacy prefix move job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning("R2 legacy prefix move job {JobId} is in status {JobStatus} and cannot be started.", jobId, job.Status);
            return;
        }

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Severity = JobEventSeverity.Warning,
            Message = "R2 legacy prefix move started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var plan = await BuildPlanAsync(CancellationToken.None);
            job.TotalCount = plan.PlannedMoves.Count;
            await dbContext.SaveChangesAsync();

            if (plan.Conflicts.Count > 0)
            {
                throw new InvalidOperationException($"Legacy prefix move has {plan.Conflicts.Count} target conflicts. Resolve conflicts or inspect dry run before running.");
            }

            foreach (var move in plan.PlannedMoves)
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                await CopyOrTransformAsync(move, CancellationToken.None);

                var copiedObject = await FindObjectAsync(move.TargetKey, CancellationToken.None);
                if (copiedObject is null)
                {
                    throw new InvalidOperationException($"Copied object '{move.TargetKey}' could not be verified.");
                }

                await r2Client.DeleteObjectAsync(new R2DeleteObjectRequest
                {
                    BucketName = _options.BucketName,
                    Key = move.SourceKey
                }, CancellationToken.None);

                job.SucceededCount++;
                await dbContext.SaveChangesAsync();
            }

            var cancellationRequestedAtUtc = await GetCancellationRequestedAtUtcAsync(job.Id, CancellationToken.None);
            job.CancellationRequestedAtUtc = cancellationRequestedAtUtc;
            job.Status = cancellationRequestedAtUtc is not null ? JobStatus.Cancelled : JobStatus.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = job.Status == JobStatus.Completed ? JobEventSeverity.Information : JobEventSeverity.Warning,
                Message = $"R2 legacy prefix move {(job.Status == JobStatus.Completed ? "completed" : "cancelled")}. Moved {job.SucceededCount} objects."
            });

            await dbContext.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "R2 legacy prefix move job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"R2 legacy prefix move failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    public async Task<R2LegacyPrefixMovePlan> BuildPlanAsync(CancellationToken cancellationToken)
    {
        var legacyPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.LegacyContentPrefix);
        var legacyObjects = await ListObjectsAsync(legacyPrefix, cancellationToken);
        var allTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plannedMoves = new List<R2LegacyObjectMove>();
        var unmappedObjects = new List<R2ObjectSummary>();

        foreach (var remoteObject in legacyObjects)
        {
            var targetKey = TryBuildTargetKey(remoteObject.Key, legacyPrefix);
            if (targetKey is null)
            {
                unmappedObjects.Add(remoteObject);
                continue;
            }

            plannedMoves.Add(new R2LegacyObjectMove(remoteObject.Key, targetKey, remoteObject.SizeBytes));
            allTargetKeys.Add(targetKey);
        }

        var conflicts = new List<R2LegacyObjectConflict>();
        foreach (var targetKey in allTargetKeys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var existing = await FindObjectAsync(targetKey, cancellationToken);
            if (existing is not null)
            {
                conflicts.Add(new R2LegacyObjectConflict(targetKey, existing.SizeBytes, existing.ETag));
            }
        }

        return new R2LegacyPrefixMovePlan(
            _options.BucketName,
            legacyPrefix,
            plannedMoves.OrderBy(move => move.SourceKey, StringComparer.Ordinal).ToList(),
            conflicts,
            unmappedObjects.OrderBy(remoteObject => remoteObject.Key, StringComparer.Ordinal).ToList());
    }

    private string? TryBuildTargetKey(string sourceKey, string legacyPrefix)
    {
        if (!sourceKey.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var relativeKey = sourceKey[legacyPrefix.Length..];
        if (relativeKey.Equals("reciters.json", StringComparison.OrdinalIgnoreCase))
        {
            return _options.RecitersMetadataKey.Trim().TrimStart('/');
        }

        const string legacyPhotosPrefix = "_photos/";
        if (relativeKey.StartsWith(legacyPhotosPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return $"{R2ObjectKeyBuilder.NormalizePrefix(_options.PhotosPrefix)}/{relativeKey[legacyPhotosPrefix.Length..]}";
        }

        var audioMatch = LegacyAudioKeyRegex().Match(relativeKey);
        if (!audioMatch.Success)
        {
            return null;
        }

        return $"{R2ObjectKeyBuilder.NormalizePrefix(_options.AudioPrefix)}/{audioMatch.Groups["reciter"].Value}/{audioMatch.Groups["file"].Value}";
    }

    private async Task CopyOrTransformAsync(R2LegacyObjectMove move, CancellationToken cancellationToken)
    {
        if (move.TargetKey.Equals(_options.RecitersMetadataKey, StringComparison.OrdinalIgnoreCase))
        {
            var response = await r2Client.GetObjectAsync(new R2GetObjectRequest
            {
                BucketName = _options.BucketName,
                Key = move.SourceKey
            }, cancellationToken);

            var content = response.ContentBytes is { Length: > 0 }
                ? System.Text.Encoding.UTF8.GetString(response.ContentBytes)
                : string.Empty;
            var legacySegment = $"/{R2ObjectKeyBuilder.NormalizePrefix(_options.LegacyContentPrefix)}/_photos/";
            var photosSegment = $"/{R2ObjectKeyBuilder.NormalizePrefix(_options.PhotosPrefix)}/";
            var updatedContent = content.Replace(legacySegment, photosSegment, StringComparison.OrdinalIgnoreCase);

            await r2Client.PutObjectAsync(new R2PutObjectRequest
            {
                BucketName = _options.BucketName,
                Key = move.TargetKey,
                ContentBytes = System.Text.Encoding.UTF8.GetBytes(updatedContent),
                ContentType = "application/json"
            }, cancellationToken);

            return;
        }

        await r2Client.CopyObjectAsync(new R2CopyObjectRequest
        {
            SourceBucketName = _options.BucketName,
            SourceKey = move.SourceKey,
            DestinationBucketName = _options.BucketName,
            DestinationKey = move.TargetKey
        }, cancellationToken);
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

        return results;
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

    [GeneratedRegex(@"^(?<reciter>[^/]+)/(?<file>\d{3}\.mp3)$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyAudioKeyRegex();
}

public sealed record R2LegacyPrefixMovePlan(
    string BucketName,
    string LegacyPrefix,
    IReadOnlyList<R2LegacyObjectMove> PlannedMoves,
    IReadOnlyList<R2LegacyObjectConflict> Conflicts,
    IReadOnlyList<R2ObjectSummary> UnmappedObjects);

public sealed record R2LegacyObjectMove(string SourceKey, string TargetKey, long SizeBytes);

public sealed record R2LegacyObjectConflict(string TargetKey, long SizeBytes, string? ETag);
