using System.Text.Json.Serialization;
using Hangfire;
using QuranAudioManager.AudioUploads;
using Microsoft.Extensions.Options;
using QuranAudioManager.AudioValidation;
using QuranAudioManager.Catalog;
using QuranAudioManager.Configuration;
using QuranAudioManager.AudioDownloads;
using QuranAudioManager.Storage;
using QuranAudioManager.Jobs;
using QuranAudioManager.Persistence;
using QuranAudioManager.R2;
using QuranAudioManager.Reports;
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
    
    // Configure JsonStringEnumConverter to serialize enum values as strings.
    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

    
    builder.Services.AddQuranAudioManagerOptions(builder.Configuration);
    builder.Services.AddSingleton<ILocalStoragePaths, LocalStoragePaths>();
    builder.Services.AddQuranAudioManagerDatabase();
    builder.Services.AddQuranAudioManagerHangfire();
    builder.Services.AddQuranAudioManagerR2(builder.Configuration);
    builder.Services.AddQuranAudioManagerCatalog();
    builder.Services.AddQuranAudioManagerDownloads();
    builder.Services.AddQuranAudioManagerValidation();
    builder.Services.AddQuranAudioManagerUploads();

    var app = builder.Build();
    
    var localStoragePaths = app.Services.GetRequiredService<ILocalStoragePaths>();
    localStoragePaths.EnsureRuntimeDirectories();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    if (app.Environment.IsDevelopment())
    {
        app.UseHangfireDashboard();
    }

    app.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
            diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
            diagnosticContext.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());
        };
    });

    app.UseHttpsRedirection();

    app.MapGet("/api/health", (
        IHostEnvironment environment,
        IOptions<QuranicAudioOptions> quranicAudioOptions,
        IOptions<R2Options> r2Options,
        ILogger<HealthEndpointLogCategory> logger) =>
    {
        var storage = localStoragePaths.GetRuntimePaths();
        var quranicAudio = quranicAudioOptions.Value;
        var r2 = r2Options.Value;
        var r2CredentialsConfigured = r2.HasCredentials;
        var r2BucketConfigured = !string.IsNullOrWhiteSpace(r2.BucketName);
        var r2AccountConfigured = !string.IsNullOrWhiteSpace(r2.AccountId);
        var r2ServiceUrlConfigured = !string.IsNullOrWhiteSpace(r2.ServiceUrl);

        logger.LogInformation(
            "Health check requested. Environment: {Environment}; R2BucketConfigured: {R2BucketConfigured}; R2AccountConfigured: {R2AccountConfigured}; R2CredentialsConfigured: {R2CredentialsConfigured}.",
            environment.EnvironmentName,
            r2BucketConfigured,
            r2AccountConfigured,
            r2CredentialsConfigured);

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
                Provider = "SQL Server",
                MigrationsAvailable = true,
                AppliesMigrationsAtStartup = false
            },
            Hangfire = new
            {
                Storage = "SQL Server",
                UsesAppDatabase = true,
                DashboardEnabled = app.Environment.IsDevelopment()
            },
            R2 = new
            {
                r2.KeyPrefix,
                BucketConfigured = r2BucketConfigured,
                AccountConfigured = r2AccountConfigured,
                ServiceUrlConfigured = r2ServiceUrlConfigured,
                CredentialsConfigured = r2CredentialsConfigured
            }
        });
    })
    .WithName("GetHealth");

    app.MapJobEndpoints();
    app.MapR2InventoryEndpoints();
    app.MapCatalogEndpoints();
    app.MapDownloadEndpoints();
    app.MapValidationEndpoints();
    app.MapUploadEndpoints();
    app.MapReportEndpoints();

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

internal sealed class HealthEndpointLogCategory;
