namespace QuranAudioManager.Domain;

public sealed class Reciter
{
    public long Id { get; set; }

    public string SourceSiteId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string NormalizedName { get; set; } = string.Empty;

    public string SourcePageUrl { get; set; } = string.Empty;

    public CollectionKind CollectionKind { get; set; } = CollectionKind.Unknown;

    public int DiscoveredSurahCount { get; set; }

    public DateTimeOffset FirstSeenAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset LastSeenAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<RecitationFile> Files { get; } = [];
}
