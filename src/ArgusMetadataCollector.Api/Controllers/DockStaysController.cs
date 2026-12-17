using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Plates;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Permanência de veículos por doca, calculada pelo coletor.</summary>
[ApiController]
[Route("api/dock-stays")]
[ApiExplorerSettings(GroupName = "dock-stays")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("DockStays")]
public class DockStaysController : BaseApiController
{
    private const string Rules = @"A doca está ocupada quando qualquer cenário vinculado a ela conta ao menos um objeto (item `total`).
Quedas a zero de até `gapToleranceSeconds` não encerram a permanência; ocupações menores que `minimumDurationSeconds` são descartadas.
A faixa (Amarelo, Laranja, Vermelho, Roxo) vem da duração calculada, não dos alertas da câmera.
`end`: Closed (esvaziou), Open (ocupada no último dado) ou Interrupted (dados pararam de chegar). `startUncertain`: começou na primeira leitura disponível.
Sem vínculo cenário → doca, a doca não aparece. O período usa o horário de recebimento; até 31 dias.
`plate`: placa do AXIS License Plate Verifier lida na doca (vínculo câmera LPV → doca), pela regra de `Plates:StayMatchWindowSeconds`;
`distinctPlates` > 1 indica mais de uma placa lida na doca durante a permanência.";

    private readonly IDockStayService _stays;
    private readonly IPlateService _plates;
    private readonly TimeProvider _time;
    private readonly ILogger<DockStaysController> _logger;

    public DockStaysController(IDockStayService stays, IPlateService plates, TimeProvider time, ILogger<DockStaysController> logger)
    {
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _plates = plates ?? throw new ArgumentNullException(nameof(plates));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Calcula as permanências por doca", Description = Rules, OperationId = "ListDockStays")]
    [ProducesResponseType(typeof(ApiResponse<DockStayReportDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListAsync([FromQuery] DockStayRequest request, CancellationToken cancellationToken)
    {
        if (!TryBuild(request, out var query, out var error))
            return BadRequest(Failure<object>(error));
        _logger.LogInformation("GET /api/dock-stays | {@Request} | TraceId={TraceId}", request, CurrentTraceId);
        var report = await _stays.ComputeAsync(query, cancellationToken);
        var plates = await _plates.MatchStaysAsync(report.Stays, cancellationToken);
        var dto = new DockStayReportDto(report.FromUtc, report.ToUtc, report.Parameters, report.Docks,
            report.Stays.Select(s => DockStayWithPlate.From(s, plates)).ToList());
        return Ok(Success(dto, $"{report.Stays.Count} permanência(s) em {report.Docks.Count} doca(s).", report.Stays.Count));
    }

    [HttpGet("export/csv")]
    [Produces("text/csv", "application/json")]
    [SwaggerOperation(Summary = "Exporta as permanências em CSV", Description = Rules + "\n\nUTF-8 com BOM, separador `;`, com os parâmetros usados em cada linha.",
        OperationId = "ExportDockStays")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportAsync([FromQuery] DockStayRequest request, CancellationToken cancellationToken)
    {
        if (!TryBuild(request, out var query, out var error))
            return BadRequest(Failure<object>(error));
        _logger.LogInformation("GET /api/dock-stays/export/csv | {@Request} | TraceId={TraceId}", request, CurrentTraceId);
        var report = await _stays.ComputeAsync(query, cancellationToken);

        var stamp = TimeZoneInfo.ConvertTimeFromUtc(Now, BrazilTime.SaoPaulo).ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"permanencias-{stamp}.csv\"";
        Response.Headers.CacheControl = "no-store";
        await _stays.WriteCsvAsync(report, Response.Body, cancellationToken);
        return new EmptyResult();
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private bool TryBuild(DockStayRequest request, out DockStayQuery query, out string error)
    {
        query = null!;
        error = string.Empty;
        var to = Now;
        if (!string.IsNullOrWhiteSpace(request.To) && !BrazilTime.TryParseToUtc(request.To, out to))
        {
            error = $"'to' inválido: {request.To}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset.";
            return false;
        }
        var from = to.AddHours(-24);
        if (!string.IsNullOrWhiteSpace(request.From) && !BrazilTime.TryParseToUtc(request.From, out from))
        {
            error = $"'from' inválido: {request.From}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset.";
            return false;
        }
        query = new DockStayQuery(request.CameraId, request.DockCode, from, to, request.GapToleranceSeconds, request.MinimumDurationSeconds);
        return true;
    }
}
