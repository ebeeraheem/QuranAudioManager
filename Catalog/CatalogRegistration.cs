using QuranAudioManager.Configuration;

namespace QuranAudioManager.Catalog;

public static class CatalogRegistration
{
    public static IServiceCollection AddQuranAudioManagerCatalog(this IServiceCollection services)
    {
        services.AddHttpClient<QuranicAudioCatalogService>((serviceProvider, client) =>
        {
            var options = serviceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<QuranicAudioOptions>>()
                .Value;

            client.BaseAddress = options.BaseUrl;
            client.Timeout = options.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        });

        return services;
    }
}
