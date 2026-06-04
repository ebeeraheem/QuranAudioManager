using QuranAudioManager.Configuration;

namespace QuranAudioManager.AudioDownloads;

public static class DownloadRegistration
{
    public static IServiceCollection AddQuranAudioManagerDownloads(this IServiceCollection services)
    {
        services.AddHttpClient<AudioDownloadService>((serviceProvider, client) =>
        {
            var options = serviceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<QuranicAudioOptions>>()
                .Value;

            client.Timeout = options.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        });

        return services;
    }
}
