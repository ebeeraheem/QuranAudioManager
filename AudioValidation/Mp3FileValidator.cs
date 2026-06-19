using QuranAudioManager.Domain;

namespace QuranAudioManager.AudioValidation;

public static class Mp3FileValidator
{
    public static async Task<Mp3ValidationResult> ValidateAsync(
        string localPath,
        CancellationToken cancellationToken)
    {
        var resolvedPath = Path.GetFullPath(localPath);
        var extension = Path.GetExtension(resolvedPath);

        if (!extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return Mp3ValidationResult.Issue(
                resolvedPath,
                ValidationStatus.NonMp3Extension,
                $"Expected an .mp3 file but found '{extension}'.");
        }

        var fileInfo = new FileInfo(resolvedPath);
        if (!fileInfo.Exists)
        {
            return Mp3ValidationResult.Issue(
                resolvedPath,
                ValidationStatus.MissingLocalFile,
                "Local file was not found.");
        }

        if (fileInfo.Length == 0)
        {
            return Mp3ValidationResult.Issue(
                resolvedPath,
                ValidationStatus.EmptyFile,
                "Local file is empty.");
        }

        try
        {
            await using var stream = new FileStream(
                resolvedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16,
                useAsync: true);

            var header = new byte[Math.Min(16, fileInfo.Length)];
            var bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
            if (!HasMp3Header(header.AsSpan(0, bytesRead)))
            {
                return Mp3ValidationResult.Issue(
                    resolvedPath,
                    ValidationStatus.InvalidMp3Header,
                    "Local file does not start with an ID3 tag or MP3 frame header.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Mp3ValidationResult.Issue(
                resolvedPath,
                ValidationStatus.UnreadableFile,
                exception.Message);
        }

        return Mp3ValidationResult.Valid(resolvedPath);
    }

    private static bool HasMp3Header(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 &&
            header[0] == (byte)'I' &&
            header[1] == (byte)'D' &&
            header[2] == (byte)'3')
        {
            return true;
        }

        return header.Length >= 2 &&
            header[0] == 0xFF &&
            (header[1] & 0xE0) == 0xE0;
    }
}

public sealed record Mp3ValidationResult(
    string LocalPath,
    ValidationStatus Status,
    string? ErrorMessage)
{
    public static Mp3ValidationResult Valid(string localPath) =>
        new(localPath, ValidationStatus.ValidMp3, null);

    public static Mp3ValidationResult Issue(
        string localPath,
        ValidationStatus status,
        string errorMessage) =>
        new(localPath, status, errorMessage);
}
