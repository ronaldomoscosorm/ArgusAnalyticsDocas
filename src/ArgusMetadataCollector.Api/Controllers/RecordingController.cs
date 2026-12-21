using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Recording;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Sinal de gravação das docas: uma entrada virtual da câmera fica ligada enquanto há permanência.</summary>
[ApiController]
[Route("api/recording")]
[ApiExplorerSettings(GroupName = "recording")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Gravação")]
public class RecordingController : BaseApiController
{
    private readonly IRecordingTriggerService _recording;
    private readonly ILogger<RecordingController> _logger;

    public RecordingController(IRecordingTriggerService recording, ILogger<RecordingController> logger)
    {
        _recording = recording ?? throw new ArgumentNullException(nameof(recording));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Docas, sinal de gravação e situação",
        Description = @"Docas com vínculo vigente e as que têm sinal configurado. `state`: Disabled, Idle (doca livre, entrada desligada), Active (permanência em
andamento ou teste: entrada ligada) ou Failed (`lastError`). Enquanto a doca está ocupada, o coletor religa a entrada a cada `refreshIntervalSeconds`
com prazo de `holdSeconds`; se o coletor parar, a câmera desliga a entrada sozinha ao fim do prazo.",
        OperationId = "GetRecordingTriggers")]
    [ProducesResponseType(typeof(ApiResponse<RecordingOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _recording.GetAsync(cancellationToken), "Sinal de gravação das docas."));

    [HttpPut("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Configura o sinal de gravação de uma doca",
        Description = "`cameraId` é a câmera cuja entrada virtual é acionada e `port` a entrada (1 a 64). No gravador, crie uma regra que grave enquanto essa entrada virtual estiver ativa.",
        OperationId = "UpdateRecordingTrigger")]
    [ProducesResponseType(typeof(ApiResponse<RecordingOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateAsync([SwaggerParameter("Doca", Required = true)] string dockCode,
        [FromBody] UpdateRecordingTriggerRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/recording/docks/{Dock} | câmera={CameraId} entrada={Port} ligado={Enabled} | TraceId={TraceId}",
            dockCode, request.CameraId, request.Port, request.Enabled, CurrentTraceId);
        return Ok(Success(await _recording.UpdateAsync(dockCode, new RecordingTriggerOptions(request.CameraId, request.Port, request.Enabled), cancellationToken),
            request.Enabled ? "Sinal de gravação salvo." : "Sinal de gravação desligado."));
    }

    [HttpDelete("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Remove o sinal de gravação de uma doca",
        Description = "A entrada que o coletor tenha ligado é desligada antes; se a câmera não responder, ela desliga sozinha ao fim do prazo.",
        OperationId = "RemoveRecordingTrigger")]
    [ProducesResponseType(typeof(ApiResponse<RecordingOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/recording/docks/{Dock} | TraceId={TraceId}", dockCode, CurrentTraceId);
        return Ok(Success(await _recording.RemoveAsync(dockCode, cancellationToken), "Sinal de gravação removido."));
    }

    [HttpPost("docks/{dockCode}/test")]
    [SwaggerOperation(Summary = "Testa a entrada virtual",
        Description = "Liga a entrada por `testSeconds` segundos, para conferir se a regra do gravador dispara. Funciona com o sinal desligado. 502 quando a câmera não responde ou recusa.",
        OperationId = "TestRecordingTrigger")]
    [ProducesResponseType(typeof(ApiResponse<RecordingOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TestAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/recording/docks/{Dock}/test | TraceId={TraceId}", dockCode, CurrentTraceId);
        try
        {
            var overview = await _recording.TestAsync(dockCode, cancellationToken);
            return Ok(Success(overview, $"Entrada ligada por {overview.TestSeconds} s. Confira no gravador se a gravação começou."));
        }
        catch (RecordingTriggerException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }
}
