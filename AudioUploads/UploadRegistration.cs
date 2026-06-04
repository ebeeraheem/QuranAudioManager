namespace QuranAudioManager.AudioUploads;

public static class UploadRegistration
{
    public static IServiceCollection AddQuranAudioManagerUploads(this IServiceCollection services)
    {
        services.AddScoped<AudioUploadService>();
        return services;
    }
}
