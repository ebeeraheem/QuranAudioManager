using System.Text.Json.Serialization;
using Hangfire;
using QuranAudioManager.AudioUploads;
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
    
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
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

    app.MapJobEndpoints();
    app.MapR2InventoryEndpoints();
    app.MapR2MetadataEndpoints();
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
