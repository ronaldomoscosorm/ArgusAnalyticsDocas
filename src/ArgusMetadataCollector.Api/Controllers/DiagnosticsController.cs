using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Saúde do serviço e situação do armazenamento.</summary>
[ApiController]
[Route("api/diagnostics")]
[ApiExplorerSettings(GroupName = "diagnostics")]
[AllowAnonymous]
[Tags("Diagnostics")]
public class DiagnosticsController : BaseApiController
{
    private readonly CollectorDbContext _db;
    private readonly ICaptureMonitor _monitor;
    private readonly IRetentionService _retention;
    private readonly TimeProvider _time;
    private readonly ILogger<DiagnosticsController> _logger;

    public DiagnosticsController(CollectorDbContext db, ICaptureMonitor monitor, IRetentionService retention, TimeProvider time,
        ILogger<DiagnosticsController> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _retention = retention ?? throw new ArgumentNullException(nameof(retention));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet("health")]
    [SwaggerOperation(Summary = "Saúde do serviço",
        Description = "`connectedSessions` conta sessões com conexão RTSP ativa; não indica recepção recente de eventos.",
        OperationId = "GetHealth")]
    [ProducesResponseType(typeof(ApiResponse<HealthDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<HealthDto>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetHealthAsync(CancellationToken cancellationToken)
    {
        var version = typeof(DiagnosticsController).Assembly.GetName().Version?.ToString() ?? "-";
        var live = _monitor.GetAll();
        bool databaseOk;
        var running = 0;
        var degraded = 0;
        try
        {
            running = await _db.CaptureSessions.CountAsync(x => x.State == CaptureSessionState.Running, cancellationToken);
            degraded = await _db.CaptureSessions.CountAsync(x => x.State == CaptureSessionState.Running && x.Health != CaptureHealth.Healthy, cancellationToken);
            databaseOk = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Banco indisponível no health check | TraceId={TraceId}", CurrentTraceId);
            databaseOk = false;
        }

        degraded = Math.Max(degraded, live.Count(x => x.Health != CaptureHealth.Healthy));
        var data = new HealthDto(version, _time.GetUtcNow().UtcDateTime, databaseOk, running, live.Count(x => x.Connected), degraded);
        return databaseOk
            ? Ok(Success(data, degraded > 0 ? "Serviço ativo com coleta degradada." : "Serviço ativo."))
            : StatusCode(StatusCodes.Status503ServiceUnavailable, Failure("Banco de dados indisponível.", data));
    }

    [HttpGet("storage")]
    [SwaggerOperation(Summary = "Armazenamento",
        Description = "Tamanho do banco e do WAL, espaço livre no volume, volume armazenado e a última limpeza por retenção. Exclusões não reduzem o arquivo imediatamente: o SQLite reutiliza o espaço liberado.",
        OperationId = "GetStorage")]
    [ProducesResponseType(typeof(ApiResponse<StorageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStorageAsync(CancellationToken cancellationToken) =>
        Ok(Success(StorageDto.From(await _retention.GetStorageStatusAsync(cancellationToken))));
}
