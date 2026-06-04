using Hangfire;
using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using QuranAudioManager.Storage;
using QuranAudioManager.Jobs;
using QuranAudioManager.Persistence;
using QuranAudioManager.R2;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, loggerConfiguration) => loggerConfiguration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());
    
    builder.Services.AddOpenApi();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
    builder.Services.AddQuranAudioManagerOptions(builder.Configuration);
    builder.Services.AddSingleton<ILocalStoragePaths, LocalStoragePaths>();
    builder.Services.AddQuranAudioManagerDatabase();
    builder.Services.AddQuranAudioManagerHangfire();
    builder.Services.AddQuranAudioManagerR2(builder.Configuration);

    var app = builder.Build();
    
    var localStoragePaths = app.Services.GetRequiredService<ILocalStoragePaths>();
    localStoragePaths.EnsureRuntimeDirectories();
    localStoragePaths.ValidateDatabase();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    var hangfireOptions = app.Services.GetRequiredService<IOptions<HangfireOptions>>().Value;
    if (app.Environment.IsDevelopment() && hangfireOptions.DashboardEnabled)
    {
        app.UseHangfireDashboard();
    }

    app.UseHttpsRedirection();

    app.MapGet("/api/health", (
        IHostEnvironment environment,
        IOptions<QuranicAudioOptions> quranicAudioOptions,
        IOptions<R2Options> r2Options,
        IOptions<HangfireOptions> endpointHangfireOptions) =>
    {
        var storage = localStoragePaths.GetRuntimePaths();
        var quranicAudio = quranicAudioOptions.Value;
        var r2 = r2Options.Value;
        var hangfire = endpointHangfireOptions.Value;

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
            Database = new
            {
                Provider = "SQLite",
                MigrationsAvailable = true,
                AppliesMigrationsAtStartup = false
            },
            Hangfire = new
            {
                Storage = "SQLite",
                UsesAppDatabase = true,
                hangfire.WorkerCount,
                hangfire.QueuePollInterval,
                DashboardEnabled = app.Environment.IsDevelopment() && hangfire.DashboardEnabled
            },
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

    app.MapJobEndpoints();
    app.MapR2InventoryEndpoints();

    app.Run();
}
catch (Exception exception)
{
    if (exception is HostAbortedException)
    {
        return;
    }

    Log.Fatal(exception, "QuranAudioManager terminated unexpectedly.");
}
finally
{
    Log.CloseAndFlush();
}
