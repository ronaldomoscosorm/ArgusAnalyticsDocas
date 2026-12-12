using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Vínculos cenário → doca cadastrados pelo usuário.</summary>
[ApiController]
[Route("api/dock-mappings")]
[ApiExplorerSettings(GroupName = "dock-mappings")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("DockMappings")]
public class DockMappingsController : BaseApiController
{
    private readonly IDockMappingService _docks;
    private readonly TimeProvider _time;
    private readonly ILogger<DockMappingsController> _logger;

    public DockMappingsController(IDockMappingService docks, TimeProvider time, ILogger<DockMappingsController> logger)
    {
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    [HttpGet]
    [SwaggerOperation(Summary = "Lista os vínculos", Description = "Inclui encerrados (histórico). `active` indica vigência agora.", OperationId = "ListDockMappings")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DockMappingDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync([FromQuery, SwaggerParameter("Filtra por câmera.")] int? cameraId, CancellationToken cancellationToken)
    {
        var now = Now;
        var items = (await _docks.ListAsync(cameraId, cancellationToken)).Select(m => DockMappingDto.From(m, now)).ToList();
        return Ok(Success<IReadOnlyList<DockMappingDto>>(items, $"{items.Count} vínculo(s).", items.Count));
    }

    [HttpPost]
    [SwaggerOperation(Summary = "Cria um vínculo cenário → doca",
        Description = @"Nada é vinculado automaticamente: cenário 1 não é doca 1. `ANY` (agregado) é recusado.
Vigência [início, fim). Vigências sobrepostas do mesmo cenário retornam 409; para trocar a doca, encerre o vínculo atual e crie outro.
Início no passado é permitido para interpretar eventos já coletados.",
        OperationId = "CreateDockMapping")]
    [ProducesResponseType(typeof(ApiResponse<DockMappingDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateAsync([FromBody] CreateDockMappingRequest request, CancellationToken cancellationToken)
    {
        if (!TryParse(request.ValidFrom, "validFrom", out var from, out var error) || !TryParse(request.ValidTo, "validTo", out var to, out error))
            return BadRequest(Failure<object>(error));

        _logger.LogInformation("POST /api/dock-mappings | câmera={CameraId} cenário={Scenario} doca={Dock} | TraceId={TraceId}",
            request.CameraId, request.ScenarioKey, request.DockCode, CurrentTraceId);
        var mapping = await _docks.CreateAsync(request.CameraId, request.ScenarioKey, request.DockCode, from ?? Now, to, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, Success(DockMappingDto.From(mapping, Now),
            $"Cenário {mapping.ScenarioKey} vinculado à doca {mapping.DockCode}."));
    }

    [HttpPost("{id:int}/end")]
    [SwaggerOperation(Summary = "Encerra um vínculo", Description = "Eventos anteriores ao fim continuam associados a esta doca.", OperationId = "EndDockMapping")]
    [ProducesResponseType(typeof(ApiResponse<DockMappingDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> EndAsync([SwaggerParameter("Id do vínculo.", Required = true)] int id,
        [FromBody] EndDockMappingRequest request, CancellationToken cancellationToken)
    {
        if (!TryParse(request.ValidTo, "validTo", out var to, out var error))
            return BadRequest(Failure<object>(error));
        _logger.LogInformation("POST /api/dock-mappings/{MappingId}/end | TraceId={TraceId}", id, CurrentTraceId);
        var mapping = await _docks.EndAsync(id, to ?? Now, cancellationToken);
        return Ok(Success(DockMappingDto.From(mapping, Now), "Vínculo encerrado."));
    }

    [HttpDelete("{id:int}")]
    [SwaggerOperation(Summary = "Exclui um vínculo cadastrado por engano",
        Description = "Para uma troca real de doca use o encerramento, que preserva o histórico. Eventos não são alterados.", OperationId = "DeleteDockMapping")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync([SwaggerParameter("Id do vínculo.", Required = true)] int id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/dock-mappings/{MappingId} | TraceId={TraceId}", id, CurrentTraceId);
        await _docks.DeleteAsync(id, cancellationToken);
        return Ok(Success<object>(new { id }, "Vínculo excluído."));
    }

    [HttpGet("/api/docks")]
    [SwaggerOperation(Summary = "Lista as docas",
        Description = "Docas que aparecem nos vínculos (qualquer vigência), com a situação ativa/desativada. Sem alteração, a doca é ativa.",
        OperationId = "ListDocks")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DockInfo>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListDocksAsync(CancellationToken cancellationToken)
    {
        var docks = await _docks.ListDocksAsync(cancellationToken);
        return Ok(Success(docks, $"{docks.Count} doca(s).", docks.Count));
    }

    [HttpPut("/api/docks/{dockCode}/enabled")]
    [SwaggerOperation(Summary = "Ativa ou desativa uma doca",
        Description = "Desativada, a doca não gera alertas e aparece como desativada nos painéis. Eventos e permanências continuam gravados.",
        OperationId = "SetDockEnabled")]
    [ProducesResponseType(typeof(ApiResponse<DockInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetDockEnabledAsync([SwaggerParameter("Código da doca (ex.: D01).", Required = true)] string dockCode,
        [FromBody] SetDockEnabledRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/docks/{Dock}/enabled | ativa={Enabled} | TraceId={TraceId}", dockCode, request.Enabled, CurrentTraceId);
        var dock = await _docks.SetDockEnabledAsync(dockCode, request.Enabled, cancellationToken);
        return Ok(Success(dock, dock.Enabled ? $"Doca {dock.DockCode} ativada." : $"Doca {dock.DockCode} desativada."));
    }

    [HttpGet("/api/cameras/{cameraId:int}/scenarios")]
    [SwaggerOperation(Summary = "Cenários conhecidos da câmera",
        Description = "Chaves vistas nos eventos e nomes declarados pela câmera, para ajudar o cadastro. Nenhuma doca é sugerida.",
        OperationId = "ListCameraScenarios")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<KnownScenario>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ScenariosAsync([SwaggerParameter("Id da câmera.", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        var scenarios = await _docks.ListScenariosAsync(cameraId, cancellationToken);
        return Ok(Success(scenarios, $"{scenarios.Count} cenário(s).", scenarios.Count));
    }

    private static bool TryParse(string? value, string name, out DateTime? utc, out string error)
    {
        utc = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!BrazilTime.TryParseToUtc(value, out var parsed))
        {
            error = $"'{name}' inválido: {value}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset.";
            return false;
        }
        utc = parsed;
        return true;
    }
}
