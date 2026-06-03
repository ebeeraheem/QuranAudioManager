using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddQuranAudioManagerOptions(builder.Configuration);
builder.Services.AddSingleton<ILocalStoragePaths, LocalStoragePaths>();
builder.Services.AddHostedService<RuntimeStorageInitializer>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.MapGet("/api/health", (
    IHostEnvironment environment,
    ILocalStoragePaths localStoragePaths,
    IOptions<QuranicAudioOptions> quranicAudioOptions,
    IOptions<R2Options> r2Options) =>
{
    var storage = localStoragePaths.GetRuntimePaths();
    var quranicAudio = quranicAudioOptions.Value;
    var r2 = r2Options.Value;

    return Results.Ok(new
    {
        Service = "QuranAudioManager",
        Status = "Ready",
        Environment = environment.EnvironmentName,
        QuranicAudio = new
        {
            quranicAudio.BaseUrl,
            quranicAudio.CatalogPageConcurrency,
            quranicAudio.DownloadConcurrency,
            quranicAudio.RequestDelay,
            quranicAudio.RetryCount,
            quranicAudio.Timeout
        },
        Storage = storage,
        R2 = new
        {
            r2.KeyPrefix,
            BucketConfigured = !string.IsNullOrWhiteSpace(r2.BucketName),
            AccountConfigured = !string.IsNullOrWhiteSpace(r2.AccountId),
            ServiceUrlConfigured = !string.IsNullOrWhiteSpace(r2.ServiceUrl),
            CredentialsConfigured = r2.HasCredentials
        }
    });
})
.WithName("GetHealth");

app.Run();
