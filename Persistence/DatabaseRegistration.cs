using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuranAudioManager.Storage;

namespace QuranAudioManager.Persistence;

public static class DatabaseRegistration
{
    public static IServiceCollection AddQuranAudioManagerDatabase(this IServiceCollection services)
    {
        services.AddDbContext<QuranAudioManagerDbContext>((serviceProvider, options) =>
        {
            var paths = serviceProvider.GetRequiredService<ILocalStoragePaths>().GetRuntimePaths();
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabasePath
            }.ToString();

            options.UseSqlite(connectionString);
        });

        return services;
    }
}
