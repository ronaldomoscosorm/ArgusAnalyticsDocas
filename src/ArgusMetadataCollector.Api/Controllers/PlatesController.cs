using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Plates;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Leituras de placa do AXIS License Plate Verifier e vínculos das câmeras com LPV às docas.</summary>
[ApiController]
[Route("api/plates")]
[ApiExplorerSettings(GroupName = "plates")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Plates")]
public class PlatesController : BaseApiController
{
    private const string Origin = @"As leituras vêm do stream de eventos ONVIF da câmera com o LPV: a sessão de coleta dessa câmera precisa receber o tópico do
aplicativo (sem filtro de tópico, ou com o tópico do LPV no filtro). Os nomes dos campos ficam em `Plates:*` no appsettings.json.";

    private readonly IPlateService _plates;
    private readonly ICameraService _cameras;
    private readonly TimeProvider _time;
    private readonly ILogger<PlatesController> _logger;

    public PlatesController(IPlateService plates, ICameraService cameras, TimeProvider time, ILogger<PlatesController> logger)
    {
        _plates = plates ?? throw new ArgumentNullException(nameof(plates));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    [HttpGet("reads")]
    [SwaggerOperation(Summary = "Lista as leituras de placa", Description = Origin + @"
Cada evento do LPV (nova leitura, correção, saída) é uma linha. `dockCode` vazio = leitura avulsa. Padrão: últimas 24 h; até 93 dias.",
        OperationId = "ListPlateReads")]
    [ProducesResponseType(typeof(ApiResponse<PlateReadPageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListReadsAsync([FromQuery] PlateReadRequest request, CancellationToken cancellationToken)
    {
        var to = Now;
        if (!string.IsNullOrWhiteSpace(request.To) && !BrazilTime.TryParseToUtc(request.To, out to))
            return BadRequest(Failure<object>($"'to' inválido: {request.To}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));
        var from = to.AddHours(-24);
        if (!string.IsNullOrWhiteSpace(request.From) && !BrazilTime.TryParseToUtc(request.From, out from))
            return BadRequest(Failure<object>($"'from' inválido: {request.From}. Use dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset."));

        var page = await _plates.ListReadsAsync(new PlateReadQuery(from, to, request.CameraId, request.DockCode, request.Plate, request.Linked,
            request.Limit), cancellationToken);
        var cameras = (await _cameras.ListAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        var dto = new PlateReadPageDto(page.Total, page.Reads.Select(r => PlateReadDto.From(r, cameras)).ToList());
        return Ok(Success(dto, $"{page.Total} leitura(s).", page.Total));
    }

    [HttpPost("backfill")]
    [SwaggerOperation(Summary = "Separa as placas dos eventos já gravados",
        Description = "Para eventos coletados antes desta versão ou antes de ajustar `Plates:*`. Leituras existentes não mudam. `from` opcional.",
        OperationId = "BackfillPlateReads")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    public async Task<IActionResult> BackfillAsync([FromBody] PlateBackfillRequest? request, CancellationToken cancellationToken)
    {
        DateTime? from = null;
        if (!string.IsNullOrWhiteSpace(request?.From))
        {
            if (!BrazilTime.TryParseToUtc(request.From, out var parsed))
                return BadRequest(Failure<object>($"'from' inválido: {request.From}."));
            from = parsed;
        }
        _logger.LogInformation("POST /api/plates/backfill | from={From} | TraceId={TraceId}", from, CurrentTraceId);
        var created = await _plates.BackfillAsync(from, cancellationToken);
        return Ok(Success<object>(new { created }, $"{created} leitura(s) nova(s)."));
    }

    [HttpGet("links")]
    [SwaggerOperation(Summary = "Lista os vínculos câmera LPV → doca", Description = "Inclui encerrados. `active` indica vigência agora.",
        OperationId = "ListPlateDockLinks")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PlateDockLinkDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListLinksAsync([FromQuery] int? cameraId, CancellationToken cancellationToken)
    {
        var now = Now;
        var links = (await _plates.ListLinksAsync(cameraId, cancellationToken)).Select(l => PlateDockLinkDto.From(l, now)).ToList();
        return Ok(Success<IReadOnlyList<PlateDockLinkDto>>(links, $"{links.Count} vínculo(s).", links.Count));
    }

    [HttpPost("links")]
    [SwaggerOperation(Summary = "Liga a câmera com LPV (e uma área dela) a uma doca",
        Description = @"As leituras dessa câmera e área passam a ter a doca e entram na permanência da doca. Área vazia = qualquer área; o vínculo da
área vence o de qualquer área. A doca precisa ter cenário vinculado. `startCapture`: inicia a coleta das câmeras da doca que estiverem sem coleta
quando a placa é lida (duração `Plates:TriggeredCaptureMinutes`, com as opções da última coleta da câmera). Início no passado refaz a doca das
leituras já gravadas.",
        OperationId = "CreatePlateDockLink")]
    [ProducesResponseType(typeof(ApiResponse<PlateDockLinkDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateLinkAsync([FromBody] CreatePlateDockLinkRequest request, CancellationToken cancellationToken)
    {
        if (!TryParse(request.ValidFrom, "validFrom", out var from, out var error) || !TryParse(request.ValidTo, "validTo", out var to, out error))
            return BadRequest(Failure<object>(error));
        _logger.LogInformation("POST /api/plates/links | câmera={CameraId} área={Area} doca={Dock} | TraceId={TraceId}",
            request.CameraId, request.Area, request.DockCode, CurrentTraceId);
        var link = await _plates.CreateLinkAsync(request.CameraId, request.Area, request.DockCode, request.StartCapture, from ?? Now, to, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, Success(PlateDockLinkDto.From(link, Now), $"Placas ligadas à doca {link.DockCode}."));
    }

    [HttpPut("links/{id:int}/start-capture")]
    [SwaggerOperation(Summary = "Liga ou desliga o início automático da coleta", OperationId = "SetPlateLinkStartCapture")]
    [ProducesResponseType(typeof(ApiResponse<PlateDockLinkDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetStartCaptureAsync(int id, [FromBody] SetPlateStartCaptureRequest request, CancellationToken cancellationToken)
    {
        var link = await _plates.SetStartCaptureAsync(id, request.StartCapture, cancellationToken);
        return Ok(Success(PlateDockLinkDto.From(link, Now), link.StartCapture ? "Início automático da coleta ligado." : "Início automático da coleta desligado."));
    }

    [HttpPost("links/{id:int}/end")]
    [SwaggerOperation(Summary = "Encerra um vínculo", Description = "Leituras anteriores ao fim continuam com a doca.", OperationId = "EndPlateDockLink")]
    [ProducesResponseType(typeof(ApiResponse<PlateDockLinkDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> EndLinkAsync(int id, [FromBody] EndPlateDockLinkRequest request, CancellationToken cancellationToken)
    {
        if (!TryParse(request.ValidTo, "validTo", out var to, out var error))
            return BadRequest(Failure<object>(error));
        var link = await _plates.EndLinkAsync(id, to ?? Now, cancellationToken);
        return Ok(Success(PlateDockLinkDto.From(link, Now), "Vínculo encerrado."));
    }

    [HttpDelete("links/{id:int}")]
    [SwaggerOperation(Summary = "Exclui um vínculo cadastrado por engano", Description = "As leituras dele voltam a ser avulsas.", OperationId = "DeletePlateDockLink")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteLinkAsync(int id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/plates/links/{LinkId} | TraceId={TraceId}", id, CurrentTraceId);
        await _plates.DeleteLinkAsync(id, cancellationToken);
        return Ok(Success<object>(new { id }, "Vínculo excluído."));
    }

    [HttpGet("/api/cameras/{cameraId:int}/plate-areas")]
    [SwaggerOperation(Summary = "Áreas do LPV já vistas nas leituras da câmera", OperationId = "ListPlateAreas")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<string>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAreasAsync(int cameraId, CancellationToken cancellationToken)
    {
        var areas = await _plates.ListAreasAsync(cameraId, cancellationToken);
        return Ok(Success(areas, $"{areas.Count} área(s).", areas.Count));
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
