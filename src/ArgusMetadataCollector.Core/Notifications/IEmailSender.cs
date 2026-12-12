namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Resultado do envio. <see cref="Success"/> indica que o serviço aceitou a mensagem, não que ela chegou.</summary>
public sealed record EmailSendResult(bool Success, string? ErrorMessage = null, string? MessageId = null);

/// <summary>Envio de e-mail HTML.</summary>
public interface IEmailSender
{
    /// <summary>Envia para todos os destinatários em uma mensagem.</summary>
    /// <remarks><c>connectionString</c>: do Azure Communication Services, já decifrada. Nunca registrar.</remarks>
    Task<EmailSendResult> SendAsync(string connectionString, string senderAddress, IReadOnlyCollection<string> to, string subject, string htmlBody,
        CancellationToken cancellationToken = default);
}
