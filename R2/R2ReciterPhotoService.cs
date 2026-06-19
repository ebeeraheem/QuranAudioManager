using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ebee.Cloudflare.R2;
using Ebee.Cloudflare.R2.Objects.Models;
using Microsoft.Extensions.Options;
using QuranAudioManager.Storage;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public sealed class R2ReciterPhotoService(
    IR2Client r2Client,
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
        if (reciter is null)
        {
            return null;
        }

        var backupPath = await BackUpOriginalAsync(originalBytes, cancellationToken);
        var photoKey = $"{R2ObjectKeyBuilder.NormalizePrefix(_options.PhotosPrefix)}/{normalizedName}.{imageInfo.Extension}";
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
            "Updated R2 photo for reciter {NormalizedName}. Key: {PhotoKey}; stale photos deleted: {DeletedCount}.",
            normalizedName,
            photoKey,
            stalePhotoKeys.Count(key => !key.Equals(photoKey, StringComparison.OrdinalIgnoreCase)));

        return new R2ReciterPhotoUpdateResult(
            normalizedName,
            photoKey,
            photoUrl,
            imageInfo.ContentType,
            bytes.Length,
            backupPath,
            stalePhotoKeys.Where(key => !key.Equals(photoKey, StringComparison.OrdinalIgnoreCase)).ToList());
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
        if (document["reciters"] is not JsonArray reciters)
        {
            throw new InvalidDataException("R2 reciters metadata must contain a reciters array.");
        }

        foreach (var node in reciters)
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
}

public sealed record R2ReciterPhotoUpdateResult(
    string NormalizedName,
    string PhotoKey,
    string PhotoUrl,
    string ContentType,
    int SizeBytes,
    string BackupPath,
    IReadOnlyList<string> DeletedPhotoKeys);
