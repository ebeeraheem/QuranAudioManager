namespace QuranAudioManager.Domain;

public sealed class JobEvent
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public AppJob? Job { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public JobEventSeverity Severity { get; set; } = JobEventSeverity.Information;

    public string Message { get; set; } = string.Empty;

    public string? RelatedReciterName { get; set; }

    public int? RelatedSurahNumber { get; set; }

    public long? RelatedFileId { get; set; }
}
