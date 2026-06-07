namespace QuranAudioManager.Domain;

public sealed class AppJob
{
    public long Id { get; set; }

    public string? HangfireJobId { get; set; }

    public JobType Type { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Queued;

    public string? RequestedReciterName { get; set; }

    public bool IncludePartialRecitations { get; set; }

    public int TotalCount { get; set; }

    public int SucceededCount { get; set; }

    public int SkippedCount { get; set; }

    public int FailedCount { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }

    public DateTimeOffset? CancellationRequestedAtUtc { get; set; }

    public string? ErrorMessage { get; set; }

    public ICollection<JobEvent> Events { get; } = [];
}
