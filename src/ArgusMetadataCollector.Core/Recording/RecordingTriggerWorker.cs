using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Recording;

/// <summary>Atualiza o sinal de gravação das docas em segundo plano. Uma falha aqui não interfere na coleta.</summary>
public sealed class RecordingTriggerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly RecordingTriggerSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordingTriggerWorker> _logger;

    public RecordingTriggerWorker(IServiceScopeFactory scopes, IOptions<RecordingTriggerSettings> settings, TimeProvider time, ILogger<RecordingTriggerWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _settings.UpdateIntervalSeconds));
        var failing = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IRecordingTriggerService>().RunOnceAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada no sinal de gravação; novas tentativas seguem sem repetir este registro");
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
