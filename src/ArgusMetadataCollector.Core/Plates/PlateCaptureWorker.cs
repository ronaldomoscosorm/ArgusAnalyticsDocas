using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Inicia a coleta das câmeras da doca quando uma placa é lida numa doca sem coleta. Uma falha aqui não interfere na coleta.</summary>
public sealed class PlateCaptureWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly PlateSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<PlateCaptureWorker> _logger;

    public PlateCaptureWorker(IServiceScopeFactory scopes, IOptions<PlateSettings> settings, TimeProvider time, ILogger<PlateCaptureWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
            return;
        var interval = TimeSpan.FromSeconds(Math.Max(1, _settings.TriggerIntervalSeconds));
        var failing = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IPlateService>().RunTriggersOnceAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada ao verificar leituras de placa; novas tentativas seguem sem repetir este registro");
                    failing = true;
                }
                await Task.Delay(failing ? TimeSpan.FromSeconds(Math.Max(10, interval.TotalSeconds)) : interval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
