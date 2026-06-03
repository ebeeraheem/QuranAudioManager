namespace QuranAudioManager.Domain;

public sealed class RecitationFile
{
    public long Id { get; set; }

    public long ReciterId { get; set; }

    public Reciter? Reciter { get; set; }

    public int SurahNumber { get; set; }

    public string SurahName { get; set; } = string.Empty;

    public string? DurationText { get; set; }

    public string SourceDownloadUrl { get; set; } = string.Empty;

    public string SourceExtension { get; set; } = string.Empty;

    public string? LocalPath { get; set; }

    public LocalFileStatus LocalStatus { get; set; } = LocalFileStatus.NotPlanned;

    public ValidationStatus ValidationStatus { get; set; } = ValidationStatus.Pending;

    public RemoteStatus RemoteStatus { get; set; } = RemoteStatus.Unknown;

    public DateTimeOffset? LastDownloadedAtUtc { get; set; }

    public DateTimeOffset? LastValidatedAtUtc { get; set; }

    public DateTimeOffset? LastUploadedAtUtc { get; set; }

    public string? ErrorMessage { get; set; }
}
