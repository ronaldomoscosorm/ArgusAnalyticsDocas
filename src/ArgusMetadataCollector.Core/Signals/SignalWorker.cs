using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <summary>Atualiza os sinalizadores das docas em segundo plano. Uma falha aqui não interfere na coleta.</summary>
public sealed class SignalWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly SignalSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<SignalWorker> _logger;

    public SignalWorker(IServiceScopeFactory scopes, IOptions<SignalSettings> settings, TimeProvider time, ILogger<SignalWorker> logger)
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
                    await scope.ServiceProvider.GetRequiredService<ISignalService>().RunOnceAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada na atualização dos sinalizadores; novas tentativas seguem sem repetir este registro");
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
