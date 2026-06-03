namespace QuranAudioManager.Configuration;

public sealed class QuranicAudioOptions
{
    public const string SectionName = "QuranicAudio";

    public Uri BaseUrl { get; init; } = new("https://quranicaudio.com");

    public string UserAgent { get; init; } = "QuranAudioManager/1.0 (personal synchronization tool)";

    public int CatalogPageConcurrency { get; init; } = 2;

    public int DownloadConcurrency { get; init; } = 2;

    public TimeSpan RequestDelay { get; init; } = TimeSpan.FromSeconds(1);

    public int RetryCount { get; init; } = 3;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
}
