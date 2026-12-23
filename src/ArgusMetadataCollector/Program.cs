using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RMTecnologia.ArgusMetadataCollector.Api;
using RMTecnologia.ArgusMetadataCollector.Cli;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Notifications;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Logging;
using RMTecnologia.ArgusMetadataCollector.Security;
using Serilog;
using Serilog.Events;

var isCommand = CommandLine.IsCommand(args);

// Serviços Windows iniciam em System32; caminhos relativos (logs, banco) devem partir do executável.
Directory.SetCurrentDirectory(AppContext.BaseDirectory);

// Bootstrap Serilog antes do host para que erros de inicialização também sejam logados.
SerilogBootstrap.ConfigureInitialLogger(console: !isCommand);

try
{
    if (isCommand)
    {
        var cliBuilder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        ConfigureCommon(cliBuilder, isCommand: true);
        using var cliHost = cliBuilder.Build();
        await InitializeDatabaseAsync(cliHost.Services);
        return await CommandLine.RunAsync(args, cliHost.Services, CancellationToken.None);
    }

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    ConfigureCommon(builder, isCommand: false);
    builder.Services.AddCollectorApi(builder.Configuration);
    builder.Services.AddHostedService<CaptureSupervisor>();
    builder.Services.AddHostedService<RetentionWorker>();
    builder.Services.AddHostedService<DockAlertWorker>();
    builder.Services.AddHostedService<ReplicationWorker>();
    builder.Services.AddHostedService<LiveReplicationWorker>();
    builder.Services.AddHostedService<OverlayWorker>();
    builder.Services.AddHostedService<SignalWorker>();
    builder.Services.AddHostedService<RMTecnologia.ArgusMetadataCollector.Core.Recording.RecordingTriggerWorker>();
    builder.Services.AddHostedService<RMTecnologia.ArgusMetadataCollector.Core.Photos.StayPhotoWorker>();
    builder.Services.AddHostedService<RMTecnologia.ArgusMetadataCollector.Core.Photos.StayPhotoUploadWorker>();
    builder.Services.AddHostedService<RMTecnologia.ArgusMetadataCollector.Core.Plates.PlateCaptureWorker>();

    var app = builder.Build();
    await InitializeDatabaseAsync(app.Services);
    app.UseCollectorApi();

    Log.ForContext("Category", "Main").Information(
        "Iniciando ArgusMetadataCollector versão {Version}",
        typeof(Program).Assembly.GetName().Version);

    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.ForContext("Category", "Main").Fatal(ex, "ArgusMetadataCollector encerrou com erro fatal");
    if (isCommand)
        Console.Error.WriteLine($"Erro: {ex.Message}");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static void ConfigureCommon(IHostApplicationBuilder builder, bool isCommand)
{
    builder.Configuration
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false, reloadOnChange: true)
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, $"appsettings.{builder.Environment.EnvironmentName}.json"),
            optional: true, reloadOnChange: true)
        .AddEnvironmentVariables(prefix: "ArgusMetadataCollector_");

    builder.Services.AddWindowsService(options => options.ServiceName = "ArgusMetadataCollector");

    builder.Services.AddSerilog((sp, lc) =>
    {
        lc.ReadFrom.Configuration(builder.Configuration)
          .ReadFrom.Services(sp)
          .Enrich.FromLogContext();
        if (isCommand)
            lc.MinimumLevel.Is(LogEventLevel.Warning);
    });

    builder.Services.AddCollectorCore(builder.Configuration, AppContext.BaseDirectory);
    builder.Services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
}

static async Task InitializeDatabaseAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    await CollectorDatabase.InitializeAsync(scope.ServiceProvider.GetRequiredService<CollectorDbContext>());
}
