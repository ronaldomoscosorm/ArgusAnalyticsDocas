using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>
/// Serviço de fundo que recupera sessões após reinício e mantém um runner por sessão em andamento.
/// </summary>
/// <remarks>
/// Sessões são iniciadas/encerradas gravando no banco (pela linha de comando ou, futuramente, pela API);
/// o supervisor reconcilia periodicamente. Uma câmera tem no máximo uma sessão em andamento.
/// </remarks>
public sealed class CaptureSupervisor : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ICaptureRunnerFactory _runners;
    private readonly CaptureSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<CaptureSupervisor> _logger;
    private readonly Dictionary<int, (CaptureRunner Runner, Task Task)> _active = new();

    public CaptureSupervisor(IServiceScopeFactory scopes, ICaptureRunnerFactory runners, IOptions<CaptureSettings> settings,
        TimeProvider time, ILogger<CaptureSupervisor> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _runners = runners ?? throw new ArgumentNullException(nameof(runners));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var interrupted = await scope.ServiceProvider.GetRequiredService<ICaptureSessionService>().RecoverAfterRestartAsync(stoppingToken);
            _logger.LogInformation("Supervisor de coleta iniciado; {Interrupted} sessão(ões) marcada(s) como interrompida(s)", interrupted);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ReconcileAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Falha na reconciliação das sessões de coleta");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_settings.SupervisorPollMs), _time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            _logger.LogInformation("Aguardando {Count} sessão(ões) concluírem gravações pendentes", _active.Count);
            await Task.WhenAll(_active.Values.Select(a => a.Task.ContinueWith(_ => { }, TaskScheduler.Default)));
        }
    }

    private async Task ReconcileAsync(CancellationToken stoppingToken)
    {
        foreach (var (sessionId, entry) in _active.Where(a => a.Value.Task.IsCompleted).ToList())
        {
            _active.Remove(sessionId);
            if (entry.Task.Exception is { } ex)
                await MarkFailedAsync(sessionId, ex.GetBaseException(), stoppingToken);
        }

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var running = await db.CaptureSessions.AsNoTracking()
            .Where(x => x.State == CaptureSessionState.Running)
            .Select(x => new { x.Id, x.StopRequestedAtUtc })
            .ToListAsync(stoppingToken);

        foreach (var session in running)
        {
            if (!_active.TryGetValue(session.Id, out var entry))
            {
                var runner = _runners.Create(session.Id);
                entry = (runner, Task.Run(() => runner.RunAsync(stoppingToken), CancellationToken.None));
                _active[session.Id] = entry;
                _logger.LogInformation("Runner iniciado para sessão {SessionId}", session.Id);
            }

            if (session.StopRequestedAtUtc is not null)
                entry.Runner.RequestStop();
        }
    }

    private async Task MarkFailedAsync(int sessionId, Exception ex, CancellationToken cancellationToken)
    {
        _logger.LogError(ex, "Runner da sessão {SessionId} falhou de forma inesperada", sessionId);
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        await db.CaptureSessions.Where(x => x.Id == sessionId && x.State == CaptureSessionState.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.State, CaptureSessionState.Failed)
                .SetProperty(x => x.FinishedAtUtc, now)
                .SetProperty(x => x.Health, CaptureHealth.Failed)
                .SetProperty(x => x.StateReason, "Erro inesperado: " + ex.Message), cancellationToken);
    }
}

/// <summary>Cria runners de sessão.</summary>
public interface ICaptureRunnerFactory
{
    CaptureRunner Create(int sessionId);
}

/// <inheritdoc />
public sealed class CaptureRunnerFactory : ICaptureRunnerFactory
{
    private readonly IServiceProvider _services;

    public CaptureRunnerFactory(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <inheritdoc />
    public CaptureRunner Create(int sessionId) => ActivatorUtilities.CreateInstance<CaptureRunner>(_services, sessionId,
        _services.GetRequiredService<IOptions<CaptureSettings>>().Value,
        _services.GetRequiredService<IOptions<ParserSettings>>().Value);
}
