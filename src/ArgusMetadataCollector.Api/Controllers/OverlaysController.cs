using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Contagem de pessoas, situação das docas e textos livres escritos no vídeo das câmeras.</summary>
[ApiController]
[Route("api/overlays")]
[ApiExplorerSettings(GroupName = "overlays")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Overlays")]
public class OverlaysController : BaseApiController
{
    private readonly IOverlayService _overlays;
    private readonly ILogger<OverlaysController> _logger;

    public OverlaysController(IOverlayService overlays, ILogger<OverlaysController> logger)
    {
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Configuração, contagem do dia e situação por câmera", OperationId = "GetOverlays")]
    [ProducesResponseType(typeof(ApiResponse<OverlayOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _overlays.GetAsync(cancellationToken), "Overlay das câmeras."));

    [HttpPut]
    [SwaggerOperation(Summary = "Liga ou desliga o overlay",
        Description = "Desligar remove das câmeras só os textos criados pelo coletor. Mudar o horário recalcula a contagem com os eventos gravados.",
        OperationId = "UpdateOverlays")]
    [ProducesResponseType(typeof(ApiResponse<OverlayOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateAsync([FromBody] UpdateOverlayRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/overlays | ativo={Enabled} reinício={ResetTime} | TraceId={TraceId}", request.Enabled, request.ResetTime, CurrentTraceId);
        return Ok(Success(await _overlays.UpdateAsync(request.Enabled, request.ResetTime, cancellationToken),
            request.Enabled ? "Overlay ligado." : "Overlay desligado; os textos do coletor serão removidos das câmeras."));
    }

    [HttpPost("reset")]
    [SwaggerOperation(Summary = "Zera a contagem agora",
        Description = "Zera entradas e saídas de todas as câmeras no overlay. Os eventos gravados, os relatórios e os contadores das câmeras não mudam.",
        OperationId = "ResetOverlayCounting")]
    [ProducesResponseType(typeof(ApiResponse<OverlayOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/overlays/reset | TraceId={TraceId}", CurrentTraceId);
        return Ok(Success(await _overlays.ResetAsync(cancellationToken), "Contagem zerada."));
    }

    [HttpGet("cameras/{cameraId:int}/rules")]
    [SwaggerOperation(Summary = "Cenários da câmera para contagem",
        Description = "Cenários recebidos nos últimos 30 dias (passagem ou resumo por minuto) e os declarados na última consulta de eventos. `countable` é falso para outros tipos de cenário. O sentido sugerido vem do nome da regra e precisa ser confirmado.",
        OperationId = "ListOverlayRules")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CountingRuleOption>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListRulesAsync([SwaggerParameter("Câmera", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        var rules = await _overlays.ListRulesAsync(cameraId, cancellationToken);
        return Ok(Success(rules, $"{rules.Count} cenário(s).", rules.Count));
    }

    [HttpPut("cameras/{cameraId:int}")]
    [SwaggerOperation(Summary = "Define as regras contadas e o texto da câmera",
        Description = "O texto é livre. Campos: `{entradas}`, `{saidas}`, `{total}`, `{alarme:DOCA}` (livre, em uso, em atenção, atrasado, atrasado crítico, sem dados) e `{tempo:DOCA}`. As regras só são exigidas quando o texto exibe a contagem.",
        OperationId = "UpdateCameraOverlay")]
    [ProducesResponseType(typeof(ApiResponse<OverlayOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateCameraAsync([SwaggerParameter("Câmera", Required = true)] int cameraId,
        [FromBody] UpdateCameraOverlayRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/overlays/cameras/{CameraId} | ativo={Enabled} regras={Rules} | TraceId={TraceId}",
            cameraId, request.Enabled, request.Counters.Count, CurrentTraceId);
        var rules = request.Counters.Select(c => new CounterRule(c.Device, c.ScenarioKey, c.Direction)).ToList();
        return Ok(Success(await _overlays.UpdateCameraAsync(cameraId, request.ToOptions(request.Enabled), rules, cancellationToken), "Overlay da câmera salvo."));
    }

    [HttpPut("summary")]
    [SwaggerOperation(Summary = "Escolhe a câmera do resumo do site",
        Description = "O resumo soma todas as câmeras com regra contada. `cameraId` vazio remove o resumo.", OperationId = "UpdateSummaryOverlay")]
    [ProducesResponseType(typeof(ApiResponse<OverlayOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateSummaryAsync([FromBody] UpdateSummaryOverlayRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/overlays/summary | câmera={CameraId} | TraceId={TraceId}", request.CameraId, CurrentTraceId);
        return Ok(Success(await _overlays.UpdateSummaryAsync(request.CameraId, request.ToOptions(request.CameraId is not null), cancellationToken),
            request.CameraId is null ? "Resumo do site desligado." : "Resumo do site salvo."));
    }

    [HttpPost("cameras/{cameraId:int}/test")]
    [SwaggerOperation(Summary = "Testa o overlay da câmera",
        Description = "Consulta os textos da câmera e, se o overlay estiver ligado para ela, atualiza na hora. 502 quando a câmera recusa ou não responde.",
        OperationId = "TestOverlay")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TestAsync([SwaggerParameter("Câmera", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/overlays/cameras/{CameraId}/test | TraceId={TraceId}", cameraId, CurrentTraceId);
        try
        {
            var message = await _overlays.TestAsync(cameraId, cancellationToken);
            return Ok(Success(message, message));
        }
        catch (OverlayException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }
}
