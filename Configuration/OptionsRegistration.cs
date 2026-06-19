namespace QuranAudioManager.Configuration;

public static class OptionsRegistration
{
    public static IServiceCollection AddQuranAudioManagerOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<QuranicAudioOptions>()
            .Bind(configuration.GetSection(QuranicAudioOptions.SectionName))
            .Validate(ValidateQuranicAudioOptions, "QuranicAudio configuration is invalid.")
            .ValidateOnStart();

        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .Validate(ValidateStorageOptions, "Storage configuration is invalid.")
            .ValidateOnStart();

        services.AddOptions<R2Options>()
            .Bind(configuration.GetSection(R2Options.SectionName))
            .Validate(ValidateR2Options, "R2 configuration is invalid.")
            .ValidateOnStart();

        return services;
    }

    private static bool ValidateQuranicAudioOptions(QuranicAudioOptions options)
    {
        return options.BaseUrl.IsAbsoluteUri &&
            (options.BaseUrl.Scheme == Uri.UriSchemeHttp || options.BaseUrl.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(options.UserAgent) &&
            options.CatalogPageConcurrency > 0 &&
            options.DownloadConcurrency > 0 &&
            options.RequestDelay >= TimeSpan.Zero &&
            options.RetryCount >= 0 &&
            options.Timeout > TimeSpan.Zero;
    }

    private static bool ValidateStorageOptions(StorageOptions options)
    {
        return !string.IsNullOrWhiteSpace(options.DataRoot) &&
            !string.IsNullOrWhiteSpace(options.AudioRoot);
    }

    private static bool ValidateR2Options(R2Options options)
    {
        return IsSafeR2Path(options.AudioPrefix) &&
            IsSafeR2Path(options.PhotosPrefix) &&
            IsSafeR2Path(options.RecitersMetadataKey) &&
            IsSafeR2Path(options.LegacyContentPrefix) &&
            options.UploadConcurrency > 0;
    }

    private static bool IsSafeR2Path(string value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            !value.Contains('\\', StringComparison.Ordinal);
    }
}
