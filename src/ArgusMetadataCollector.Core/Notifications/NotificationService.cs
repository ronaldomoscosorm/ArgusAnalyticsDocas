using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <inheritdoc />
public class NotificationService : INotificationService
{
    private readonly CollectorDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly IEmailSender _sender;
    private readonly TimeProvider _time;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(CollectorDbContext db, ISecretProtector protector, IEmailSender sender, TimeProvider time, ILogger<NotificationService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<NotificationChannelView> GetChannelAsync(CancellationToken cancellationToken = default) =>
        View(await _db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(cancellationToken));

    /// <inheritdoc />
    public async Task<NotificationChannelView> UpdateChannelAsync(bool enabled, string senderAddress, string? connectionString, bool removeConnectionString,
        CancellationToken cancellationToken = default)
    {
        senderAddress = (senderAddress ?? string.Empty).Trim();
        if (senderAddress.Length > 0)
            senderAddress = NormalizeAddress(senderAddress, "Remetente");
        string? endpointHost = null;
        if (!string.IsNullOrWhiteSpace(connectionString))
            endpointHost = EndpointHostOf(connectionString.Trim());

        var channel = await _db.NotificationChannels.FirstOrDefaultAsync(cancellationToken);
        if (channel is null)
        {
            channel = new NotificationChannel();
            _db.NotificationChannels.Add(channel);
        }

        if (removeConnectionString)
        {
            channel.ProtectedConnectionString = null;
            channel.EndpointHost = null;
        }
        else if (endpointHost is not null)
        {
            channel.ProtectedConnectionString = _protector.Protect(Encoding.UTF8.GetBytes(connectionString!.Trim()));
            channel.EndpointHost = endpointHost;
        }

        if (enabled && (channel.ProtectedConnectionString is null || senderAddress.Length == 0))
            throw new ArgumentException("Para ativar os alertas, informe o remetente e a connection string do Azure Communication Services.");

        var now = _time.GetUtcNow().UtcDateTime;
        if (enabled && !channel.Enabled)
            channel.EnabledSinceUtc = now;
        channel.Enabled = enabled;
        channel.SenderAddress = senderAddress;
        channel.UpdatedAtUtc = now;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Envio de alertas {State}: remetente {Sender}, endpoint {Endpoint}",
            enabled ? "ativado" : "desativado", senderAddress, channel.EndpointHost);
        return View(channel);
    }

    /// <inheritdoc />
    public async Task<EmailSendResult> SendTestAsync(string to, CancellationToken cancellationToken = default)
    {
        to = NormalizeAddress(to, "Destinatário");
        var config = await GetSendingConfigurationAsync(cancellationToken)
            ?? throw new BusinessRuleException("Envio não configurado: informe o remetente e a connection string e salve antes de testar.");
        var result = await _sender.SendAsync(config.ConnectionString, config.Channel.SenderAddress, new[] { to },
            "Teste de alerta — Coletor de Metadados AXIS", AlertEmail.TestBody(), cancellationToken);
        _logger.LogInformation("E-mail de teste para {To}: {Result}", to, result.Success ? "aceito" : result.ErrorMessage);
        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationRecipient>> ListRecipientsAsync(CancellationToken cancellationToken = default) =>
        await _db.NotificationRecipients.AsNoTracking().OrderBy(x => x.DockCode).ThenBy(x => x.Address).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<NotificationRecipient> AddRecipientAsync(string? dockCode, string address, CancellationToken cancellationToken = default)
    {
        address = NormalizeAddress(address, "Destinatário");
        dockCode = string.IsNullOrWhiteSpace(dockCode) ? null : dockCode.Trim();
        if (dockCode is { Length: > 50 })
            throw new ArgumentException("Doca com até 50 caracteres.");

        var existing = await _db.NotificationRecipients.AsNoTracking()
            .Where(x => x.DockCode == dockCode).Select(x => x.Address).ToListAsync(cancellationToken);
        if (existing.Contains(address, StringComparer.OrdinalIgnoreCase))
            throw new BusinessRuleException($"{address} já recebe os alertas {(dockCode is null ? "da lista geral" : $"da doca {dockCode}")}.");

        var recipient = new NotificationRecipient { DockCode = dockCode, Address = address };
        _db.NotificationRecipients.Add(recipient);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Destinatário {Address} adicionado à {List}", address, dockCode ?? "lista geral");
        return recipient;
    }

    /// <inheritdoc />
    public async Task DeleteRecipientAsync(int id, CancellationToken cancellationToken = default)
    {
        var recipient = await _db.NotificationRecipients.SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"Destinatário {id} não encontrado.");
        _db.NotificationRecipients.Remove(recipient);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Destinatário {Address} removido da {List}", recipient.Address, recipient.DockCode ?? "lista geral");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DockNotification>> ListHistoryAsync(int limit, CancellationToken cancellationToken = default) =>
        await _db.DockNotifications.AsNoTracking().OrderByDescending(x => x.TriggeredAtUtc).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(limit, 1, 1000)).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ResolveRecipientsAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var all = await _db.NotificationRecipients.AsNoTracking().ToListAsync(cancellationToken);
        var own = all.Where(x => string.Equals(x.DockCode, dockCode, StringComparison.OrdinalIgnoreCase)).Select(x => x.Address).ToList();
        return own.Count > 0 ? own : all.Where(x => x.DockCode is null).Select(x => x.Address).ToList();
    }

    /// <inheritdoc />
    public async Task<(NotificationChannel Channel, string ConnectionString)?> GetSendingConfigurationAsync(CancellationToken cancellationToken = default)
    {
        var channel = await _db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (channel?.ProtectedConnectionString is null || string.IsNullOrEmpty(channel.SenderAddress))
            return null;
        return (channel, Encoding.UTF8.GetString(_protector.Unprotect(channel.ProtectedConnectionString)));
    }

    private static NotificationChannelView View(NotificationChannel? c) =>
        new(c?.Enabled ?? false, c?.SenderAddress ?? string.Empty, c?.ProtectedConnectionString is not null, c?.EndpointHost,
            c?.Enabled == true ? c.EnabledSinceUtc : null, c?.UpdatedAtUtc);

    private static string NormalizeAddress(string? value, string field)
    {
        value = (value ?? string.Empty).Trim();
        if (value.Length is 0 or > 320 || !MailAddress.TryCreate(value, out var parsed) || parsed.Address != value || !value.Contains('.'))
            throw new ArgumentException($"{field} inválido: informe um endereço de e-mail (ex.: alertas@empresa.com.br).");
        return value;
    }

    /// <summary>Valida o formato <c>endpoint=https://...;accesskey=...</c> e devolve só o host, sem o segredo.</summary>
    private static string EndpointHostOf(string connectionString)
    {
        string? endpoint = null, key = null;
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = part.IndexOf('=');
            if (i <= 0)
                continue;
            var name = part[..i].Trim();
            if (name.Equals("endpoint", StringComparison.OrdinalIgnoreCase))
                endpoint = part[(i + 1)..].Trim();
            else if (name.Equals("accesskey", StringComparison.OrdinalIgnoreCase))
                key = part[(i + 1)..].Trim();
        }
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(key))
            throw new ArgumentException("Connection string inválida. Use o formato do portal Azure: endpoint=https://<recurso>.communication.azure.com/;accesskey=<chave>.");
        return uri.Host;
    }
}
