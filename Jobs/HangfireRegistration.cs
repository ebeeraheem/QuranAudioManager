using Hangfire;
using Hangfire.Storage.SQLite;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Storage;

namespace QuranAudioManager.Jobs;

public static class HangfireRegistration
{
    public static IServiceCollection AddQuranAudioManagerHangfire(this IServiceCollection services)
    {
        services.AddHangfire((serviceProvider, configuration) =>
        {
            var paths = serviceProvider.GetRequiredService<ILocalStoragePaths>().GetRuntimePaths();
            var options = serviceProvider.GetRequiredService<IOptions<HangfireOptions>>().Value;

            configuration
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings()
                .UseSQLiteStorage(paths.DatabasePath, new SQLiteStorageOptions
                {
                    Prefix = "hangfire",
                    QueuePollInterval = options.QueuePollInterval
                });
        });

        services.AddHangfireServer((serviceProvider, options) =>
        {
            var hangfireOptions = serviceProvider.GetRequiredService<IOptions<HangfireOptions>>().Value;
            options.WorkerCount = hangfireOptions.WorkerCount;
        });

        return services;
    }
}
