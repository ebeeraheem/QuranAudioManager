using Ebee.Cloudflare.R2;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.R2;

public static class R2Registration
{
    public static IServiceCollection AddQuranAudioManagerR2(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = configuration
            .GetSection(ConfigR2Options.SectionName)
            .Get<ConfigR2Options>() ?? new ConfigR2Options();

        services.AddR2Client(r2 =>
        {
            r2.AccountId = options.AccountId;
            r2.AccessKeyId = options.AccessKeyId;
            r2.SecretAccessKey = options.SecretAccessKey;
            r2.EndpointUrl = options.ServiceUrl;
        });

        services.AddScoped<R2InventoryService>();
        services.AddScoped<R2RecitersMetadataService>();
        services.AddScoped<R2StructureService>();
        services.AddScoped<R2ReciterDeletionService>();
        services.AddScoped<R2LegacyPrefixMoveService>();

        return services;
    }
}
