using Hangfire;

namespace QuranAudioManager.Jobs;

public static class HangfireRegistration
{
    public static IServiceCollection AddQuranAudioManagerHangfire(this IServiceCollection services)
    {
        services.AddSingleton<BackgroundOperationThrottles>();

        services.AddHangfire((serviceProvider, configuration) =>
        {
            var appConfiguration = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = appConfiguration.GetConnectionString("QuranAudioManager");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException("Connection string 'QuranAudioManager' is not configured.");
            }

            configuration.UseSqlServerStorage(connectionString);
        });

        services.AddHangfireServer();

        return services;
    }
}
