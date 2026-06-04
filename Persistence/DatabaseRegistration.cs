using Microsoft.EntityFrameworkCore;

namespace QuranAudioManager.Persistence;

public static class DatabaseRegistration
{
    public static IServiceCollection AddQuranAudioManagerDatabase(this IServiceCollection services)
    {
        services.AddDbContext<QuranAudioManagerDbContext>((serviceProvider, options) =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = configuration.GetConnectionString("QuranAudioManager");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException("Connection string 'QuranAudioManager' is not configured.");
            }

            options.UseSqlServer(connectionString);
        });

        return services;
    }
}
