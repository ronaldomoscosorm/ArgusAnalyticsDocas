using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Events;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Declarações de eventos informadas pela câmera e conferência de filtros de tópico.</summary>
[ApiController]
[Route("api/cameras/{cameraId:int}")]
[ApiExplorerSettings(GroupName = "cameras")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Event declarations")]
public class EventDeclarationsController : BaseApiController
{
    private readonly IEventDiscoveryService _discovery;
    private readonly ILogger<EventDeclarationsController> _logger;

    public EventDeclarationsController(IEventDiscoveryService discovery, ILogger<EventDeclarationsController> logger)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpPost("event-declarations/discover")]
    [SwaggerOperation(Summary = "Consulta as declarações de eventos na câmera",
        Description = @"GetEventInstances em `/vapix/services` (HTTPS com a validação TLS da câmera, Digest).
A resposta original é gravada quando muda. `outcome` diferencia `NetworkFailure`, `CertificateRejected`, `AuthenticationFailure`, `ApiNotSupported` e `InvalidResponse`; em falha, a última descoberta gravada continua valendo.",
        OperationId = "DiscoverEventDeclarations")]
    [ProducesResponseType(typeof(ApiResponse<EventDiscoveryResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DiscoverAsync([SwaggerParameter("Id da câmera.", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/cameras/{CameraId}/event-declarations/discover | TraceId={TraceId}", cameraId, CurrentTraceId);
        var result = await _discovery.DiscoverAsync(cameraId, cancellationToken);
        return Ok(Success(result, result.Message));
    }

    [HttpGet("event-declarations")]
    [SwaggerOperation(Summary = "Última descoberta gravada",
        Description = "Tópicos declarados, com expressão de filtro (`onvif:`/`axis:`), nome amigável, se é evento com estado e itens Source/Key/Data declarados. 404 quando a câmera nunca foi consultada.",
        OperationId = "GetEventDeclarations")]
    [ProducesResponseType(typeof(ApiResponse<EventDeclarationSet>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLatestAsync([SwaggerParameter("Id da câmera.", Required = true)] int cameraId, CancellationToken cancellationToken)
    {
        var set = await _discovery.GetLatestAsync(cameraId, cancellationToken);
        return set is null
            ? NotFound(Failure<object>("Nenhuma descoberta de eventos gravada para esta câmera."))
            : Ok(Success(set, $"{set.Declarations.Count} tópico(s) declarado(s).", set.Declarations.Count));
    }

    [HttpGet("event-declarations/{snapshotId:int}/raw")]
    [Produces("application/xml", "application/json")]
    [SwaggerOperation(Summary = "Resposta original de GetEventInstances", OperationId = "GetEventDeclarationsRaw")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRawAsync([SwaggerParameter("Id da câmera.", Required = true)] int cameraId,
        [SwaggerParameter("Id da descoberta.", Required = true)] int snapshotId, CancellationToken cancellationToken)
    {
        var snapshot = await _discovery.GetSnapshotAsync(snapshotId, cancellationToken);
        if (snapshot is null || snapshot.CameraId != cameraId)
            return NotFound(Failure<object>($"Descoberta {snapshotId} não encontrada para a câmera {cameraId}."));
        Response.Headers["X-Payload-Sha256"] = snapshot.Sha256;
        return File(snapshot.RawResponse, "application/xml", $"event-instances-camera{cameraId}-{snapshotId}.xml");
    }

    [HttpPost("event-topics/check")]
    [SwaggerOperation(Summary = "Confere filtros de tópico",
        Description = @"Para cada filtro: sintaxe (`tns1:`/`tnsaxis:` são convertidos para `onvif:`/`axis:`), forma que será enviada no `eventtopic` e tópicos declarados que ele seleciona na última descoberta.
`matchedTopics` vazio indica que a câmera não declara nada que o filtro selecione. `snapshotId` nulo: a câmera nunca foi consultada e nada pôde ser conferido.",
        OperationId = "CheckEventTopics")]
    [ProducesResponseType(typeof(ApiResponse<TopicFilterCheck>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CheckAsync([SwaggerParameter("Id da câmera.", Required = true)] int cameraId,
        [FromBody] CheckTopicsRequest request, CancellationToken cancellationToken)
    {
        var filters = (request.Filters ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToList();
        var check = await _discovery.CheckFiltersAsync(cameraId, filters, cancellationToken);
        var problems = check.Filters.Count(f => f.Error is not null || (check.SnapshotId is not null && f.MatchedTopics.Count == 0));
        var message = check.SnapshotId is null
            ? "Câmera sem descoberta de eventos: só a sintaxe foi conferida."
            : problems == 0 ? "Todos os filtros selecionam tópicos declarados." : $"{problems} filtro(s) com problema.";
        return Ok(Success(check, message));
    }
}
