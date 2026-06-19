namespace QuranAudioManager.Domain;

public sealed class R2StructureScan
{
    public long Id { get; set; }

    public long? JobId { get; set; }

    public AppJob? Job { get; set; }

    public DateTimeOffset ScannedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public string BucketName { get; set; } = string.Empty;

    public int TotalObjectCount { get; set; }

    public int MetadataObjectCount { get; set; }

    public int AudioObjectCount { get; set; }

    public int PhotoObjectCount { get; set; }

    public int LegacyObjectCount { get; set; }

    public int OtherObjectCount { get; set; }

    public string ResultJson { get; set; } = string.Empty;
}
