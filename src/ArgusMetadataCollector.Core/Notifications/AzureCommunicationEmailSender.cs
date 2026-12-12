using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Envio pelo Azure Communication Services (padrão R&amp;M).</summary>
public sealed class AzureCommunicationEmailSender : IEmailSender
{
    private readonly NotificationSettings _settings;
    private readonly ILogger<AzureCommunicationEmailSender> _logger;

    public AzureCommunicationEmailSender(IOptions<NotificationSettings> settings, ILogger<AzureCommunicationEmailSender> logger)
    {
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<EmailSendResult> SendAsync(string connectionString, string senderAddress, IReadOnlyCollection<string> to, string subject,
        string htmlBody, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(senderAddress);
        if (to.Count == 0)
            throw new ArgumentException("Informe ao menos um destinatário.", nameof(to));

        var message = new EmailMessage(senderAddress,
            new EmailRecipients(to.Select(a => new EmailAddress(a)).ToList()),
            new EmailContent(subject) { Html = htmlBody });
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, _settings.SendTimeoutSeconds)));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            var operation = await new EmailClient(connectionString).SendAsync(WaitUntil.Completed, message, linked.Token);
            _logger.LogInformation("E-mail aceito pelo Azure Communication Services: operação {OperationId}, situação {Status}, {Recipients} destinatário(s)",
                operation.Id, operation.Value?.Status, to.Count);
            return new EmailSendResult(true, MessageId: operation.Id);
        }
        catch (RequestFailedException ex)
        {
            _logger.LogWarning("Azure Communication Services recusou o e-mail: {Status} {ErrorCode} {Message}", ex.Status, ex.ErrorCode, ex.Message);
            return new EmailSendResult(false, $"Serviço de e-mail recusou ({ex.Status} {ex.ErrorCode}): {ex.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Envio de e-mail excedeu {Timeout} s", _settings.SendTimeoutSeconds);
            return new EmailSendResult(false, $"Sem resposta do serviço de e-mail em {_settings.SendTimeoutSeconds} s.");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            _logger.LogWarning("Connection string ou endereço inválido para o Azure Communication Services: {Error}", ex.GetType().Name);
            return new EmailSendResult(false, "Connection string ou endereço de e-mail inválido.");
        }
    }
}
