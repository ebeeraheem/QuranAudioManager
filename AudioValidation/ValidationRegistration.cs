namespace QuranAudioManager.AudioValidation;

public static class ValidationRegistration
{
    public static IServiceCollection AddQuranAudioManagerValidation(this IServiceCollection services)
    {
        services.AddScoped<LocalAudioValidationService>();
        return services;
    }
}
