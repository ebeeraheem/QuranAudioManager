namespace QuranAudioManager.Configuration;

public sealed class R2Options
{
    public const string SectionName = "R2";

    public string BucketName { get; init; } = string.Empty;

    public string AccountId { get; init; } = string.Empty;

    public string AccessKeyId { get; init; } = string.Empty;

    public string SecretAccessKey { get; init; } = string.Empty;

    public string Region { get; init; } = "auto";

    public string ServiceUrl { get; init; } = string.Empty;

    public string AudioPrefix { get; init; } = "audio";

    public string PhotosPrefix { get; init; } = "photos";

    public string RecitersMetadataKey { get; init; } = "reciters.json";

    public string LegacyContentPrefix { get; init; } = "quran";

    public int UploadConcurrency { get; init; } = 2;

    public bool HasCredentials =>
        !string.IsNullOrWhiteSpace(AccessKeyId) &&
        !string.IsNullOrWhiteSpace(SecretAccessKey);
}
