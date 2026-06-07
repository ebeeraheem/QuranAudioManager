using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using HtmlAgilityPack;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;

namespace QuranAudioManager.Catalog;

public sealed partial class QuranicAudioCatalogService(
    HttpClient httpClient,
    QuranAudioManagerDbContext dbContext,
    IServiceScopeFactory scopeFactory,
    IOptions<QuranicAudioOptions> options,
    ILogger<QuranicAudioCatalogService> logger)
{
    private readonly QuranicAudioOptions _options = options.Value;

    public async Task RunCatalogSyncAsync(long jobId)
    {
        var job = await dbContext.Jobs.FirstOrDefaultAsync(job => job.Id == jobId);
        if (job is null)
        {
            logger.LogError("Catalog sync job {JobId} was not found.", jobId);
            return;
        }

        if (job.Status != JobStatus.Queued)
        {
            logger.LogWarning(
                "Catalog sync job {JobId} is in status {JobStatus} and cannot be started.",
                jobId,
                job.Status);
            return;
        }

        logger.LogInformation("Catalog sync job {JobId} started.", jobId);

        job.Status = JobStatus.Running;
        job.StartedAtUtc = DateTimeOffset.UtcNow;
        dbContext.JobEvents.Add(new JobEvent
        {
            JobId = job.Id,
            Message = "QuranicAudio catalog sync started."
        });
        await dbContext.SaveChangesAsync();

        try
        {
            var discoveredReciters = await DiscoverRecitersAsync(CancellationToken.None);
            job.TotalCount = discoveredReciters.Count;
            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Catalog sync job {JobId} discovered {ReciterCount} reciter links.",
                jobId,
                discoveredReciters.Count);

            var reciterResults = new ConcurrentBag<ReciterSyncResult>();
            await Parallel.ForEachAsync(
                discoveredReciters,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = _options.CatalogPageConcurrency
                },
                async (discoveredReciter, cancellationToken) =>
            {
                if (await IsCancellationRequestedAsync(job.Id, cancellationToken))
                {
                    return;
                }

                try
                {
                    await Task.Delay(_options.RequestDelay, cancellationToken);
                    var catalog = await DiscoverReciterFilesAsync(discoveredReciter, cancellationToken);
                    reciterResults.Add(ReciterSyncResult.Success(catalog));

                    logger.LogInformation(
                        "Catalog sync job {JobId} discovered {FileCount} files for reciter {SourceSiteId} ({DisplayName}).",
                        jobId,
                        catalog.Files.Count,
                        catalog.SourceSiteId,
                        catalog.DisplayName);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(
                        exception,
                        "Failed to sync QuranicAudio reciter {SourceSiteId} ({DisplayName}).",
                        discoveredReciter.SourceSiteId,
                        discoveredReciter.DisplayName);

                    reciterResults.Add(ReciterSyncResult.Failure(discoveredReciter, exception.Message));
                }
            });

            foreach (var reciterResult in reciterResults.OrderBy(result => result.Reciter.SourceSiteId))
            {
                if (await IsCancellationRequestedAsync(job.Id, CancellationToken.None))
                {
                    break;
                }

                if (reciterResult.Catalog is null)
                {
                    job.FailedCount++;
                    dbContext.JobEvents.Add(new JobEvent
                    {
                        JobId = job.Id,
                        Severity = JobEventSeverity.Warning,
                        Message = $"Failed to sync QuranicAudio reciter '{reciterResult.Reciter.DisplayName}': {reciterResult.ErrorMessage}",
                        RelatedReciterName = reciterResult.Reciter.DisplayName
                    });
                    continue;
                }

                await UpsertReciterCatalogAsync(reciterResult.Catalog);
                job.SucceededCount++;
            }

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
                    ? $"QuranicAudio catalog sync cancelled. {job.SucceededCount} reciters synced, {job.FailedCount} failed before cancellation."
                    : $"QuranicAudio catalog sync finished. {job.SucceededCount} reciters synced, {job.FailedCount} failed."
            });

            await dbContext.SaveChangesAsync();

            logger.LogInformation(
                "Catalog sync job {JobId} finished with status {JobStatus}. Succeeded: {SucceededCount}; Failed: {FailedCount}.",
                jobId,
                job.Status,
                job.SucceededCount,
                job.FailedCount);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Catalog sync job {JobId} failed.", jobId);

            job.Status = JobStatus.Failed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            job.ErrorMessage = exception.Message;
            dbContext.JobEvents.Add(new JobEvent
            {
                JobId = job.Id,
                Severity = JobEventSeverity.Error,
                Message = $"QuranicAudio catalog sync failed: {exception.Message}"
            });

            await dbContext.SaveChangesAsync();
        }
    }

    private async Task<IReadOnlyList<DiscoveredReciter>> DiscoverRecitersAsync(CancellationToken cancellationToken)
    {
        var html = await GetStringWithRetryAsync("/", cancellationToken);
        var document = LoadHtml(html);
        var anchors = document.DocumentNode.SelectNodes("//a[@href]");

        var reciters = anchors
            .Select(TryCreateDiscoveredReciter)
            .OfType<DiscoveredReciter>()
            .GroupBy(reciter => reciter.SourceSiteId)
            .Select(grouping => grouping.First())
            .OrderBy(reciter => reciter.DisplayName)
            .ToArray();

        return reciters;
    }

    private async Task<DiscoveredReciterCatalog> DiscoverReciterFilesAsync(
        DiscoveredReciter discoveredReciter,
        CancellationToken cancellationToken)
    {
        var html = await GetStringWithRetryAsync(discoveredReciter.SourcePagePath, cancellationToken);
        var document = LoadHtml(html);

        var displayName = CleanText(document.DocumentNode.SelectSingleNode("//h1").InnerText);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = discoveredReciter.DisplayName;
        }

        var anchors = document.DocumentNode.SelectNodes("//a[@href]");
        var files = anchors
            .Where(anchor => IsDownloadLink(anchor.GetAttributeValue("href", string.Empty)))
            .Select(TryCreateDiscoveredFile)
            .OfType<DiscoveredFile>()
            .GroupBy(file => new { file.SurahNumber, file.SourceDownloadUrl })
            .Select(grouping => grouping.First())
            .OrderBy(file => file.SurahNumber)
            .ToArray();

        return new DiscoveredReciterCatalog(
            discoveredReciter.SourceSiteId,
            displayName,
            NormalizeDisplayName(displayName),
            BuildAbsoluteUri(discoveredReciter.SourcePagePath).ToString(),
            files);
    }

    private async Task UpsertReciterCatalogAsync(DiscoveredReciterCatalog catalog)
    {
        var now = DateTimeOffset.UtcNow;
        var reciter = await dbContext.Reciters
            .Include(reciter => reciter.Files)
            .FirstOrDefaultAsync(reciter => reciter.SourceSiteId == catalog.SourceSiteId);

        if (reciter is null)
        {
            reciter = new Reciter
            {
                SourceSiteId = catalog.SourceSiteId,
                FirstSeenAtUtc = now
            };

            dbContext.Reciters.Add(reciter);
        }

        reciter.DisplayName = catalog.DisplayName;
        reciter.NormalizedName = catalog.NormalizedName;
        reciter.SourcePageUrl = catalog.SourcePageUrl;
        reciter.DiscoveredSurahCount = catalog.Files.Count;
        reciter.CollectionKind = catalog.Files.Count == 114 ? CollectionKind.Complete : CollectionKind.Partial;
        reciter.LastSeenAtUtc = now;

        foreach (var discoveredFile in catalog.Files)
        {
            var file = reciter.Files.FirstOrDefault(file =>
                file.SurahNumber == discoveredFile.SurahNumber &&
                file.SourceDownloadUrl == discoveredFile.SourceDownloadUrl);

            if (file is null)
            {
                file = new RecitationFile
                {
                    SurahNumber = discoveredFile.SurahNumber,
                    SourceDownloadUrl = discoveredFile.SourceDownloadUrl
                };

                reciter.Files.Add(file);
            }

            file.SurahName = discoveredFile.SurahName;
            file.DurationText = discoveredFile.DurationText;
            file.SourceExtension = discoveredFile.SourceExtension;
        }

        await dbContext.SaveChangesAsync();
    }

    private async Task<string> GetStringWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        Exception? lastException = null;

        for (var attempt = 1; attempt <= _options.RetryCount + 1; attempt++)
        {
            try
            {
                using var response = await httpClient.GetAsync(path, cancellationToken);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (Exception exception) when (attempt <= _options.RetryCount)
            {
                lastException = exception;
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                await Task.Delay(delay, cancellationToken);
            }
        }

        throw new InvalidOperationException($"Failed to fetch '{path}' after retrying.", lastException);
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

    private DiscoveredReciter? TryCreateDiscoveredReciter(HtmlNode anchor)
    {
        var href = anchor.GetAttributeValue("href", string.Empty);
        var path = href;
        if (Uri.TryCreate(_options.BaseUrl, href, out var uri))
        {
            path = uri.AbsolutePath;
        }

        var match = ReciterPathRegex().Match(path);
        if (!match.Success)
        {
            return null;
        }

        var displayName = CleanText(anchor.InnerText);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        var sourceSiteId = match.Groups["id"].Value;
        return new DiscoveredReciter(
            sourceSiteId,
            displayName,
            $"/quran/{sourceSiteId}");
    }

    private DiscoveredFile? TryCreateDiscoveredFile(HtmlNode anchor)
    {
        var href = anchor.GetAttributeValue("href", string.Empty);
        if (!Uri.TryCreate(href, UriKind.Absolute, out var downloadUri))
        {
            return null;
        }

        var fileName = Path.GetFileName(downloadUri.AbsolutePath);
        var surahMatch = SurahFileRegex().Match(fileName);
        if (!surahMatch.Success ||
            !int.TryParse(surahMatch.Groups["surah"].Value, out var surahNumber) ||
            surahNumber is < 1 or > 114)
        {
            return null;
        }

        var textParts = GetSurahTextParts(anchor);
        var surahName = textParts.FirstOrDefault(part => part.StartsWith("Surat ", StringComparison.OrdinalIgnoreCase)) ??
            $"Surah {surahNumber:000}";
        var duration = textParts.FirstOrDefault(part => DurationRegex().IsMatch(part));
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();

        return new DiscoveredFile(
            surahNumber,
            CleanText(surahName),
            duration,
            downloadUri.ToString(),
            extension);
    }

    private static IReadOnlyList<string> GetSurahTextParts(HtmlNode anchor)
    {
        var container = anchor.Ancestors("li").FirstOrDefault() ?? anchor.ParentNode;
        return container
            .DescendantsAndSelf()
            .Where(node => node.NodeType == HtmlNodeType.Text)
            .Select(node => CleanText(node.InnerText))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .ToArray();
    }

    private static HtmlDocument LoadHtml(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        return document;
    }

    private Uri BuildAbsoluteUri(string path)
    {
        return new Uri(_options.BaseUrl, path);
    }

    private static bool IsDownloadLink(string href)
    {
        return Uri.TryCreate(href, UriKind.Absolute, out var uri) &&
            uri.Host.Equals("download.quranicaudio.com", StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanText(string? text)
    {
        return WebUtility.HtmlDecode(text ?? string.Empty).Trim();
    }

    private static string NormalizeDisplayName(string displayName)
    {
        var normalized = displayName.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        var previousWasSeparator = false;

        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                previousWasSeparator = false;
                continue;
            }

            if (previousWasSeparator) continue;
            
            builder.Append('-');
            previousWasSeparator = true;
        }

        return builder.ToString().Trim('-');
    }

    [GeneratedRegex(@"^/quran/(?<id>\d+)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex ReciterPathRegex();

    [GeneratedRegex(@"(?<surah>\d{3})\.[a-z0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex SurahFileRegex();

    [GeneratedRegex(@"^\d{2}:\d{2}(:\d{2})?$")]
    private static partial Regex DurationRegex();

    private sealed record DiscoveredReciter(
        string SourceSiteId,
        string DisplayName,
        string SourcePagePath);

    private sealed record DiscoveredReciterCatalog(
        string SourceSiteId,
        string DisplayName,
        string NormalizedName,
        string SourcePageUrl,
        IReadOnlyList<DiscoveredFile> Files);

    private sealed record DiscoveredFile(
        int SurahNumber,
        string SurahName,
        string? DurationText,
        string SourceDownloadUrl,
        string SourceExtension);

    private sealed record ReciterSyncResult(
        DiscoveredReciter Reciter,
        DiscoveredReciterCatalog? Catalog,
        string? ErrorMessage)
    {
        public static ReciterSyncResult Success(DiscoveredReciterCatalog catalog) =>
            new(new DiscoveredReciter(catalog.SourceSiteId, catalog.DisplayName, $"/quran/{catalog.SourceSiteId}"), catalog, null);

        public static ReciterSyncResult Failure(DiscoveredReciter reciter, string errorMessage) =>
            new(reciter, null, errorMessage);
    }
}
