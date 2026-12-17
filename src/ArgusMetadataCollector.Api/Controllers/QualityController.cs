using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Quality;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Checagens de qualidade da detecção das docas.</summary>
[ApiController]
[Route("api/quality")]
[ApiExplorerSettings(GroupName = "quality")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Quality")]
public class QualityController : BaseApiController
{
    private readonly IDetectionQualityService _quality;
    private readonly ILogger<QualityController> _logger;

    public QualityController(IDetectionQualityService quality, ILogger<QualityController> logger)
    {
        _quality = quality ?? throw new ArgumentNullException(nameof(quality));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Analisa a qualidade da detecção das docas",
        Description = @"Regras fixas sobre os eventos gravados no banco local, sem internet. Não mudam permanências, cores nem alertas.
Por doca: quedas de detecção e a maior delas, tempo com mais de um veículo contado na vaga, permanências que recomeçaram logo depois da anterior
(possível corte), ocupações curtas descartadas e permanências interrompidas por falta de dados. `severity`: Ok, Warning ou Alert.
Padrão: últimas `DetectionQuality:DefaultHours` horas; até 31 dias. Limites em `DetectionQuality:*`.",
        OperationId = "AnalyzeDetectionQuality")]
    [ProducesResponseType(typeof(ApiResponse<DetectionQualityReport>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AnalyzeAsync([FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? dockCode,
        CancellationToken cancellationToken)
    {
        DateTime? fromUtc = null, toUtc = null;
        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!BrazilTime.TryParseToUtc(from, out var parsed))
                return BadRequest(Failure<object>($"'from' inválido: {from}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));
            fromUtc = parsed;
        }
        if (!string.IsNullOrWhiteSpace(to))
        {
            if (!BrazilTime.TryParseToUtc(to, out var parsed))
                return BadRequest(Failure<object>($"'to' inválido: {to}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));
            toUtc = parsed;
        }
        _logger.LogInformation("GET /api/quality | from={From} to={To} doca={Dock} | TraceId={TraceId}", fromUtc, toUtc, dockCode, CurrentTraceId);
        var report = await _quality.AnalyzeAsync(fromUtc, toUtc, dockCode, cancellationToken);
        var findings = report.Docks.Sum(d => d.Findings.Count(f => f.Severity != QualitySeverity.Ok));
        return Ok(Success(report, findings == 0 ? "Nenhuma inconsistência encontrada." : $"{findings} achado(s) em {report.Docks.Count} doca(s).", findings));
    }
}
