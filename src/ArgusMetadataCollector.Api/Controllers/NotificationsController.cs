using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Api.Models;
using RMTecnologia.ArgusMetadataCollector.Api.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Notifications;
using Swashbuckle.AspNetCore.Annotations;

namespace RMTecnologia.ArgusMetadataCollector.Api.Controllers;

/// <summary>Alertas por e-mail a cada troca de faixa das docas.</summary>
[ApiController]
[Route("api/notifications")]
[ApiExplorerSettings(GroupName = "notifications")]
[Authorize(Policy = ConditionalAuthorizationHandler.PolicyName)]
[Tags("Notifications")]
public class NotificationsController : BaseApiController
{
    private readonly INotificationService _notifications;
    private readonly ILogger<NotificationsController> _logger;

    public NotificationsController(INotificationService notifications, ILogger<NotificationsController> logger)
    {
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpGet("channel")]
    [SwaggerOperation(Summary = "Configuração de envio", Description = "A connection string nunca é devolvida; `hasConnectionString` indica se está gravada.",
        OperationId = "GetNotificationChannel")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChannelView>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChannelAsync(CancellationToken cancellationToken) =>
        Ok(Success(await _notifications.GetChannelAsync(cancellationToken), "Configuração de envio."));

    [HttpPut("channel")]
    [SwaggerOperation(Summary = "Atualiza a configuração de envio",
        Description = @"Envio pelo Azure Communication Services. A connection string é gravada cifrada (DPAPI); vazia mantém a atual.
Ao ativar, só trocas de faixa a partir deste momento geram e-mail.",
        OperationId = "UpdateNotificationChannel")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChannelView>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateChannelAsync([FromBody] UpdateNotificationChannelRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("PUT /api/notifications/channel | ativo={Enabled} remetente={Sender} nova connection string={HasSecret} | TraceId={TraceId}",
            request.Enabled, request.SenderAddress, !string.IsNullOrWhiteSpace(request.ConnectionString), CurrentTraceId);
        var view = await _notifications.UpdateChannelAsync(request.Enabled, request.SenderAddress, request.ConnectionString,
            request.RemoveConnectionString, cancellationToken);
        return Ok(Success(view, view.Enabled ? "Alertas ativados." : "Configuração salva; alertas desativados."));
    }

    [HttpPost("test")]
    [SwaggerOperation(Summary = "Envia um e-mail de teste", Description = "Usa a configuração gravada. 502 quando o serviço de e-mail recusa.",
        OperationId = "SendTestEmail")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> SendTestAsync([FromBody] SendTestEmailRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/notifications/test | para={To} | TraceId={TraceId}", request.To, CurrentTraceId);
        var result = await _notifications.SendTestAsync(request.To, cancellationToken);
        return result.Success
            ? Ok(Success<object>(new { result.MessageId }, $"E-mail de teste aceito pelo serviço para {request.To.Trim()}."))
            : StatusCode(StatusCodes.Status502BadGateway, Failure<object>(result.ErrorMessage ?? "Falha no envio."));
    }

    [HttpGet("recipients")]
    [SwaggerOperation(Summary = "Destinatários", Description = "`dockCode` nulo = lista geral, usada pelas docas sem lista própria.", OperationId = "ListNotificationRecipients")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NotificationRecipientDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRecipientsAsync(CancellationToken cancellationToken)
    {
        var items = (await _notifications.ListRecipientsAsync(cancellationToken)).Select(NotificationRecipientDto.From).ToList();
        return Ok(Success<IReadOnlyList<NotificationRecipientDto>>(items, $"{items.Count} destinatário(s).", items.Count));
    }

    [HttpPost("recipients")]
    [SwaggerOperation(Summary = "Adiciona um destinatário", OperationId = "AddNotificationRecipient")]
    [ProducesResponseType(typeof(ApiResponse<NotificationRecipientDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddRecipientAsync([FromBody] AddNotificationRecipientRequest request, CancellationToken cancellationToken)
    {
        _logger.LogInformation("POST /api/notifications/recipients | doca={Dock} | TraceId={TraceId}", request.DockCode, CurrentTraceId);
        var r = await _notifications.AddRecipientAsync(request.DockCode, request.Address, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, Success(NotificationRecipientDto.From(r), "Destinatário adicionado."));
    }

    [HttpDelete("recipients/{id:int}")]
    [SwaggerOperation(Summary = "Remove um destinatário", OperationId = "DeleteNotificationRecipient")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteRecipientAsync([SwaggerParameter("Id do destinatário.", Required = true)] int id, CancellationToken cancellationToken)
    {
        _logger.LogInformation("DELETE /api/notifications/recipients/{RecipientId} | TraceId={TraceId}", id, CurrentTraceId);
        await _notifications.DeleteRecipientAsync(id, cancellationToken);
        return Ok(Success<object>(new { id }, "Destinatário removido."));
    }

    [HttpGet]
    [SwaggerOperation(Summary = "Histórico de alertas",
        Description = "Mais recentes primeiro. `status`: Pending, Sent, Failed ou NoRecipients. `level` Livre = doca liberada.", OperationId = "ListDockNotifications")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DockNotificationDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> HistoryAsync([FromQuery, SwaggerParameter("Máximo de registros (1–1000, padrão 200).")] int limit = 200,
        CancellationToken cancellationToken = default)
    {
        var items = (await _notifications.ListHistoryAsync(limit, cancellationToken)).Select(DockNotificationDto.From).ToList();
        return Ok(Success<IReadOnlyList<DockNotificationDto>>(items, $"{items.Count} alerta(s).", items.Count));
    }
}
