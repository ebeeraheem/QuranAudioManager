namespace QuranAudioManager.Domain;

public sealed class RemoteObject
{
    public long Id { get; set; }

    public string BucketName { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;

    public string KeyPrefix { get; set; } = string.Empty;

    public string? ParsedReciterName { get; set; }

    public int? ParsedSurahNumber { get; set; }

    public long SizeBytes { get; set; }

    public string? ETag { get; set; }

    public DateTimeOffset? LastModifiedAtUtc { get; set; }

    public DateTimeOffset InventorySeenAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public ParseStatus ParseStatus { get; set; } = ParseStatus.Unrecognized;
}
