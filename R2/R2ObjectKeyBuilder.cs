namespace QuranAudioManager.R2;

public static class R2ObjectKeyBuilder
{
    public static string NormalizePrefix(string prefix)
    {
        return prefix.Trim().Trim('/');
    }

    public static string BuildListPrefix(string prefix)
    {
        var normalized = NormalizePrefix(prefix);
        return string.IsNullOrWhiteSpace(normalized) ? string.Empty : $"{normalized}/";
    }

    public static string BuildAudioObjectKey(string audioPrefix, string normalizedReciterName, int surahNumber)
    {
        var normalizedPrefix = NormalizePrefix(audioPrefix);
        var relativeKey = $"{normalizedReciterName}/{surahNumber:000}.mp3";
        return string.IsNullOrWhiteSpace(normalizedPrefix)
            ? relativeKey
            : $"{normalizedPrefix}/{relativeKey}";
    }

    public static string BuildReciterAudioPrefix(string audioPrefix, string normalizedReciterName)
    {
        var normalizedPrefix = NormalizePrefix(audioPrefix);
        return string.IsNullOrWhiteSpace(normalizedPrefix)
            ? $"{normalizedReciterName}/"
            : $"{normalizedPrefix}/{normalizedReciterName}/";
    }

    public static string BuildReciterPhotosPrefix(string photosPrefix, string normalizedReciterName)
    {
        var normalizedPrefix = NormalizePrefix(photosPrefix);
        return string.IsNullOrWhiteSpace(normalizedPrefix)
            ? normalizedReciterName
            : $"{normalizedPrefix}/{normalizedReciterName}";
    }
}
