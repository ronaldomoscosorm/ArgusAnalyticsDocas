using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Tira e organiza as fotos de conferência em segundo plano. Uma falha aqui não interfere na coleta.</summary>
public sealed class StayPhotoWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly StayPhotoSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<StayPhotoWorker> _logger;

    public StayPhotoWorker(IServiceScopeFactory scopes, IOptions<StayPhotoSettings> settings, TimeProvider time, ILogger<StayPhotoWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(2, _settings.UpdateIntervalSeconds));
        var failing = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IStayPhotoService>().RunOnceAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada nas fotos das docas; novas tentativas seguem sem repetir este registro");
                    failing = true;
                }
                await Task.Delay(failing ? TimeSpan.FromSeconds(Math.Max(30, interval.TotalSeconds)) : interval, _time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
