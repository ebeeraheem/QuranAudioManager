using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.R2;

public sealed partial class R2StructureService(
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

            var result = Summarize(objects, scannedAtUtc, job.Id);
            var resultJson = JsonSerializer.Serialize(result, JsonOptions);

            dbContext.R2StructureScans.Add(new R2StructureScan
            {
                JobId = job.Id,
                ScannedAtUtc = scannedAtUtc,
                BucketName = _options.BucketName,
                TotalObjectCount = result.TotalObjectCount,
                MetadataObjectCount = result.MetadataObjectCount,
                AudioObjectCount = result.AudioObjectCount,
                PhotoObjectCount = result.PhotoObjectCount,
                OtherObjectCount = result.OtherObjectCount,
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

    private R2StructureScanResult Summarize(
        IReadOnlyList<R2ObjectSummary> objects,
        DateTimeOffset scannedAtUtc,
        long jobId)
    {
        var metadataKey = _options.RecitersMetadataKey.Trim().TrimStart('/');
        var audioPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.AudioPrefix);
        var photosPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.PhotosPrefix);

        var metadataObjectCount = 0;
        var audioObjectCount = 0;
        var photoObjectCount = 0;
        var otherObjectCount = 0;
        var audioRows = new List<AudioObjectRow>();
        var photoKeysByReciter = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var malformedAudioKeys = new List<string>();
        var unexpectedKeys = new List<string>();

        foreach (var remoteObject in objects.OrderBy(remoteObject => remoteObject.Key, StringComparer.Ordinal))
        {
            if (remoteObject.Key.Equals(metadataKey, StringComparison.OrdinalIgnoreCase))
            {
                metadataObjectCount++;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(audioPrefix) &&
                remoteObject.Key.StartsWith(audioPrefix, StringComparison.OrdinalIgnoreCase))
            {
                audioObjectCount++;
                var relativeKey = remoteObject.Key[audioPrefix.Length..];
                var match = AudioObjectRegex().Match(relativeKey);
                if (!match.Success ||
                    !int.TryParse(match.Groups["surah"].Value, out var surahNumber) ||
                    surahNumber is < 1 or > 114)
                {
                    malformedAudioKeys.Add(remoteObject.Key);
                    continue;
                }

                audioRows.Add(new AudioObjectRow(
                    match.Groups["reciter"].Value,
                    surahNumber,
                    remoteObject.Key,
                    remoteObject.SizeBytes));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(photosPrefix) &&
                remoteObject.Key.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase))
            {
                photoObjectCount++;
                var relativeKey = remoteObject.Key[photosPrefix.Length..];
                var normalizedName = Path.GetFileNameWithoutExtension(relativeKey);
                if (string.IsNullOrWhiteSpace(normalizedName) ||
                    relativeKey.Contains('/', StringComparison.Ordinal))
                {
                    unexpectedKeys.Add(remoteObject.Key);
                    continue;
                }

                if (!photoKeysByReciter.TryGetValue(normalizedName, out var keys))
                {
                    keys = [];
                    photoKeysByReciter[normalizedName] = keys;
                }

                keys.Add(remoteObject.Key);
                continue;
            }

            otherObjectCount++;
            unexpectedKeys.Add(remoteObject.Key);
        }

        var duplicateSurahFiles = audioRows
            .GroupBy(row => new { row.NormalizedName, row.SurahNumber })
            .Where(grouping => grouping.Count() > 1)
            .Select(grouping => new R2DuplicateSurahIssue(
                grouping.Key.NormalizedName,
                grouping.Key.SurahNumber,
                grouping.Select(row => row.Key).OrderBy(key => key, StringComparer.Ordinal).ToList()))
            .OrderBy(issue => issue.NormalizedName, StringComparer.Ordinal)
            .ThenBy(issue => issue.SurahNumber)
            .ToList();

        var audioReciters = audioRows
            .GroupBy(row => row.NormalizedName, StringComparer.OrdinalIgnoreCase)
            .Select(grouping =>
            {
                var surahNumbers = grouping
                    .Select(row => row.SurahNumber)
                    .Distinct()
                    .Order()
                    .ToHashSet();
                var missingSurahNumbers = Enumerable.Range(1, 114)
                    .Where(surahNumber => !surahNumbers.Contains(surahNumber))
                    .ToList();

                return new R2AudioReciterSummary(
                    grouping.Key,
                    surahNumbers.Count,
                    grouping.Sum(row => row.SizeBytes),
                    missingSurahNumbers.Count == 0,
                    missingSurahNumbers);
            })
            .OrderBy(summary => summary.NormalizedName, StringComparer.Ordinal)
            .ToList();

        var incompleteReciters = audioReciters
            .Where(summary => !summary.IsComplete)
            .Select(summary => new R2IncompleteReciterIssue(
                summary.NormalizedName,
                summary.SurahCount,
                summary.MissingSurahNumbers))
            .ToList();

        var photoReciters = photoKeysByReciter
            .Select(pair => new R2PhotoReciterSummary(
                pair.Key,
                pair.Value.Count,
                pair.Value.OrderBy(key => key, StringComparer.Ordinal).ToList()))
            .OrderBy(summary => summary.NormalizedName, StringComparer.Ordinal)
            .ToList();

        return new R2StructureScanResult(
            scannedAtUtc,
            jobId,
            _options.BucketName,
            objects.Count,
            metadataObjectCount,
            audioObjectCount,
            photoObjectCount,
            otherObjectCount,
            audioReciters,
            photoReciters,
            new R2StructureIssues(
                malformedAudioKeys.OrderBy(key => key, StringComparer.Ordinal).ToList(),
                incompleteReciters,
                duplicateSurahFiles,
                unexpectedKeys.OrderBy(key => key, StringComparer.Ordinal).ToList()));
    }

    [GeneratedRegex(@"^(?<reciter>[^/]+)/(?<surah>\d{3})\.mp3$", RegexOptions.IgnoreCase)]
    private static partial Regex AudioObjectRegex();

    private sealed record AudioObjectRow(
        string NormalizedName,
        int SurahNumber,
        string Key,
        long SizeBytes);
}

public sealed record R2StructureScanResult(
    DateTimeOffset ScannedAtUtc,
    long JobId,
    string BucketName,
    int TotalObjectCount,
    int MetadataObjectCount,
    int AudioObjectCount,
    int PhotoObjectCount,
    int OtherObjectCount,
    IReadOnlyList<R2AudioReciterSummary> AudioReciters,
    IReadOnlyList<R2PhotoReciterSummary> PhotoReciters,
    R2StructureIssues Issues);

public sealed record R2AudioReciterSummary(
    string NormalizedName,
    int SurahCount,
    long TotalSizeBytes,
    bool IsComplete,
    IReadOnlyList<int> MissingSurahNumbers);

public sealed record R2PhotoReciterSummary(
    string NormalizedName,
    int PhotoCount,
    IReadOnlyList<string> Keys);

public sealed record R2StructureIssues(
    IReadOnlyList<string> MalformedAudioKeys,
    IReadOnlyList<R2IncompleteReciterIssue> IncompleteReciters,
    IReadOnlyList<R2DuplicateSurahIssue> DuplicateSurahFiles,
    IReadOnlyList<string> UnexpectedKeys);

public sealed record R2IncompleteReciterIssue(
    string NormalizedName,
    int SurahCount,
    IReadOnlyList<int> MissingSurahNumbers);

public sealed record R2DuplicateSurahIssue(
    string NormalizedName,
    int SurahNumber,
    IReadOnlyList<string> Keys);
