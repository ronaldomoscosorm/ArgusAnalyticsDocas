using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Sinalizadores luminosos das docas (ex.: Axis D4200-VE): a cor acompanha a faixa da permanência.</summary>
[ApiController]
[Route("api/signals")]
[ApiExplorerSettings(GroupName = "signals")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Sinalizadores")]
public class SignalsController : BaseApiController
{
    private readonly ISignalService _signals;
    private readonly ILogger<SignalsController> _logger;

    public SignalsController(ISignalService signals, ILogger<SignalsController> logger)
    {
        _signals = signals ?? throw new ArgumentNullException(nameof(signals));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Docas, sinalizadores e situação",
        Description = "Docas com vínculo vigente e as que têm sinalizador. `desiredProfile` é o perfil que deve estar aceso agora; `appliedProfile`, o que o coletor acendeu.",
        OperationId = "GetSignals")]
    [ProducesResponseType(typeof(ApiResponse<SignalOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _signals.GetAsync(cancellationToken), "Sinalizadores das docas."));

    [HttpPut("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Configura o sinalizador de uma doca",
        Description = "Livre e sem dados usam `freeProfile` e `noDataProfile` (vazio = apagar). Cada faixa usa `levelProfiles[faixa]` ou, sem ele, \"<faixa> fixo\". Doca desativada apaga a luz.",
        OperationId = "UpdateDockSignal")]
    [ProducesResponseType(typeof(ApiResponse<SignalOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateAsync([SwaggerParameter("Doca", Required = true)] string dockCode,
        [FromBody] UpdateDockSignalRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/signals/docks/{Dock} | aparelho={CameraId} ligado={Enabled} | TraceId={TraceId}",
            dockCode, request.CameraId, request.Enabled, CurrentTraceId);
        return Ok(Success(await _signals.UpdateAsync(dockCode, request.ToOptions(), cancellationToken),
            request.Enabled ? "Sinalizador salvo." : "Sinalizador desligado; o coletor apaga a luz que acendeu."));
    }

    [HttpDelete("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Remove o sinalizador de uma doca",
        Description = "Só com o sinalizador desligado e já apagado pelo coletor (409 caso contrário), para não deixar a luz acesa.",
        OperationId = "RemoveDockSignal")]
    [ProducesResponseType(typeof(ApiResponse<SignalOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/signals/docks/{Dock} | TraceId={TraceId}", dockCode, CurrentTraceId);
        return Ok(Success(await _signals.RemoveAsync(dockCode, cancellationToken), "Sinalizador removido."));
    }

    [HttpGet("devices/{cameraId:int}/profiles")]
    [SwaggerOperation(Summary = "Perfis cadastrados no aparelho",
        Description = "Consulta o aparelho (API de sirene e luz). 502 quando ele recusa ou não responde.", OperationId = "ListSignalProfiles")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<string>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ListProfilesAsync([SwaggerParameter("Aparelho em Câmeras", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        try
        {
            var profiles = await _signals.ListProfilesAsync(cameraId, cancellationToken);
            return Ok(Success(profiles, $"{profiles.Count} perfil(is).", profiles.Count));
        }
        catch (SignalException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }

    [HttpPost("docks/{dockCode}/demo")]
    [SwaggerOperation(Summary = "Inicia o teste de cores",
        Description = "Acende em sequência cada perfil configurado (livre, faixas e sem dados), `Signals:DemoStepSeconds` cada, e volta à cor real. `demo` em GET mostra o perfil que deve estar aceso. Não altera faixas, permanências nem a réplica. 502 quando o aparelho recusa, não responde ou não tem algum perfil.",
        OperationId = "StartSignalDemo")]
    [ProducesResponseType(typeof(ApiResponse<SignalOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> StartDemoAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/signals/docks/{Dock}/demo | TraceId={TraceId}", dockCode, CurrentTraceId);
        try
        {
            return Ok(Success(await _signals.StartDemoAsync(dockCode, cancellationToken), "Teste de cores iniciado; confira cada cor no aparelho."));
        }
        catch (SignalException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }

    [HttpDelete("docks/{dockCode}/demo")]
    [SwaggerOperation(Summary = "Interrompe o teste de cores", Description = "A doca volta à cor real no próximo ciclo.", OperationId = "StopSignalDemo")]
    [ProducesResponseType(typeof(ApiResponse<SignalOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> StopDemoAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/signals/docks/{Dock}/demo | TraceId={TraceId}", dockCode, CurrentTraceId);
        return Ok(Success(await _signals.StopDemoAsync(dockCode, cancellationToken), "Teste de cores interrompido."));
    }

    [HttpPost("docks/{dockCode}/test")]
    [SwaggerOperation(Summary = "Testa o sinalizador da doca",
        Description = "Confere se todos os perfis configurados existem no aparelho e, ligado, acende a cor atual na hora. 502 quando o aparelho recusa, não responde ou não tem algum perfil.",
        OperationId = "TestDockSignal")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TestAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/signals/docks/{Dock}/test | TraceId={TraceId}", dockCode, CurrentTraceId);
        try
        {
            var message = await _signals.TestAsync(dockCode, cancellationToken);
            return Ok(Success(message, message));
        }
        catch (SignalException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }
}
