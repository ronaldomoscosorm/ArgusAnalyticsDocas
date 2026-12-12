using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Envia periodicamente os dados pendentes ao Supabase; com mais eventos na fila, repete sem esperar o intervalo.</summary>
public sealed class ReplicationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ReplicationSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ReplicationWorker> _logger;

    public ReplicationWorker(IServiceScopeFactory scopes, IOptions<ReplicationSettings> settings, TimeProvider time, ILogger<ReplicationWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(10, _settings.IntervalSeconds));
        _logger.LogInformation("Réplica no Supabase verificando a cada {Interval}", interval);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var more = false;
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    var result = await scope.ServiceProvider.GetRequiredService<IReplicationService>().RunOnceAsync(stoppingToken);
                    more = result?.MoreEventsPending == true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Falha inesperada na réplica do Supabase");
                }
                await Task.Delay(more ? TimeSpan.FromSeconds(1) : interval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
