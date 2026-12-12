using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Configuração do envio de alertas, destinatários e histórico.</summary>
/// <remarks>A connection string é gravada cifrada e nunca devolvida, exibida ou registrada em log.</remarks>
public interface INotificationService
{
    /// <summary>Configuração atual, sem o segredo.</summary>
    Task<NotificationChannelView> GetChannelAsync(CancellationToken cancellationToken = default);

    /// <summary>Atualiza a configuração. Connection string nula mantém a atual.</summary>
    /// <exception cref="ArgumentException">Remetente ou connection string inválidos, ou ativação sem connection string.</exception>
    Task<NotificationChannelView> UpdateChannelAsync(bool enabled, string senderAddress, string? connectionString, bool removeConnectionString,
        CancellationToken cancellationToken = default);

    /// <summary>Envia um e-mail de teste com a configuração gravada.</summary>
    /// <exception cref="ArgumentException">Destinatário inválido.</exception>
    /// <exception cref="BusinessRuleException">Envio não configurado.</exception>
    Task<EmailSendResult> SendTestAsync(string to, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationRecipient>> ListRecipientsAsync(CancellationToken cancellationToken = default);

    /// <summary>Adiciona um destinatário; doca nula = lista geral.</summary>
    /// <exception cref="ArgumentException">Endereço inválido.</exception>
    /// <exception cref="BusinessRuleException">Endereço já cadastrado para a doca.</exception>
    Task<NotificationRecipient> AddRecipientAsync(string? dockCode, string address, CancellationToken cancellationToken = default);

    Task DeleteRecipientAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Alertas mais recentes primeiro.</summary>
    Task<IReadOnlyList<DockNotification>> ListHistoryAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>Destinatários de uma doca: os próprios ou, sem eles, a lista geral.</summary>
    Task<IReadOnlyList<string>> ResolveRecipientsAsync(string dockCode, CancellationToken cancellationToken = default);

    /// <summary>Configuração completa para envio; nula quando incompleta. Uso interno, nunca expor.</summary>
    Task<(NotificationChannel Channel, string ConnectionString)?> GetSendingConfigurationAsync(CancellationToken cancellationToken = default);
}

/// <summary>Configuração exibível do envio.</summary>
/// <remarks>
/// <c>HasConnectionString</c>: connection string gravada (o valor não é devolvido). <c>EndpointHost</c>: host do endpoint do
/// Azure Communication Services. <c>EnabledSinceUtc</c>: ativação atual; trocas anteriores não geram e-mail.
/// </remarks>
public sealed record NotificationChannelView(bool Enabled, string SenderAddress, bool HasConnectionString, string? EndpointHost,
    DateTime? EnabledSinceUtc, DateTime? UpdatedAtUtc);
