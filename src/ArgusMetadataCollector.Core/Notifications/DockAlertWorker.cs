using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Verifica as docas periodicamente e envia os alertas de troca de faixa, independente da interface.</summary>
public sealed class DockAlertWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly NotificationSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<DockAlertWorker> _logger;

    public DockAlertWorker(IServiceScopeFactory scopes, IOptions<NotificationSettings> settings, TimeProvider time, ILogger<DockAlertWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _settings.PollSeconds));
        _logger.LogInformation("Monitor de faixas das docas verificando a cada {Interval}", interval);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IDockAlertService>().ProcessAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Falha inesperada no monitor de faixas das docas");
                }
                await Task.Delay(interval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
