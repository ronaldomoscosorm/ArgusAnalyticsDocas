using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Notifications;

/// <summary>Detecta trocas de faixa das docas e envia os alertas por e-mail.</summary>
public interface IDockAlertService
{
    /// <summary>Uma verificação: registra as trocas novas e envia os alertas pendentes. Retorna quantos alertas foram registrados.</summary>
    Task<int> ProcessAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc />
/// <remarks>
/// Usa o mesmo cálculo da tela de permanências, em tempo real. A troca para uma faixa acontece em início + limite da faixa,
/// nunca antes da duração mínima; a liberação, quando a doca fica vazia por mais que a tolerância.
/// Só geram alerta as trocas posteriores à ativação e dentro do atraso tolerado. Permanências interrompidas por falta de
/// dados não geram alerta de liberação. Docas desativadas não geram alertas.
/// </remarks>
public class DockAlertService : IDockAlertService
{
    private const int SendBatch = 50;

    private readonly CollectorDbContext _db;
    private readonly IDockStayService _stays;
    private readonly INotificationService _notifications;
    private readonly IEmailSender _sender;
    private readonly NotificationSettings _settings;
    private readonly DockStaySettings _staySettings;
    private readonly TimeProvider _time;
    private readonly ILogger<DockAlertService> _logger;

    public DockAlertService(CollectorDbContext db, IDockStayService stays, INotificationService notifications, IEmailSender sender,
        IOptions<NotificationSettings> settings, IOptions<DockStaySettings> staySettings, TimeProvider time, ILogger<DockAlertService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _staySettings = staySettings?.Value ?? throw new ArgumentNullException(nameof(staySettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<int> ProcessAsync(CancellationToken cancellationToken = default)
    {
        var channel = await _db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (channel is not { Enabled: true, EnabledSinceUtc: { } enabledSince })
            return 0;

        var now = _time.GetUtcNow().UtcDateTime;
        var created = await DetectAsync(now, enabledSince, cancellationToken);
        await SendPendingAsync(now, cancellationToken);
        return created;
    }

    private async Task<int> DetectAsync(DateTime now, DateTime enabledSince, CancellationToken cancellationToken)
    {
        var from = now.AddHours(-Math.Clamp(_settings.LookbackHours, 1, 24 * 31));
        var report = await _stays.ComputeAsync(new DockStayQuery(null, null, from, now.AddMinutes(1), AsOfUtc: now), cancellationToken);
        var minimum = report.Parameters.MinimumDurationSeconds;
        var cutoff = Max(enabledSince, now.AddMinutes(-Math.Max(0, _settings.LateGraceMinutes)));
        var windowStart = from.AddSeconds(report.Parameters.MaxSilenceSeconds);

        var disabled = (await _db.Docks.AsNoTracking().Where(x => !x.Enabled).Select(x => x.Code).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = new List<DockNotification>();
        foreach (var stay in report.Stays.Where(s => s.StartUtc >= windowStart && s.DurationSeconds >= minimum && !disabled.Contains(s.DockCode)))
        {
            foreach (var level in report.Parameters.Levels)
            {
                var offset = Math.Max(level.FromSeconds, minimum);
                var at = stay.StartUtc.AddSeconds(offset);
                if (at <= stay.EndUtc && at >= cutoff)
                    candidates.Add(New(stay, level.Name, null, at, offset, now));
            }
            if (stay.End == DockStayEnd.Closed && stay.EndUtc >= cutoff)
                candidates.Add(New(stay, DockNotification.Released, stay.Level, stay.EndUtc, stay.DurationSeconds, now));
        }
        if (candidates.Count == 0)
            return 0;

        var existing = (await _db.DockNotifications.AsNoTracking()
                .Where(x => x.StayStartUtc >= from)
                .Select(x => new { x.CameraId, x.DockCode, x.StayStartUtc, x.Level })
                .ToListAsync(cancellationToken))
            .Select(x => (x.CameraId, x.DockCode.ToUpperInvariant(), x.StayStartUtc, x.Level))
            .ToHashSet();
        var fresh = candidates.Where(c => !existing.Contains((c.CameraId, c.DockCode.ToUpperInvariant(), c.StayStartUtc, c.Level))).ToList();
        if (fresh.Count == 0)
            return 0;

        _db.DockNotifications.AddRange(fresh);
        await _db.SaveChangesAsync(cancellationToken);
        foreach (var n in fresh)
            _logger.LogInformation("Troca de faixa: doca {Dock} (câmera {CameraId}) {Level} em {At:o}, permanência iniciada em {Start:o}",
                n.DockCode, n.CameraId, n.Level, n.TriggeredAtUtc, n.StayStartUtc);
        return fresh.Count;
    }

    private async Task SendPendingAsync(DateTime now, CancellationToken cancellationToken)
    {
        var pending = await _db.DockNotifications
            .Where(x => x.Status == NotificationStatus.Pending && (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
            .OrderBy(x => x.TriggeredAtUtc).Take(SendBatch).ToListAsync(cancellationToken);
        if (pending.Count == 0)
            return;

        var config = await _notifications.GetSendingConfigurationAsync(cancellationToken);
        var cameras = await _db.Cameras.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        foreach (var n in pending)
        {
            n.Attempts++;
            var recipients = await _notifications.ResolveRecipientsAsync(n.DockCode, cancellationToken);
            if (recipients.Count == 0)
            {
                n.Status = NotificationStatus.NoRecipients;
                n.LastError = "Doca sem destinatários e lista geral vazia.";
                _logger.LogWarning("Alerta {Level} da doca {Dock} não enviado: sem destinatários", n.Level, n.DockCode);
                continue;
            }
            n.Recipients = string.Join(", ", recipients);

            var result = config is { } c
                ? await _sender.SendAsync(c.ConnectionString, c.Channel.SenderAddress, recipients.ToList(), AlertEmail.Subject(n),
                    AlertEmail.Body(n, cameras.GetValueOrDefault(n.CameraId, $"Câmera {n.CameraId}")), cancellationToken)
                : new EmailSendResult(false, "Envio não configurado: remetente ou connection string ausente.");

            if (result.Success)
            {
                n.Status = NotificationStatus.Sent;
                n.SentAtUtc = _time.GetUtcNow().UtcDateTime;
                n.LastError = null;
                n.NextAttemptAtUtc = null;
                _logger.LogInformation("Alerta {Level} da doca {Dock} enviado para {Count} destinatário(s)", n.Level, n.DockCode, recipients.Count);
            }
            else
            {
                n.LastError = Truncate(result.ErrorMessage);
                var exhausted = config is null || n.Attempts >= Math.Max(1, _settings.MaxAttempts);
                n.Status = exhausted ? NotificationStatus.Failed : NotificationStatus.Pending;
                n.NextAttemptAtUtc = exhausted ? null : now.AddSeconds(30 * Math.Pow(2, n.Attempts - 1));
                _logger.LogWarning("Falha ao enviar alerta {Level} da doca {Dock} (tentativa {Attempt}): {Error}",
                    n.Level, n.DockCode, n.Attempts, n.LastError);
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static DockNotification New(DockStay stay, string level, string? reached, DateTime at, double duration, DateTime now) => new()
    {
        CameraId = stay.CameraId,
        DockCode = stay.DockCode,
        StayStartUtc = stay.StartUtc,
        Level = level,
        ReachedLevel = reached,
        TriggeredAtUtc = at,
        DurationSeconds = duration,
        CreatedAtUtc = now,
        Status = NotificationStatus.Pending,
        NextAttemptAtUtc = now
    };

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static string? Truncate(string? text) => text is { Length: > 2000 } ? text[..2000] : text;
}
