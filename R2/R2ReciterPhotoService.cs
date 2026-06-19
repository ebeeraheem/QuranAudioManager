using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed class R2ReciterPhotoService(
    IR2Client r2Client,
    QuranAudioManagerDbContext dbContext,
    ILocalStoragePaths localStoragePaths,
    IOptions<ConfigR2Options> options,
    ILogger<R2ReciterPhotoService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ConfigR2Options _options = options.Value;

    public async Task<R2ReciterPhotoUpdateResult?> UpdatePhotoAsync(
        string normalizedName,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        await using var stream = file.OpenReadStream();
        using var memoryStream = new MemoryStream();
        await stream.CopyToAsync(memoryStream, cancellationToken);
        var bytes = memoryStream.ToArray();

        var imageInfo = TryIdentifyImage(bytes);
        if (imageInfo is null)
        {
            throw new InvalidDataException("Photo must be a valid jpg, jpeg, png, webp, or avif image.");
        }

        var originalBytes = await DownloadMetadataAsync(cancellationToken);
        var document = ParseMetadata(originalBytes);
        var reciter = FindReciter(document, normalizedName);
        var createdMetadataEntry = false;
        if (reciter is null)
        {
            var createdReciter = await TryCreateMissingMetadataEntryAsync(document, normalizedName, cancellationToken);
            if (createdReciter is null)
            {
                return null;
            }

            reciter = createdReciter;
            createdMetadataEntry = true;
        }

        var backupPath = await BackUpOriginalAsync(originalBytes, cancellationToken);
        var photoKey = BuildPhotoKey(_options.PhotosPrefix, normalizedName, imageInfo.Extension);
        var photoUrl = $"{_options.PublicBaseUrl.TrimEnd('/')}/{photoKey}";

        await r2Client.PutObjectAsync(new R2PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = photoKey,
            ContentBytes = bytes,
            ContentType = imageInfo.ContentType
        }, cancellationToken);

        reciter["photo_url"] = photoUrl;
        document["updated_at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var updatedBytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);

        await r2Client.PutObjectAsync(new R2PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = _options.RecitersMetadataKey,
            ContentBytes = updatedBytes,
            ContentType = "application/json"
        }, cancellationToken);

        var stalePhotoKeys = await ListExistingPhotoKeysAsync(normalizedName, cancellationToken);
        foreach (var stalePhotoKey in stalePhotoKeys.Where(key => !key.Equals(photoKey, StringComparison.OrdinalIgnoreCase)))
        {
            await r2Client.DeleteObjectAsync(new R2DeleteObjectRequest
            {
                BucketName = _options.BucketName,
                Key = stalePhotoKey
            }, cancellationToken);
        }

        logger.LogInformation(
            "Updated R2 photo for reciter {NormalizedName}. Key: {PhotoKey}; metadata entry created: {CreatedMetadataEntry}; stale photos deleted: {DeletedCount}.",
            normalizedName,
            photoKey,
            createdMetadataEntry,
            stalePhotoKeys.Count(key => !key.Equals(photoKey, StringComparison.OrdinalIgnoreCase)));

        return new R2ReciterPhotoUpdateResult(
            normalizedName,
            photoKey,
            photoUrl,
            imageInfo.ContentType,
            bytes.Length,
            createdMetadataEntry,
            backupPath,
            stalePhotoKeys.Where(key => !key.Equals(photoKey, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private async Task<JsonObject?> TryCreateMissingMetadataEntryAsync(
        JsonObject document,
        string normalizedName,
        CancellationToken cancellationToken)
    {
        var localReciter = await dbContext.Reciters
            .AsNoTracking()
            .Where(reciter => reciter.NormalizedName == normalizedName)
            .Select(reciter => new { reciter.NormalizedName, reciter.DisplayName })
            .FirstOrDefaultAsync(cancellationToken);
        if (localReciter is null)
        {
            return null;
        }

        var audioSummary = await GetLiveAudioSummaryAsync(normalizedName, cancellationToken);
        if (!audioSummary.IsComplete)
        {
            throw new InvalidOperationException(
                $"Reciter '{normalizedName}' is not in reciters.json yet and live R2 audio is incomplete ({audioSummary.SurahCount}/114 canonical files found). Upload all audio files first, then upload the photo.");
        }

        var reciters = GetReciters(document);
        var reciter = new JsonObject
        {
            ["id"] = localReciter.NormalizedName,
            ["name"] = localReciter.DisplayName,
            ["photo_url"] = null,
            ["total_size_bytes"] = audioSummary.TotalSizeBytes
        };
        reciters.Add(reciter);

        logger.LogInformation(
            "Created missing reciters.json entry for manually added reciter {NormalizedName} during photo upload.",
            normalizedName);

        return reciter;
    }

    private async Task<LiveAudioSummary> GetLiveAudioSummaryAsync(
        string normalizedName,
        CancellationToken cancellationToken)
    {
        var prefix = R2ObjectKeyBuilder.BuildReciterAudioPrefix(_options.AudioPrefix, normalizedName);
        var surahNumbers = new HashSet<int>();
        var totalSizeBytes = 0L;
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

            foreach (var remoteObject in response.Objects)
            {
                if (TryParseCanonicalSurahNumber(remoteObject.Key, prefix, out var surahNumber))
                {
                    surahNumbers.Add(surahNumber);
                    totalSizeBytes += remoteObject.Size ?? 0;
                }
            }

            continuationToken = response.IsTruncated == true
                ? response.NextContinuationToken
                : null;
        }
        while (!string.IsNullOrWhiteSpace(continuationToken));

        return new LiveAudioSummary(
            surahNumbers.Count,
            totalSizeBytes,
            Enumerable.Range(1, 114).All(surahNumbers.Contains));
    }

    private async Task<List<string>> ListExistingPhotoKeysAsync(
        string normalizedName,
        CancellationToken cancellationToken)
    {
        var prefix = R2ObjectKeyBuilder.BuildReciterPhotosPrefix(_options.PhotosPrefix, normalizedName);
        var response = await r2Client.ListObjectsAsync(new R2ListObjectsRequest
        {
            BucketName = _options.BucketName,
            Prefix = prefix,
            MaxKeys = 1000
        }, cancellationToken);

        var photoPrefix = R2ObjectKeyBuilder.BuildListPrefix(_options.PhotosPrefix);
        return response.Objects
            .Where(remoteObject =>
            {
                var relativeKey = remoteObject.Key.StartsWith(photoPrefix, StringComparison.OrdinalIgnoreCase)
                    ? remoteObject.Key[photoPrefix.Length..]
                    : remoteObject.Key;
                return Path.GetFileNameWithoutExtension(relativeKey)
                    .Equals(normalizedName, StringComparison.OrdinalIgnoreCase);
            })
            .Select(remoteObject => remoteObject.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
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
        var backupPath = Path.Combine(backupDirectory, $"reciters-photo-{timestamp}.json");
        await File.WriteAllBytesAsync(backupPath, originalBytes, cancellationToken);
        return backupPath;
    }

    private static JsonObject ParseMetadata(byte[] originalBytes)
    {
        return JsonNode.Parse(originalBytes) as JsonObject
            ?? throw new InvalidDataException("R2 reciters metadata must contain a JSON object.");
    }

    private static JsonObject? FindReciter(JsonObject document, string normalizedName)
    {
        foreach (var node in GetReciters(document))
        {
            if (node is JsonObject reciter &&
                reciter["id"] is JsonValue idValue &&
                idValue.TryGetValue<string>(out var id) &&
                id.Equals(normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                return reciter;
            }
        }

        return null;
    }

    private static JsonArray GetReciters(JsonObject document)
    {
        return document["reciters"] as JsonArray
            ?? throw new InvalidDataException("R2 reciters metadata must contain a reciters array.");
    }

    private static string BuildPhotoKey(string photosPrefix, string normalizedName, string extension)
    {
        var normalizedPhotosPrefix = R2ObjectKeyBuilder.NormalizePrefix(photosPrefix);
        return string.IsNullOrWhiteSpace(normalizedPhotosPrefix)
            ? $"{normalizedName}.{extension}"
            : $"{normalizedPhotosPrefix}/{normalizedName}.{extension}";
    }

    private static bool TryParseCanonicalSurahNumber(string key, string prefix, out int surahNumber)
    {
        surahNumber = 0;
        if (!key.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var relativeKey = key[prefix.Length..];
        return relativeKey.Length == 7 &&
            relativeKey.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(relativeKey.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out surahNumber) &&
            surahNumber is >= 1 and <= 114 &&
            relativeKey[3] == '.';
    }

    private static ImageInfo? TryIdentifyImage(byte[] bytes)
    {
        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            return new ImageInfo("jpg", "image/jpeg");
        }

        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47 &&
            bytes[4] == 0x0D &&
            bytes[5] == 0x0A &&
            bytes[6] == 0x1A &&
            bytes[7] == 0x0A)
        {
            return new ImageInfo("png", "image/png");
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' &&
            bytes[10] == (byte)'B' &&
            bytes[11] == (byte)'P')
        {
            return new ImageInfo("webp", "image/webp");
        }

        if (bytes.Length >= 12 &&
            bytes[4] == (byte)'f' &&
            bytes[5] == (byte)'t' &&
            bytes[6] == (byte)'y' &&
            bytes[7] == (byte)'p' &&
            bytes[8] == (byte)'a' &&
            bytes[9] == (byte)'v' &&
            bytes[10] == (byte)'i' &&
            (bytes[11] == (byte)'f' || bytes[11] == (byte)'s'))
        {
            return new ImageInfo("avif", "image/avif");
        }

        return null;
    }

    private sealed record ImageInfo(string Extension, string ContentType);

    private sealed record LiveAudioSummary(int SurahCount, long TotalSizeBytes, bool IsComplete);
}

public sealed record R2ReciterPhotoUpdateResult(
    string NormalizedName,
    string PhotoKey,
    string PhotoUrl,
    string ContentType,
    int SizeBytes,
    bool CreatedMetadataEntry,
    string BackupPath,
    IReadOnlyList<string> DeletedPhotoKeys);
