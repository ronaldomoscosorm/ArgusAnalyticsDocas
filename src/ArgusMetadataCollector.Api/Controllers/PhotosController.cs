using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Photos;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Fotos de conferência das permanências: entrada, saída e momentos suspeitos de troca de caminhão.</summary>
[ApiController]
[Route("api/photos")]
[ApiExplorerSettings(GroupName = "photos")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Fotos")]
public class PhotosController : BaseApiController
{
    private readonly IStayPhotoService _photos;
    private readonly ILogger<PhotosController> _logger;

    public PhotosController(IStayPhotoService photos, ILogger<PhotosController> logger)
    {
        _photos = photos ?? throw new ArgumentNullException(nameof(photos));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Docas, configuração das fotos e situação",
        Description = @"Docas com vínculo vigente e as que têm fotos configuradas. `state`: Disabled, Idle (doca livre), Capturing (permanência em andamento,
tirando uma foto a cada `captureIntervalSeconds`) ou Failed (`lastError`). `storedPhotos` e `storedBytes` somam todas as docas.",
        OperationId = "GetPhotoSettings")]
    [ProducesResponseType(typeof(ApiResponse<PhotoOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _photos.GetAsync(cancellationToken), "Fotos das docas."));

    [HttpPut("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Configura as fotos de uma doca", Description = "`cameraId` é a câmera que tira as fotos (normalmente a mesma da doca).",
        OperationId = "UpdateDockPhotos")]
    [ProducesResponseType(typeof(ApiResponse<PhotoOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateAsync([SwaggerParameter("Doca", Required = true)] string dockCode, [FromBody] UpdateDockPhotoRequest request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/photos/docks/{Dock} | câmera={CameraId} ligado={Enabled} | TraceId={TraceId}",
            dockCode, request.CameraId, request.Enabled, CurrentTraceId);
        var region = PhotoRegion.From(request.RegionX, request.RegionY, request.RegionWidth, request.RegionHeight);
        return Ok(Success(await _photos.UpdateAsync(dockCode, new DockPhotoOptions(request.CameraId, request.Enabled, region, request.AutoJoin, request.AutoJoinThreshold, request.LiveCheck, request.AiCheck, request.CloudUpload),
                cancellationToken),
            request.Enabled ? "Fotos da doca salvas." : "Fotos da doca desligadas."));
    }

    [HttpPut("ai/key")]
    [SwaggerOperation(Summary = "Grava a chave da API do Claude", Description = "Confere a chave com a Anthropic, sem custo, e a grava cifrada.",
        OperationId = "SetPhotoAiKey")]
    [ProducesResponseType(typeof(ApiResponse<PhotoOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetAiKeyAsync([FromBody] PhotoAiKeyRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/photos/ai/key | TraceId={TraceId}", CurrentTraceId);
        if (string.IsNullOrWhiteSpace(request.ApiKey))
            throw new ArgumentException("Informe a chave da API.");
        return Ok(Success(await _photos.SetAiKeyAsync(request.ApiKey, cancellationToken), "Chave conferida e gravada."));
    }

    [HttpDelete("ai/key")]
    [SwaggerOperation(Summary = "Apaga a chave da API do Claude", Description = "Também desliga a consulta em todas as docas.", OperationId = "RemovePhotoAiKey")]
    [ProducesResponseType(typeof(ApiResponse<PhotoOverview>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveAiKeyAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/photos/ai/key | TraceId={TraceId}", CurrentTraceId);
        return Ok(Success(await _photos.SetAiKeyAsync(null, cancellationToken), "Chave removida."));
    }

    [HttpDelete("docks/{dockCode}")]
    [SwaggerOperation(Summary = "Remove a configuração das fotos de uma doca", Description = "As fotos já guardadas ficam até o prazo de guarda.",
        OperationId = "RemoveDockPhotos")]
    [ProducesResponseType(typeof(ApiResponse<PhotoOverview>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/photos/docks/{Dock} | TraceId={TraceId}", dockCode, CurrentTraceId);
        return Ok(Success(await _photos.RemoveAsync(dockCode, cancellationToken), "Configuração das fotos removida."));
    }

    [HttpPost("docks/{dockCode}/test")]
    [SwaggerOperation(Summary = "Tira uma foto de teste", Description = "Devolve a foto JPEG, sem guardar. 502 quando a câmera não responde ou recusa.",
        OperationId = "TestDockPhoto")]
    [Produces("image/jpeg", "application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> TestAsync([SwaggerParameter("Doca", Required = true)] string dockCode, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/photos/docks/{Dock}/test | TraceId={TraceId}", dockCode, CurrentTraceId);
        try
        {
            return File(await _photos.TestAsync(dockCode, cancellationToken), "image/jpeg");
        }
        catch (StayPhotoException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Failure<object>(ex.Message));
        }
    }

    [HttpGet("stays")]
    [SwaggerOperation(Summary = "Permanências com fotos",
        Description = "Da mais recente para a mais antiga. `suspect` marca possível troca de caminhão; `reasons` diz quando e por quê, em horário de Brasília.",
        OperationId = "ListStayPhotos")]
    [ProducesResponseType(typeof(ApiResponse<StayPhotoPage>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync([FromQuery] StayPhotoFilterRequest query, CancellationToken cancellationToken)
    {
        // O parâmetro não pode se chamar "filter": com "filter=marked" na URL, o ASP.NET passa a procurar "filter.page", "filter.dock"... e fica tudo no
        // padrão (página 1, 20 itens, todas as permanências). Era por isso que "Próxima" e o filtro "Mostrar" não funcionavam na tela Fotos (30/12/2026).
        var page = await _photos.ListAsync(new StayPhotoQuery(query.Dock, query.From?.ToUniversalTime(), query.To?.ToUniversalTime(), query.SuspectOnly,
            query.Page, query.PageSize, query.Filter), cancellationToken);
        return Ok(Success(page, $"{page.Total} permanência(s) com fotos.", page.Total));
    }

    [HttpPost("stays/{setId:int}/decision")]
    [SwaggerOperation(Summary = "Decide uma permanência com fotos",
        Description = @"`Join` junta os tempos com a permanência anterior (mesmo caminhão), `AdjustStart` faz a permanência começar no horário em que o caminhão
já estava na doca, `KeepSeparate` e `KeepStart` registram que está certo como está e `Undo` desfaz. A decisão vai ao Supabase (argus.stay_decisions) e passa a
valer no painel, nos relatórios e nos indicadores; sem conexão, fica pendente (`decisionPending`) e é reenviada. Os dados do coletor não mudam.",
        OperationId = "DecideStayPhotoSet")]
    [ProducesResponseType(typeof(ApiResponse<StayPhotoSetView>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DecideAsync(int setId, [FromBody] StayDecisionRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/photos/stays/{SetId}/decision | ação={Action} | TraceId={TraceId}", setId, request.Action, CurrentTraceId);
        var view = await _photos.DecideAsync(setId, request.Action, cancellationToken);
        return Ok(Success(view, view.DecisionPending ? "Decisão guardada; será enviada ao Supabase quando houver conexão." : "Decisão aplicada."));
    }

    [HttpPost("stays/{setId:int}/swaps/{swapId:int}/decision")]
    [SwaggerOperation(Summary = "Decide uma possível troca de caminhão",
        Description = @"`Split` separa a permanência no vazio (dois caminhões), `Keep` registra que é o mesmo caminhão e `Undo` desfaz. Vai ao Supabase
(argus.stay_decisions, tipo split) e exige docs/separar-caminhoes.sql; sem isso, fica pendente. Os dados do coletor não mudam.",
        OperationId = "DecideStaySwap")]
    [ProducesResponseType(typeof(ApiResponse<StayPhotoSetView>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DecideSwapAsync(int setId, int swapId, [FromBody] StaySwapDecisionRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/photos/stays/{SetId}/swaps/{SwapId}/decision | ação={Action} | TraceId={TraceId}", setId, swapId, request.Action, CurrentTraceId);
        var view = await _photos.DecideSwapAsync(setId, swapId, request.Action, cancellationToken);
        return Ok(Success(view, view.Swaps.Any(w => w.Id == swapId && w.Pending)
            ? "Decisão guardada; será enviada ao Supabase depois." : "Decisão aplicada."));
    }

    [HttpGet("{photoId:long}")]
    [SwaggerOperation(Summary = "Arquivo JPEG de uma foto", OperationId = "GetStayPhoto")]
    [Produces("image/jpeg", "application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PhotoAsync(long photoId, CancellationToken cancellationToken)
    {
        var path = await _photos.PhotoFileAsync(photoId, cancellationToken);
        if (path is null)
            return NotFound(Failure<object>($"Foto {photoId} não encontrada (pode ter passado do prazo de guarda)."));
        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(path, "image/jpeg");
    }
}
