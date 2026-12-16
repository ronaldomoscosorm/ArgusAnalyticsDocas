using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Envio leve da situação das docas ao Supabase, independente do ciclo completo da réplica.</summary>
public sealed class LiveReplicationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ReplicationSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<LiveReplicationWorker> _logger;

    public LiveReplicationWorker(IServiceScopeFactory scopes, IOptions<ReplicationSettings> settings, TimeProvider time, ILogger<LiveReplicationWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.LiveIntervalSeconds <= 0)
        {
            _logger.LogInformation("Envio leve das docas ao Supabase desligado (Replication:LiveIntervalSeconds = 0)");
            return;
        }
        var interval = TimeSpan.FromSeconds(Math.Max(1, _settings.LiveIntervalSeconds));
        _logger.LogInformation("Envio leve das docas ao Supabase a cada {Interval}", interval);
        var failing = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IReplicationService>().PublishLiveAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada no envio leve das docas; novas tentativas seguem sem repetir este registro");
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
