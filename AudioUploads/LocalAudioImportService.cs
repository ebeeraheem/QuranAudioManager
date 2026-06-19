using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.AudioValidation;
using QuranAudioManager.Catalog;
using QuranAudioManager.Domain;
using QuranAudioManager.Persistence;
using QuranAudioManager.Storage;

namespace QuranAudioManager.AudioUploads;

public sealed partial class LocalAudioImportService(
    QuranAudioManagerDbContext dbContext,
    ILocalStoragePaths storagePaths,
    ILogger<LocalAudioImportService> logger)
{
    private static readonly string[] SurahNames =
    [
        "Al-Fatihah", "Al-Baqarah", "Ali 'Imran", "An-Nisa", "Al-Ma'idah", "Al-An'am",
        "Al-A'raf", "Al-Anfal", "At-Tawbah", "Yunus", "Hud", "Yusuf", "Ar-Ra'd",
        "Ibrahim", "Al-Hijr", "An-Nahl", "Al-Isra", "Al-Kahf", "Maryam", "Taha",
        "Al-Anbiya", "Al-Hajj", "Al-Mu'minun", "An-Nur", "Al-Furqan", "Ash-Shu'ara",
        "An-Naml", "Al-Qasas", "Al-'Ankabut", "Ar-Rum", "Luqman", "As-Sajdah",
        "Al-Ahzab", "Saba", "Fatir", "Ya-Sin", "As-Saffat", "Sad", "Az-Zumar",
        "Ghafir", "Fussilat", "Ash-Shuraa", "Az-Zukhruf", "Ad-Dukhan", "Al-Jathiyah",
        "Al-Ahqaf", "Muhammad", "Al-Fath", "Al-Hujurat", "Qaf", "Adh-Dhariyat",
        "At-Tur", "An-Najm", "Al-Qamar", "Ar-Rahman", "Al-Waqi'ah", "Al-Hadid",
        "Al-Mujadilah", "Al-Hashr", "Al-Mumtahanah", "As-Saff", "Al-Jumu'ah",
        "Al-Munafiqun", "At-Taghabun", "At-Talaq", "At-Tahrim", "Al-Mulk",
        "Al-Qalam", "Al-Haqqah", "Al-Ma'arij", "Nuh", "Al-Jinn", "Al-Muzzammil",
        "Al-Muddaththir", "Al-Qiyamah", "Al-Insan", "Al-Mursalat", "An-Naba",
        "An-Nazi'at", "'Abasa", "At-Takwir", "Al-Infitar", "Al-Mutaffifin",
        "Al-Inshiqaq", "Al-Buruj", "At-Tariq", "Al-A'la", "Al-Ghashiyah",
        "Al-Fajr", "Al-Balad", "Ash-Shams", "Al-Layl", "Ad-Duhaa", "Ash-Sharh",
        "At-Tin", "Al-'Alaq", "Al-Qadr", "Al-Bayyinah", "Az-Zalzalah",
        "Al-'Adiyat", "Al-Qari'ah", "At-Takathur", "Al-'Asr", "Al-Humazah",
        "Al-Fil", "Quraysh", "Al-Ma'un", "Al-Kawthar", "Al-Kafirun", "An-Nasr",
        "Al-Masad", "Al-Ikhlas", "Al-Falaq", "An-Nas"
    ];

    private static readonly IReadOnlyDictionary<int, string[]> SurahNameVariants = BuildSurahNameVariants();

    public async Task<LocalAudioImportPlan> BuildPlanAsync(
        string normalizedName,
        LocalAudioImportRequest request,
        CancellationToken cancellationToken)
    {
        var requestedName = normalizedName.Trim();
        var displayName = request.DisplayName?.Trim() ?? string.Empty;
        var normalizedDisplayName = ReciterNameNormalizer.Normalize(displayName);
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(requestedName))
        {
            errors.Add("A normalized reciter name is required.");
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            errors.Add("A display name is required.");
        }
        else if (!normalizedDisplayName.Equals(requestedName, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Display name normalizes to '{normalizedDisplayName}', not '{requestedName}'.");
        }

        if (!TryResolveSourceDirectory(request.SourceDirectory, requestedName, out var sourceDirectory, out var sourceDirectoryError))
        {
            errors.Add(sourceDirectoryError);
        }

        if (errors.Count > 0)
        {
            return LocalAudioImportPlan.Invalid(
                requestedName,
                displayName,
                normalizedDisplayName,
                sourceDirectory,
                errors);
        }

        if (!Directory.Exists(sourceDirectory))
        {
            return LocalAudioImportPlan.Invalid(
                requestedName,
                displayName,
                normalizedDisplayName,
                sourceDirectory,
                [$"Source directory '{sourceDirectory}' does not exist."]);
        }

        var files = Directory.EnumerateFiles(sourceDirectory, "*.mp3", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFullPath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count != 114)
        {
            errors.Add($"Expected exactly 114 MP3 files but found {files.Count}.");
        }

        var mappings = files.Select(BuildFileMapping).ToList();
        var mappedSurahs = mappings
            .Where(mapping => mapping.SurahNumber is not null)
            .GroupBy(mapping => mapping.SurahNumber!.Value)
            .ToList();

        foreach (var duplicate in mappedSurahs.Where(grouping => grouping.Count() > 1))
        {
            errors.Add($"Multiple files map to surah {duplicate.Key:000}: {string.Join(", ", duplicate.Select(mapping => Path.GetFileName(mapping.SourcePath)))}.");
        }

        foreach (var mapping in mappings.Where(mapping => mapping.SurahNumber is null))
        {
            errors.Add($"Could not confidently map '{Path.GetFileName(mapping.SourcePath)}' to a surah number.");
        }

        var missingSurahs = Enumerable.Range(1, 114)
            .Except(mappedSurahs.Select(grouping => grouping.Key))
            .Order()
            .ToList();
        if (missingSurahs.Count > 0)
        {
            errors.Add($"Missing surah mappings: {string.Join(", ", missingSurahs.Select(surah => surah.ToString("000")))}.");
        }

        var plannedFiles = new List<LocalAudioImportFilePlan>();
        foreach (var mapping in mappings)
        {
            var surahNumber = mapping.SurahNumber;
            var targetPath = surahNumber is null
                ? null
                : storagePaths.GetAudioFilePath(requestedName, surahNumber.Value, "mp3");
            plannedFiles.Add(new LocalAudioImportFilePlan(
                mapping.SourcePath,
                targetPath,
                surahNumber,
                targetPath is not null && !mapping.SourcePath.Equals(targetPath, StringComparison.OrdinalIgnoreCase),
                mapping.MappingReason,
                mapping.MappingIssue));
        }

        if (errors.Count == 0)
        {
            foreach (var plannedFile in plannedFiles)
            {
                if (plannedFile.TargetPath is null)
                {
                    continue;
                }

                var targetExistsForDifferentSource = File.Exists(plannedFile.TargetPath) &&
                    !plannedFile.SourcePath.Equals(plannedFile.TargetPath, StringComparison.OrdinalIgnoreCase);
                if (targetExistsForDifferentSource)
                {
                    errors.Add($"Target file '{plannedFile.TargetPath}' already exists.");
                }
            }
        }

        return new LocalAudioImportPlan(
            requestedName,
            displayName,
            normalizedDisplayName,
            sourceDirectory,
            files.Count,
            errors.Count == 0,
            errors,
            plannedFiles);
    }

    public async Task<LocalAudioImportResult> ImportAsync(
        string normalizedName,
        LocalAudioImportRequest request,
        CancellationToken cancellationToken)
    {
        var plan = await BuildPlanAsync(normalizedName, request, cancellationToken);
        if (!plan.CanImport)
        {
            return new LocalAudioImportResult(plan, Imported: false, ValidFileCount: 0, InvalidFileCount: 0);
        }

        var canonicalFiles = await MoveFilesToCanonicalPathsAsync(plan, cancellationToken);
        var validationResults = new List<Mp3ValidationResult>(canonicalFiles.Count);
        foreach (var file in canonicalFiles)
        {
            validationResults.Add(await Mp3FileValidator.ValidateAsync(file.TargetPath, cancellationToken));
        }

        var now = DateTimeOffset.UtcNow;
        var reciter = await dbContext.Reciters
            .Include(reciter => reciter.Files)
            .FirstOrDefaultAsync(reciter => reciter.NormalizedName == plan.NormalizedName, cancellationToken);
        if (reciter is null)
        {
            reciter = new Reciter
            {
                SourceSiteId = BuildManualSourceSiteId(plan.NormalizedName),
                FirstSeenAtUtc = now
            };
            dbContext.Reciters.Add(reciter);
        }

        reciter.DisplayName = plan.DisplayName;
        reciter.NormalizedName = plan.NormalizedName;
        reciter.SourcePageUrl = $"manual://{plan.NormalizedName}";
        reciter.CollectionKind = CollectionKind.Complete;
        reciter.DiscoveredSurahCount = 114;
        reciter.LastSeenAtUtc = now;

        var validFileCount = 0;
        foreach (var canonicalFile in canonicalFiles)
        {
            var sourceDownloadUrl = $"manual://{plan.NormalizedName}/{canonicalFile.SurahNumber:000}.mp3";
            var recitationFile = reciter.Files.FirstOrDefault(file =>
                file.SurahNumber == canonicalFile.SurahNumber &&
                file.SourceDownloadUrl == sourceDownloadUrl);

            if (recitationFile is null)
            {
                recitationFile = new RecitationFile
                {
                    SurahNumber = canonicalFile.SurahNumber,
                    SourceDownloadUrl = sourceDownloadUrl
                };
                reciter.Files.Add(recitationFile);
            }

            var validation = validationResults.First(result =>
                result.LocalPath.Equals(canonicalFile.TargetPath, StringComparison.OrdinalIgnoreCase));
            if (validation.Status == ValidationStatus.ValidMp3)
            {
                validFileCount++;
            }

            recitationFile.SurahName = SurahNames[canonicalFile.SurahNumber - 1];
            recitationFile.SourceExtension = "mp3";
            recitationFile.LocalPath = validation.LocalPath;
            recitationFile.LocalStatus = LocalFileStatus.Downloaded;
            recitationFile.ValidationStatus = validation.Status;
            recitationFile.RemoteStatus = RemoteStatus.MissingFromR2;
            recitationFile.ErrorMessage = validation.ErrorMessage;
            recitationFile.LastValidatedAtUtc = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Imported local audio for reciter {NormalizedName}. Valid files: {ValidFileCount}; Invalid files: {InvalidFileCount}.",
            plan.NormalizedName,
            validFileCount,
            canonicalFiles.Count - validFileCount);

        return new LocalAudioImportResult(
            plan,
            Imported: true,
            validFileCount,
            canonicalFiles.Count - validFileCount);
    }

    private async Task<List<CanonicalFile>> MoveFilesToCanonicalPathsAsync(
        LocalAudioImportPlan plan,
        CancellationToken cancellationToken)
    {
        var files = plan.Files
            .Where(file => file.SurahNumber is not null && file.TargetPath is not null)
            .Select(file => new CanonicalFile(file.SourcePath, file.TargetPath!, file.SurahNumber!.Value))
            .ToList();

        var tempMoves = new List<(string TempPath, string TargetPath)>();
        foreach (var file in files.Where(file => !file.SourcePath.Equals(file.TargetPath, StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(file.TargetPath)!);
            var tempPath = Path.Combine(Path.GetDirectoryName(file.SourcePath)!, $"{Path.GetFileName(file.SourcePath)}.{Guid.NewGuid():N}.import");
            File.Move(file.SourcePath, tempPath);
            tempMoves.Add((tempPath, file.TargetPath));
        }

        foreach (var move in tempMoves)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(move.TempPath, move.TargetPath);
        }

        return files.Select(file => file with { SourcePath = file.TargetPath }).ToList();
    }

    private bool TryResolveSourceDirectory(
        string? rawSourceDirectory,
        string normalizedName,
        out string sourceDirectory,
        out string error)
    {
        var audioRoot = Path.GetFullPath(storagePaths.GetRuntimePaths().AudioRoot);
        sourceDirectory = string.IsNullOrWhiteSpace(rawSourceDirectory)
            ? Path.Combine(audioRoot, normalizedName)
            : Path.IsPathRooted(rawSourceDirectory)
                ? rawSourceDirectory
                : Path.Combine(audioRoot, rawSourceDirectory);
        sourceDirectory = Path.GetFullPath(sourceDirectory);
        error = string.Empty;

        if (!IsPathUnderRoot(sourceDirectory, audioRoot))
        {
            error = "Source directory must resolve under the configured audio root.";
            return false;
        }

        return true;
    }

    private static bool IsPathUnderRoot(string path, string root)
    {
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(normalizedRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static FileMapping BuildFileMapping(string path)
    {
        var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(path);
        var candidates = new Dictionary<int, string>();

        var canonicalMatch = CanonicalFileRegex().Match(Path.GetFileName(path));
        if (canonicalMatch.Success &&
            int.TryParse(canonicalMatch.Groups["surah"].Value, out var canonicalSurah) &&
            canonicalSurah is >= 1 and <= 114)
        {
            candidates[canonicalSurah] = "canonical filename";
        }

        foreach (Match match in NumberRegex().Matches(fileNameWithoutExtension))
        {
            if (int.TryParse(match.Groups["number"].Value, out var number) && number is >= 1 and <= 114)
            {
                candidates.TryAdd(number, "numeric marker");
            }
        }

        var normalizedFileName = ReciterNameNormalizer.Normalize(fileNameWithoutExtension);
        foreach (var (surahNumber, variants) in SurahNameVariants)
        {
            if (variants.Any(variant => normalizedFileName.Contains(variant, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.TryAdd(surahNumber, "surah name");
            }
        }

        return candidates.Count switch
        {
            1 => new FileMapping(path, candidates.Single().Key, candidates.Single().Value, null),
            0 => new FileMapping(path, null, null, "No surah number or reliable surah name was found."),
            _ => new FileMapping(path, null, null, $"Ambiguous surah candidates: {string.Join(", ", candidates.Keys.Order())}.")
        };
    }

    private static string BuildManualSourceSiteId(string normalizedName)
    {
        var candidate = $"manual-{normalizedName}";
        if (candidate.Length <= 64)
        {
            return candidate;
        }

        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalizedName))).ToLowerInvariant();
        return $"manual-{hash[..56]}";
    }

    private static IReadOnlyDictionary<int, string[]> BuildSurahNameVariants()
    {
        return SurahNames
            .Select((name, index) => new
            {
                SurahNumber = index + 1,
                Variants = new[]
                {
                    name,
                    name.Replace("'", string.Empty, StringComparison.Ordinal),
                    name.Replace("-", " ", StringComparison.Ordinal)
                }
                .Select(ReciterNameNormalizer.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            })
            .ToDictionary(row => row.SurahNumber, row => row.Variants);
    }

    [GeneratedRegex(@"^(?<surah>\d{3})\.mp3$", RegexOptions.IgnoreCase)]
    private static partial Regex CanonicalFileRegex();

    [GeneratedRegex(@"(?<!\d)(?<number>\d{1,3})(?!\d)")]
    private static partial Regex NumberRegex();

    private sealed record FileMapping(string SourcePath, int? SurahNumber, string? MappingReason, string? MappingIssue);

    private sealed record CanonicalFile(string SourcePath, string TargetPath, int SurahNumber);
}

public sealed record LocalAudioImportRequest(string? DisplayName, string? SourceDirectory);

public sealed record LocalAudioImportPlan(
    string NormalizedName,
    string DisplayName,
    string NormalizedDisplayName,
    string SourceDirectory,
    int Mp3FileCount,
    bool CanImport,
    IReadOnlyList<string> Errors,
    IReadOnlyList<LocalAudioImportFilePlan> Files)
{
    public static LocalAudioImportPlan Invalid(
        string normalizedName,
        string displayName,
        string normalizedDisplayName,
        string sourceDirectory,
        IReadOnlyList<string> errors) =>
        new(normalizedName, displayName, normalizedDisplayName, sourceDirectory, 0, false, errors, []);
}

public sealed record LocalAudioImportFilePlan(
    string SourcePath,
    string? TargetPath,
    int? SurahNumber,
    bool WillRename,
    string? MappingReason,
    string? MappingIssue);

public sealed record LocalAudioImportResult(
    LocalAudioImportPlan Plan,
    bool Imported,
    int ValidFileCount,
    int InvalidFileCount);
