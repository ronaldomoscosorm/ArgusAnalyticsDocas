using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <inheritdoc />
public class CaptureSessionService : ICaptureSessionService
{
    private readonly CollectorDbContext _db;
    private readonly TimeProvider _time;
    private readonly ILogger<CaptureSessionService> _logger;

    public CaptureSessionService(CollectorDbContext db, TimeProvider time, ILogger<CaptureSessionService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<CaptureSession> StartAsync(StartCaptureRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Sintaxe do eventtopic: tns1/tnsaxis viram onvif/axis; filtro inválido é recusado, nunca descartado.
        request = request with
        {
            Options = request.Options with
            {
                EventTopicFilters = request.Options.EventTopicFilters
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(Events.EventTopicFilter.Normalize)
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            }
        };

        var kind = await _db.Cameras.Where(x => x.Id == request.CameraId).Select(x => (DeviceKind?)x.Kind).FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {request.CameraId} não encontrada.");
        if (kind == DeviceKind.Signal)
            throw new BusinessRuleException("Este aparelho é um sinalizador: não tem coleta.");
        if (request.RetentionDays is < 1)
            throw new ArgumentException("Retenção deve ser de pelo menos 1 dia, ou sem exclusão automática.");

        var now = _time.GetUtcNow().UtcDateTime;
        var endsAt = ComputeEndsAt(request, now);

        if (await _db.CaptureSessions.AnyAsync(x => x.CameraId == request.CameraId && x.State == CaptureSessionState.Running, cancellationToken))
            throw new BusinessRuleException("Já existe coleta em andamento para esta câmera.");

        var session = new CaptureSession
        {
            CameraId = request.CameraId,
            Profile = request.Profile,
            FiltersJson = request.Options.ToJson(),
            DurationMode = request.DurationMode,
            CreatedAtUtc = now,
            StartedAtUtc = now,
            EndsAtUtc = endsAt,
            RetentionDays = request.RetentionDays,
            State = CaptureSessionState.Running,
            Health = CaptureHealth.Healthy
        };
        _db.CaptureSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Sessão {SessionId} iniciada para câmera {CameraId}: modo {Mode}, término {EndsAt}, retenção {Retention}",
            session.Id, session.CameraId, session.DurationMode, endsAt, request.RetentionDays?.ToString() ?? "sem exclusão");
        return session;
    }

    internal static DateTime? ComputeEndsAt(StartCaptureRequest request, DateTime nowUtc) => request.DurationMode switch
    {
        CaptureDurationMode.Duration when request.Duration is { } d && d > TimeSpan.Zero => nowUtc + d,
        CaptureDurationMode.Duration => throw new ArgumentException("Informe uma duração maior que zero."),
        CaptureDurationMode.UntilTime when request.UntilUtc is { } u && u.ToUniversalTime() > nowUtc => u.ToUniversalTime(),
        CaptureDurationMode.UntilTime => throw new ArgumentException("O horário final deve estar no futuro."),
        CaptureDurationMode.Continuous => null,
        _ => throw new ArgumentException("Modo de duração inválido.")
    };

    /// <inheritdoc />
    public async Task RequestStopAsync(int sessionId, CancellationToken cancellationToken = default)
    {
        var session = await _db.CaptureSessions.SingleOrDefaultAsync(x => x.Id == sessionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Sessão {sessionId} não encontrada.");
        if (session.State != CaptureSessionState.Running)
            throw new BusinessRuleException($"Sessão {sessionId} não está em andamento ({session.State}).");

        session.StopRequestedAtUtc ??= _time.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Encerramento solicitado para sessão {SessionId}", sessionId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CaptureSession>> ListAsync(CancellationToken cancellationToken = default) =>
        await _db.CaptureSessions.AsNoTracking().Include(x => x.Camera).OrderByDescending(x => x.Id).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public Task<CaptureSession?> GetAsync(int sessionId, CancellationToken cancellationToken = default) =>
        _db.CaptureSessions.AsNoTracking().Include(x => x.Camera).SingleOrDefaultAsync(x => x.Id == sessionId, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConnectionSegment>> ListSegmentsAsync(int sessionId, CancellationToken cancellationToken = default) =>
        await _db.ConnectionSegments.AsNoTracking().Where(x => x.CaptureSessionId == sessionId).OrderBy(x => x.Id).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<CaptureIncident>> ListIncidentsAsync(int sessionId, CancellationToken cancellationToken = default) =>
        await _db.CaptureIncidents.AsNoTracking().Where(x => x.CaptureSessionId == sessionId).OrderBy(x => x.Id).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<int> RecoverAfterRestartAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var running = await _db.CaptureSessions.Where(x => x.State == CaptureSessionState.Running).ToListAsync(cancellationToken);
        var interrupted = 0;

        foreach (var session in running)
        {
            var segments = await _db.ConnectionSegments
                .Where(x => x.CaptureSessionId == session.Id)
                .ToListAsync(cancellationToken);

            var lastAlive = segments
                .Select(s => s.DisconnectedAtUtc ?? s.LastVerifiedAtUtc ?? s.ConnectedAtUtc)
                .DefaultIfEmpty(session.StartedAtUtc ?? now)
                .Max();
            foreach (var segment in segments.Where(s => s.DisconnectedAtUtc is null))
            {
                segment.DisconnectedAtUtc = segment.LastVerifiedAtUtc ?? segment.ConnectedAtUtc;
                segment.DisconnectReason = "Serviço encerrado ou computador suspenso/desligado.";
            }

            _db.CaptureIncidents.Add(new CaptureIncident
            {
                CaptureSessionId = session.Id,
                Type = CaptureIncidentType.ServiceRestart,
                StartedAtUtc = lastAlive,
                EndedAtUtc = now,
                Reason = "Serviço reiniciado; eventos do intervalo não foram recebidos."
            });

            if (session.EndsAtUtc is { } endsAt && endsAt <= now)
            {
                session.State = CaptureSessionState.Interrupted;
                session.FinishedAtUtc = now;
                session.StateReason = "Serviço reiniciou após o prazo final; a coleta não foi reaberta.";
                interrupted++;
                _logger.LogWarning("Sessão {SessionId} marcada como interrompida: prazo {EndsAt} já passou", session.Id, endsAt);
            }
            else if (session.StopRequestedAtUtc is not null)
            {
                session.State = CaptureSessionState.Stopped;
                session.FinishedAtUtc = now;
            }
            else
            {
                _logger.LogInformation("Sessão {SessionId} será retomada (término {EndsAt})", session.Id, session.EndsAtUtc);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return interrupted;
    }
}
