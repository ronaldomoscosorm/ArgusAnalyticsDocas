using Serilog;
using Serilog.Events;

namespace RMTecnologia.ArgusMetadataCollector.Logging;

/// <summary>
/// Configuração inicial do Serilog antes do host estar pronto.
/// Permite logar erros de bootstrap (configuração inválida, falha de DI) que
/// aconteceriam antes do <c>builder.Build()</c>.
/// </summary>
/// <remarks>
/// A configuração definitiva vem do <c>appsettings.json</c> e é aplicada quando
/// <c>builder.Services.AddSerilog((sp, lc) => lc.ReadFrom.Configuration(...))</c>
/// é chamado em Program.cs.
/// </remarks>
public static class SerilogBootstrap
{
    public static void ConfigureInitialLogger(bool console = true)
    {
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Category", "Main");

        if (console)
            configuration = configuration.WriteTo.Console(
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{Category}] {Message:lj}{NewLine}{Exception}");

        Log.Logger = configuration
            .WriteTo.Async(a => a.File(
                path: Path.Combine(AppContext.BaseDirectory, "logs", "bootstrap-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Level:u3}] [{Category}] {Message:lj}{NewLine}{Exception}"))
            .CreateBootstrapLogger();
    }
}
