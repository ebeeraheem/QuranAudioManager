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

    public string KeyPrefix { get; init; } = "quran";

    public bool HasCredentials =>
        !string.IsNullOrWhiteSpace(AccessKeyId) &&
        !string.IsNullOrWhiteSpace(SecretAccessKey);
}
