using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Sessões de coleta: início, encerramento, acompanhamento e retenção.</summary>
/// <remarks>
/// As sessões são gravadas no banco; o supervisor do serviço inicia e encerra a captura em poucos segundos.
/// </remarks>
[ApiController]
[Route("api/sessions")]
[ApiExplorerSettings(GroupName = "sessions")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Sessions")]
public class SessionsController : BaseApiController
{
    private readonly ICaptureSessionService _sessions;
    private readonly ICaptureMonitor _monitor;
    private readonly IRetentionService _retention;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionsController> _logger;

    public SessionsController(ICaptureSessionService sessions, ICaptureMonitor monitor, IRetentionService retention,
        TimeProvider time, ILogger<SessionsController> logger)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _retention = retention ?? throw new ArgumentNullException(nameof(retention));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Lista as sessões", Description = "Mais recentes primeiro, com contadores e estado em tempo real das que estão em execução.", OperationId = "ListSessions")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SessionDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var data = (await _sessions.ListAsync(cancellationToken)).Select(s => SessionDto.From(s, _monitor.Get(s.Id), now)).ToList();
        return Ok(Success<IReadOnlyList<SessionDto>>(data, $"{data.Count} sessão(ões).", data.Count));
    }

    [HttpGet("{id:int}")]
    [SwaggerOperation(Summary = "Detalha uma sessão", OperationId = "GetSession")]
    [ProducesResponseType(typeof(ApiResponse<SessionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAsync([SwaggerParameter("Id da sessão.", Required = true)] int id, CancellationToken cancellationToken)
    {
        var session = await _sessions.GetAsync(id, cancellationToken);
        return session is null
            ? NotFound(Failure<object>($"Sessão {id} não encontrada."))
            : Ok(Success(SessionDto.From(session, _monitor.Get(id), _time.GetUtcNow().UtcDateTime)));
    }

    [HttpPost]
    [SwaggerOperation(Summary = "Inicia uma coleta",
        Description = @"O prazo começa na confirmação e não é estendido por reconexões.

- `durationMode = Duration`: informe `durationMinutes`.
- `durationMode = UntilTime`: informe `until` (`dd/MM/yyyy HH:mm` em America/Sao_Paulo, ou ISO 8601 com offset).
- `durationMode = Continuous`: até `POST /api/sessions/{id}/stop`.

Retenção obrigatória e explícita: `retentionDays` **ou** `noAutomaticDeletion = true`.
Sem `eventTopics` a câmera envia todos os eventos.",
        OperationId = "StartSession")]
    [ProducesResponseType(typeof(ApiResponse<SessionDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartAsync([FromBody] StartSessionRequest request, CancellationToken cancellationToken)
    {
        if (request.RetentionDays is null == !request.NoAutomaticDeletion)
            return BadRequest(Failure<object>("Escolha a retenção: informe 'retentionDays' ou 'noAutomaticDeletion = true' (somente um)."));

        TimeSpan? duration = null;
        DateTime? untilUtc = null;
        switch (request.DurationMode)
        {
            case CaptureDurationMode.Duration:
                if (request.DurationMinutes is null)
                    return BadRequest(Failure<object>("Informe 'durationMinutes' para coleta por duração."));
                duration = TimeSpan.FromMinutes(request.DurationMinutes.Value);
                break;
            case CaptureDurationMode.UntilTime:
                if (!BrazilTime.TryParseToUtc(request.Until, out var parsed))
                    return BadRequest(Failure<object>("Informe 'until' como dd/MM/yyyy HH:mm (horário de Brasília) ou ISO 8601 com offset."));
                untilUtc = parsed;
                break;
            case CaptureDurationMode.Continuous:
                break;
            default:
                return BadRequest(Failure<object>("'durationMode' deve ser Duration, UntilTime ou Continuous."));
        }

        var topics = (request.EventTopics ?? Array.Empty<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();

        _logger.LogInformation("POST /api/sessions | câmera={CameraId} modo={Mode} retenção={Retention} tópicos={Topics} | TraceId={TraceId}",
            request.CameraId, request.DurationMode, request.RetentionDays?.ToString() ?? "sem exclusão", topics.Count == 0 ? "todos" : string.Join(" | ", topics), CurrentTraceId);

        var session = await _sessions.StartAsync(new StartCaptureRequest
        {
            CameraId = request.CameraId,
            Profile = string.IsNullOrWhiteSpace(request.Profile) ? "Operacional" : request.Profile.Trim(),
            DurationMode = request.DurationMode,
            Duration = duration,
            UntilUtc = untilUtc,
            RetentionDays = request.RetentionDays,
            Options = new CaptureOptions
            {
                IncludeAnalyticsPolygon = request.IncludeAnalyticsPolygon,
                EventTopicFilters = topics,
                IncludeXInternalData = request.IncludeXInternalData
            }
        }, cancellationToken);

        var created = await _sessions.GetAsync(session.Id, cancellationToken);
        return StatusCode(StatusCodes.Status201Created,
            Success(SessionDto.From(created!, null, _time.GetUtcNow().UtcDateTime), "Coleta registrada; o serviço inicia a captura em poucos segundos."));
    }

    [HttpPost("{id:int}/stop")]
    [SwaggerOperation(Summary = "Encerra uma coleta", Description = "Os dados coletados são mantidos.", OperationId = "StopSession")]
    [ProducesResponseType(typeof(ApiResponse<SessionDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StopAsync([SwaggerParameter("Id da sessão.", Required = true)] int id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/sessions/{SessionId}/stop | TraceId={TraceId}", id, CurrentTraceId);
        await _sessions.RequestStopAsync(id, cancellationToken);
        var session = await _sessions.GetAsync(id, cancellationToken);
        return StatusCode(StatusCodes.Status202Accepted,
            Success(SessionDto.From(session!, _monitor.Get(id), _time.GetUtcNow().UtcDateTime), "Encerramento solicitado."));
    }

    [HttpGet("{id:int}/segments")]
    [SwaggerOperation(Summary = "Segmentos de conexão da sessão", OperationId = "ListSessionSegments")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SegmentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListSegmentsAsync([SwaggerParameter("Id da sessão.", Required = true)] int id, CancellationToken cancellationToken)
    {
        if (await _sessions.GetAsync(id, cancellationToken) is null)
            return NotFound(Failure<object>($"Sessão {id} não encontrada."));
        var data = (await _sessions.ListSegmentsAsync(id, cancellationToken)).Select(SegmentDto.From).ToList();
        return Ok(Success<IReadOnlyList<SegmentDto>>(data, $"{data.Count} segmento(s).", data.Count));
    }

    [HttpGet("{id:int}/incidents")]
    [SwaggerOperation(Summary = "Lacunas e falhas da sessão", OperationId = "ListSessionIncidents")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<IncidentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListIncidentsAsync([SwaggerParameter("Id da sessão.", Required = true)] int id, CancellationToken cancellationToken)
    {
        if (await _sessions.GetAsync(id, cancellationToken) is null)
            return NotFound(Failure<object>($"Sessão {id} não encontrada."));
        var data = (await _sessions.ListIncidentsAsync(id, cancellationToken)).Select(IncidentDto.From).ToList();
        return Ok(Success<IReadOnlyList<IncidentDto>>(data, $"{data.Count} incidente(s).", data.Count));
    }

    [HttpGet("{id:int}/retention-preview")]
    [SwaggerOperation(Summary = "Prévia de um novo prazo de retenção",
        Description = "Quantas mensagens e eventos seriam excluídos agora com o prazo informado. Use antes de reduzir o prazo.",
        OperationId = "PreviewSessionRetention")]
    [ProducesResponseType(typeof(ApiResponse<RetentionPreviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PreviewRetentionAsync(
        [SwaggerParameter("Id da sessão.", Required = true)] int id,
        [FromQuery, SwaggerParameter("Novo prazo em dias (≥ 1).")] int? retentionDays,
        [FromQuery, SwaggerParameter("Avaliar 'sem exclusão automática'.")] bool noAutomaticDeletion,
        CancellationToken cancellationToken)
    {
        if (retentionDays is null == !noAutomaticDeletion)
            return BadRequest(Failure<object>("Informe 'retentionDays' ou 'noAutomaticDeletion=true' (somente um)."));
        var preview = await _retention.PreviewAsync(id, retentionDays, cancellationToken);
        return Ok(Success(RetentionPreviewDto.From(preview)));
    }

    [HttpPut("{id:int}/retention")]
    [SwaggerOperation(Summary = "Altera o prazo de retenção",
        Description = @"Para **reduzir** o prazo, envie `confirmedAffectedMessages` com o valor de `affectedMessages` da prévia.
Sem confirmação, ou se a quantidade afetada aumentou desde a prévia, responde 409 com a prévia atual e nada é alterado.
A exclusão ocorre na próxima execução da limpeza periódica.",
        OperationId = "ChangeSessionRetention")]
    [ProducesResponseType(typeof(ApiResponse<RetentionPreviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<RetentionPreviewDto>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChangeRetentionAsync([SwaggerParameter("Id da sessão.", Required = true)] int id,
        [FromBody] ChangeRetentionRequest request, CancellationToken cancellationToken)
    {
        if (request.RetentionDays is null == !request.NoAutomaticDeletion)
            return BadRequest(Failure<object>("Informe 'retentionDays' ou 'noAutomaticDeletion = true' (somente um)."));

        _logger.LogInformation("PUT /api/sessions/{SessionId}/retention | novo={Retention} confirmado={Confirmed} | TraceId={TraceId}",
            id, request.RetentionDays?.ToString() ?? "sem exclusão", request.ConfirmedAffectedMessages, CurrentTraceId);

        var preview = await _retention.PreviewAsync(id, request.RetentionDays, cancellationToken);
        if (preview.IsReduction && (request.ConfirmedAffectedMessages is null || preview.AffectedMessages > request.ConfirmedAffectedMessages))
        {
            return Conflict(Failure(
                $"Redução do prazo requer confirmação: {preview.AffectedMessages} mensagem(ns) e {preview.AffectedEvents} evento(s) serão excluídos.",
                RetentionPreviewDto.From(preview)));
        }

        var applied = await _retention.ChangeRetentionAsync(id, request.RetentionDays, request.ConfirmedAffectedMessages, cancellationToken);
        return Ok(Success(RetentionPreviewDto.From(applied), "Prazo de retenção alterado."));
    }
}
