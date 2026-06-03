using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;

namespace QuranAudioManager.Storage;

public sealed class LocalStoragePaths(
    IHostEnvironment environment,
    IOptions<StorageOptions> options) : ILocalStoragePaths
{
    private readonly StorageOptions _options = options.Value;

    public RuntimeStoragePaths GetRuntimePaths()
    {
        var dataRoot = ResolvePath(_options.DataRoot);
        var audioRoot = ResolvePath(_options.AudioRoot);
        var databasePath = ResolvePath(_options.DatabasePath);

        return new RuntimeStoragePaths(dataRoot, audioRoot, databasePath);
    }

    public string GetAudioFilePath(string normalizedReciterName, int surahNumber, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedReciterName);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        if (IsUnsafePathSegment(normalizedReciterName))
        {
            throw new ArgumentException("Reciter name must be a single safe path segment.", nameof(normalizedReciterName));
        }

        if (surahNumber is < 1 or > 114)
        {
            throw new ArgumentOutOfRangeException(nameof(surahNumber), surahNumber, "Surah number must be between 1 and 114.");
        }

        var normalizedExtension = extension.Trim().TrimStart('.').ToLowerInvariant();
        if (IsUnsafePathSegment(normalizedExtension))
        {
            throw new ArgumentException("Extension must be a single safe path segment.", nameof(extension));
        }

        var fileName = $"{surahNumber:000}.{normalizedExtension}";
        return Path.Combine(GetRuntimePaths().AudioRoot, normalizedReciterName, fileName);
    }
    
    public void ValidateRuntimeFilesAndDirectories()
    {
        var paths = GetRuntimePaths();

        ValidateDirectory(paths.DataRoot, nameof(paths.DataRoot));
        ValidateDirectory(paths.AudioRoot, nameof(paths.AudioRoot));

        var databaseDirectory = Path.GetDirectoryName(paths.DatabasePath);
        if (!string.IsNullOrWhiteSpace(databaseDirectory) && !Directory.Exists(databaseDirectory))
        {
            throw new InvalidOperationException($"Database directory does not exist: {databaseDirectory}");
        }

        if (!File.Exists(paths.DatabasePath))
        {
            throw new InvalidOperationException($"Database file does not exist: {paths.DatabasePath}");
        }

        try
        {
            using var stream = File.Open(paths.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Database file is not readable and writable: {paths.DatabasePath}", exception);
        }
    }

    private static void ValidateDirectory(string path, string pathName)
    {
        if (!Directory.Exists(path))
        {
            throw new InvalidOperationException($"{pathName} does not exist: {path}");
        }
    }

    private string ResolvePath(string path)
    {
        return Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(environment.ContentRootPath, path));
    }

    private static bool IsUnsafePathSegment(string value)
    {
        return value is "." or ".." ||
            value.Contains('/', StringComparison.Ordinal) ||
            value.Contains('\\', StringComparison.Ordinal) ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
    }
}
