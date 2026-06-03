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

        services.AddOptions<HangfireOptions>()
            .Bind(configuration.GetSection(HangfireOptions.SectionName))
            .Validate(ValidateHangfireOptions, "Hangfire configuration is invalid.")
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
            !string.IsNullOrWhiteSpace(options.AudioRoot) &&
            !string.IsNullOrWhiteSpace(options.DatabasePath);
    }

    private static bool ValidateR2Options(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.KeyPrefix) &&
            !options.KeyPrefix.Contains('\\', StringComparison.Ordinal);
    }

    private static bool ValidateHangfireOptions(HangfireOptions options)
    {
        return options.WorkerCount > 0 &&
            options.QueuePollInterval > TimeSpan.Zero;
    }
}
