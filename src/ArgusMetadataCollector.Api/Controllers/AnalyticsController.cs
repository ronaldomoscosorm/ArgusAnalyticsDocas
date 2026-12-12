using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Indicadores por regra de analítico, de qualquer câmera.</summary>
[ApiController]
[Route("api/analytics")]
[ApiExplorerSettings(GroupName = "analytics")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Analytics")]
public class AnalyticsController : BaseApiController
{
    private readonly IAnalyticsReportService _analytics;
    private readonly TimeProvider _time;
    private readonly ILogger<AnalyticsController> _logger;

    public AnalyticsController(IAnalyticsReportService analytics, TimeProvider time, ILogger<AnalyticsController> logger)
    {
        _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Calcula os indicadores por regra", Description = @"Cada regra é medida pelo que publica:
`Counting` (cruzamentos, pela diferença do acumulado), `Occupancy` (pico e tempo com objeto), `State` (ativações e tempo ativo) ou `Event` (ocorrências).
`flow` soma as regras de contagem cujo nome tem a palavra IN/ENTRADA ou OUT/SAÍDA; só aparece quando há os dois sentidos.
Série por hora até 48 h de período e por dia (Brasília) acima disso. O período usa o horário de recebimento; até 31 dias.",
        OperationId = "GetAnalytics")]
    [ProducesResponseType(typeof(ApiResponse<AnalyticsReport>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetAsync([FromQuery] AnalyticsRequest request, CancellationToken cancellationToken)
    {
        var to = _time.GetUtcNow().UtcDateTime;
        if (!string.IsNullOrWhiteSpace(request.To) && !BrazilTime.TryParseToUtc(request.To, out to))
            return BadRequest(Failure<object>($"'to' inválido: {request.To}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));
        var from = to.AddHours(-24);
        if (!string.IsNullOrWhiteSpace(request.From) && !BrazilTime.TryParseToUtc(request.From, out from))
            return BadRequest(Failure<object>($"'from' inválido: {request.From}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));

        _logger.LogInformation("GET /api/analytics | {@Request} | TraceId={TraceId}", request, CurrentTraceId);
        var report = await _analytics.ComputeAsync(new AnalyticsQuery(request.CameraId, from, to, request.IncludeSystemEvents), cancellationToken);
        return Ok(Success(report, $"{report.Rules.Count} regra(s) com eventos no período.", report.Rules.Count));
    }
}
