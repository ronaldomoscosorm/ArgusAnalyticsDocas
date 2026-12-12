using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>
/// Executa uma sessão de coleta: conexão RTSP com reconexão progressiva, fila limitada entre
/// recepção e gravação, contadores, segmentos de conexão e incidentes.
/// </summary>
/// <remarks>
/// O prazo final é absoluto (<c>EndsAtUtc</c>); reconexões não o alteram. Ao encerrar, a fila é
/// drenada antes de marcar a sessão. Em desligamento do serviço a sessão continua Running para
/// ser retomada ou marcada como interrompida na próxima inicialização.
/// </remarks>
public sealed class CaptureRunner : IRtspMetadataObserver
{
    private readonly int _sessionId;
    private readonly IServiceScopeFactory _scopes;
    private readonly IRtspClientFactory _rtsp;
    private readonly ICaptureMonitor _monitor;
    private readonly IOnvifMetadataParser _parser;
    private readonly CaptureSettings _settings;
    private readonly ParserSettings _parserSettings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    private readonly CancellationTokenSource _stopCts = new();
    private readonly ConcurrentQueue<CaptureIncident> _pendingIncidents = new();
    private readonly object _healthLock = new();

    private Channel<QueuedDocument> _queue = null!;
    private CaptureOptions _options = new();
    private int? _cameraId;

    private long _received, _persisted, _events, _parseFailures, _excluded, _lost;
    private int _reconnections, _priorSegments, _segmentsOpened;
    private CaptureHealth _health;
    private string? _healthMessage;

    private long _currentSegmentId;
    private DateTime? _segmentStartedAt;
    private long _lastVerifiedTicks;
    private long _streamDiscardedThisConnection;

    private long? _openDisconnectIncidentId;
    private bool _overflowActive;
    private DateTime _overflowStartedAt;
    private long _overflowLostAtStart;
    private DateTime? _storageFailureStartedAt;
    private long _storageLostAtStart;

    public CaptureRunner(int sessionId, IServiceScopeFactory scopes, IRtspClientFactory rtsp, ICaptureMonitor monitor,
        IOnvifMetadataParser parser, CaptureSettings settings, ParserSettings parserSettings, TimeProvider time, ILogger<CaptureRunner> logger)
    {
        _sessionId = sessionId;
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _rtsp = rtsp ?? throw new ArgumentNullException(nameof(rtsp));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _parserSettings = parserSettings ?? throw new ArgumentNullException(nameof(parserSettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public int SessionId => _sessionId;

    /// <summary>Solicita encerramento manual; <see cref="RunAsync"/> drena a fila e marca a sessão como Stopped.</summary>
    public void RequestStop() => _stopCts.Cancel();

    /// <summary>Executa a sessão até o prazo final, encerramento manual ou desligamento do serviço.</summary>
    public async Task RunAsync(CancellationToken shutdownToken)
    {
        CaptureSession session;
        Camera camera;
        CameraCredentialValue? credential;

        await using (var scope = _scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            session = await db.CaptureSessions.AsNoTracking().Include(x => x.Camera).SingleAsync(x => x.Id == _sessionId, shutdownToken);
            camera = session.Camera!;
            credential = await scope.ServiceProvider.GetRequiredService<ICredentialStore>().GetAsync(camera.Id, shutdownToken);
            _priorSegments = await db.ConnectionSegments.CountAsync(x => x.CaptureSessionId == _sessionId, shutdownToken);
        }

        if (session.State != CaptureSessionState.Running)
            return;

        _cameraId = camera.Id;
        _options = CaptureOptions.FromJson(session.FiltersJson);
        _received = session.MessagesReceived;
        _persisted = session.MessagesPersisted;
        _events = session.EventsNormalized;
        _parseFailures = session.ParseFailures;
        _excluded = session.MessagesExcluded;
        _lost = session.MessagesLost;
        _reconnections = session.Reconnections;
        _health = session.Health;
        _healthMessage = session.HealthMessage;

        var now = Now;
        if (session.EndsAtUtc is { } endsAt && endsAt <= now)
        {
            await FinishAsync(CaptureSessionState.Interrupted, "Prazo final atingido antes de a coleta ser retomada.");
            return;
        }

        using var deadlineCts = session.EndsAtUtc is { } end
            ? new CancellationTokenSource(end - now, _time)
            : new CancellationTokenSource();
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, _stopCts.Token, deadlineCts.Token);

        _queue = Channel.CreateBounded<QueuedDocument>(new BoundedChannelOptions(Math.Max(1, _settings.QueueCapacity))
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        _logger.LogInformation("Coleta da sessão {SessionId} em execução (câmera {CameraId}, término {EndsAt})",
            _sessionId, camera.Id, session.EndsAtUtc);
        _monitor.Update(_sessionId, s => s with { Health = _health, HealthMessage = _healthMessage });

        var consumer = Task.Run(ConsumeAsync, CancellationToken.None);
        using var flushCts = new CancellationTokenSource();
        var flusher = Task.Run(() => FlushLoopAsync(flushCts.Token), CancellationToken.None);

        try
        {
            await ProduceAsync(camera, credential, runCts.Token, () => EndReason(deadlineCts, shutdownToken));
        }
        finally
        {
            _queue.Writer.TryComplete();
            await consumer;
            flushCts.Cancel();
            try { await flusher; } catch (OperationCanceledException) { }

            if (_stopCts.IsCancellationRequested)
                await FinishAsync(CaptureSessionState.Stopped, "Encerrada pelo usuário.");
            else if (deadlineCts.IsCancellationRequested)
                await FinishAsync(CaptureSessionState.Completed, "Prazo final atingido.");
            else
                await FinishAsync(CaptureSessionState.Running, null);

            _monitor.Remove(_sessionId);
        }
    }

    private string EndReason(CancellationTokenSource deadline, CancellationToken shutdown) =>
        _stopCts.IsCancellationRequested ? "Encerrada pelo usuário."
        : deadline.IsCancellationRequested ? "Prazo final atingido."
        : shutdown.IsCancellationRequested ? "Serviço encerrado."
        : "Desconhecido.";

    private async Task ProduceAsync(Camera camera, CameraCredentialValue? credential, CancellationToken token, Func<string> endReason)
    {
        var uri = RtspUriBuilder.Build(camera, _options);
        var attempt = 0;

        while (!token.IsCancellationRequested)
        {
            var client = _rtsp.Create(new RtspClientOptions
            {
                Uri = uri,
                UserName = credential?.UserName,
                Password = credential?.Password,
                ConnectTimeout = TimeSpan.FromSeconds(_settings.ConnectTimeoutSeconds),
                ResponseTimeout = TimeSpan.FromSeconds(_settings.ResponseTimeoutSeconds),
                KeepAliveInterval = _settings.KeepAliveSeconds > 0 ? TimeSpan.FromSeconds(_settings.KeepAliveSeconds) : null,
                MaxDocumentBytes = _parserSettings.MaxDocumentBytes,
                AllowBasicAuthentication = _settings.AllowBasicAuthentication
            });

            RtspException? failure = null;
            try
            {
                await client.RunAsync(this, token);
            }
            catch (RtspException ex)
            {
                failure = ex;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }

            var now = Now;
            var connectedFor = _segmentStartedAt is { } started ? now - started : TimeSpan.Zero;
            var lastSegmentId = Interlocked.Read(ref _currentSegmentId);
            await CloseSegmentAsync(now, failure?.Message ?? endReason());

            if (token.IsCancellationRequested)
                break;

            failure ??= new RtspException(RtspFailureKind.Network, "Conexão encerrada sem erro informado.");
            _logger.LogWarning("Sessão {SessionId}: conexão falhou ({Kind}): {Message}", _sessionId, failure.Kind, failure.Message);
            await OpenDisconnectIncidentAsync(failure, now, lastSegmentId);

            if (connectedFor >= TimeSpan.FromSeconds(_settings.StableConnectionSeconds))
                attempt = 0;

            var delayMs = failure.Kind == RtspFailureKind.Authentication
                ? _settings.MaxReconnectDelayMs
                : (int)Math.Min(_settings.MaxReconnectDelayMs, _settings.InitialReconnectDelayMs * Math.Pow(2, attempt));
            attempt = Math.Min(attempt + 1, 16);

            var retryAt = now.AddMilliseconds(delayMs);
            _monitor.Update(_sessionId, s => s with { Connected = false, LastError = failure.Message, NextRetryAtUtc = retryAt });

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), _time, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <inheritdoc />
    async ValueTask IRtspMetadataObserver.OnSessionEstablishedAsync(RtspPlayInfo info, CancellationToken cancellationToken)
    {
        var now = Now;
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();

        var segment = new ConnectionSegment { CaptureSessionId = _sessionId, ConnectedAtUtc = now, LastVerifiedAtUtc = now };
        db.ConnectionSegments.Add(segment);

        if (_openDisconnectIncidentId is { } incidentId)
        {
            await db.CaptureIncidents.Where(x => x.Id == incidentId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAtUtc, now), cancellationToken);
            _openDisconnectIncidentId = null;
        }

        if (_priorSegments + _segmentsOpened > 0)
            Interlocked.Increment(ref _reconnections);
        _segmentsOpened++;

        await db.SaveChangesAsync(cancellationToken);

        Interlocked.Exchange(ref _currentSegmentId, segment.Id);
        Interlocked.Exchange(ref _lastVerifiedTicks, now.Ticks);
        Interlocked.Exchange(ref _streamDiscardedThisConnection, 0);
        _segmentStartedAt = now;

        _monitor.Update(_sessionId, s => s with
        {
            Connected = true, ConnectedSinceUtc = now, LastVerifiedAtUtc = now, LastError = null, NextRetryAtUtc = null
        });
        _logger.LogInformation("Sessão {SessionId}: segmento {SegmentId} conectado (sessão RTSP {RtspSession})",
            _sessionId, segment.Id, info.SessionId);
    }

    /// <inheritdoc />
    void IRtspMetadataObserver.OnDocument(byte[] payload, DateTime receivedAtUtc)
    {
        Interlocked.Increment(ref _received);
        var segmentId = Interlocked.Read(ref _currentSegmentId);

        if (!_queue.Writer.TryWrite(new QueuedDocument(payload, receivedAtUtc, segmentId == 0 ? null : segmentId)))
        {
            Interlocked.Increment(ref _lost);
            lock (_healthLock)
            {
                if (!_overflowActive)
                {
                    _overflowActive = true;
                    _overflowStartedAt = receivedAtUtc;
                    _overflowLostAtStart = Interlocked.Read(ref _lost) - 1;
                    SetHealthLocked(CaptureHealth.Degraded, "Fila cheia: possível perda de dados.");
                    _logger.LogError("Sessão {SessionId}: fila de gravação cheia ({Capacity}); mensagens descartadas",
                        _sessionId, _settings.QueueCapacity);
                }
            }
        }

        _monitor.Update(_sessionId, s => s with { LastDocumentAtUtc = receivedAtUtc, QueueDepth = _queue.Reader.Count });
    }

    /// <inheritdoc />
    void IRtspMetadataObserver.OnSessionVerified(DateTime verifiedAtUtc)
    {
        Interlocked.Exchange(ref _lastVerifiedTicks, verifiedAtUtc.Ticks);
        _monitor.Update(_sessionId, s => s with { LastVerifiedAtUtc = verifiedAtUtc });
    }

    /// <inheritdoc />
    void IRtspMetadataObserver.OnDocumentsDiscarded(long totalDiscarded)
    {
        var previous = Interlocked.Exchange(ref _streamDiscardedThisConnection, totalDiscarded);
        var delta = totalDiscarded - previous;
        if (delta <= 0)
            return;

        Interlocked.Add(ref _lost, delta);
        lock (_healthLock)
            SetHealthLocked(CaptureHealth.Degraded, "Fragmentos RTP perdidos: possível perda de dados.");
        _logger.LogWarning("Sessão {SessionId}: {Count} documento(s) descartado(s) por lacuna ou tamanho", _sessionId, delta);
    }

    private async Task ConsumeAsync()
    {
        await foreach (var document in _queue.Reader.ReadAllAsync())
        {
            await PersistAsync(document);

            if (_overflowActive && _queue.Reader.Count < Math.Max(1, _settings.QueueCapacity / 2))
                EndOverflow(Now);

            _monitor.Update(_sessionId, s => s with { QueueDepth = _queue.Reader.Count });
        }
    }

    private async Task PersistAsync(QueuedDocument document)
    {
        ParsedMetadataDocument? parsed = null;
        try
        {
            parsed = _parser.Parse(document.Payload);
        }
        catch (MetadataParseException)
        {
        }

        if (!_options.IncludeXInternalData && parsed is { Records.Count: > 0 }
            && parsed.Records.All(r => r.Topic == CaptureOptions.XInternalDataTopic))
        {
            Interlocked.Increment(ref _excluded);
            return;
        }

        long? rawId = null;
        for (var attempt = 1; attempt <= Math.Max(1, _settings.PersistAttempts) && rawId is null; attempt++)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
                var raw = new RawMessage
                {
                    Origin = MessageOrigin.Capture,
                    CameraId = _cameraId,
                    CaptureSessionId = _sessionId,
                    ConnectionSegmentId = document.SegmentId,
                    ReceivedAtUtc = document.ReceivedAtUtc,
                    CaptureTimeKnown = true,
                    Format = MetadataImportService.OnvifXmlFormat,
                    Payload = document.Payload,
                    PayloadSize = document.Payload.Length,
                    PayloadSha256 = Hashing.Sha256Hex(document.Payload),
                    ParseStatus = ParseStatus.Pending
                };
                db.RawMessages.Add(raw);
                await db.SaveChangesAsync();
                rawId = raw.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Sessão {SessionId}: falha ao gravar mensagem (tentativa {Attempt})", _sessionId, attempt);
                if (attempt < _settings.PersistAttempts)
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt - 1)), _time);
            }
        }

        if (rawId is null)
        {
            Interlocked.Increment(ref _lost);
            lock (_healthLock)
            {
                if (_storageFailureStartedAt is null)
                {
                    _storageFailureStartedAt = Now;
                    _storageLostAtStart = Interlocked.Read(ref _lost) - 1;
                }
                SetHealthLocked(CaptureHealth.Failed, "Falha ao gravar no banco: mensagens perdidas.");
            }
            return;
        }

        Interlocked.Increment(ref _persisted);
        EndStorageFailure(Now);

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var processing = scope.ServiceProvider.GetRequiredService<IMessageProcessingService>();
            var count = await processing.ProcessAsync(rawId.Value, parsed);
            Interlocked.Add(ref _events, count);
            if (parsed is null)
                Interlocked.Increment(ref _parseFailures);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Sessão {SessionId}: mensagem {RawMessageId} gravada, mas não normalizada (fica pendente)", _sessionId, rawId);
        }
    }

    private void EndOverflow(DateTime now)
    {
        lock (_healthLock)
        {
            if (!_overflowActive)
                return;
            _overflowActive = false;
            _pendingIncidents.Enqueue(new CaptureIncident
            {
                CaptureSessionId = _sessionId,
                Type = CaptureIncidentType.QueueOverflow,
                StartedAtUtc = _overflowStartedAt,
                EndedAtUtc = now,
                Reason = "Fila de gravação cheia; mensagens descartadas.",
                AffectedRecords = Interlocked.Read(ref _lost) - _overflowLostAtStart
            });
        }
    }

    private void EndStorageFailure(DateTime now)
    {
        lock (_healthLock)
        {
            if (_storageFailureStartedAt is not { } started)
                return;
            _storageFailureStartedAt = null;
            _pendingIncidents.Enqueue(new CaptureIncident
            {
                CaptureSessionId = _sessionId,
                Type = CaptureIncidentType.StorageUnavailable,
                StartedAtUtc = started,
                EndedAtUtc = now,
                Reason = "Banco indisponível para gravação.",
                AffectedRecords = Interlocked.Read(ref _lost) - _storageLostAtStart
            });
            _health = CaptureHealth.Degraded;
            _healthMessage = "Gravação restabelecida após perda de mensagens.";
            _monitor.Update(_sessionId, s => s with { Health = CaptureHealth.Degraded, HealthMessage = _healthMessage });
        }
    }

    private void SetHealthLocked(CaptureHealth health, string message)
    {
        if (health < _health)
            return;
        _health = health;
        _healthMessage = message;
        _monitor.Update(_sessionId, s => s with { Health = health, HealthMessage = message });
    }

    private async Task OpenDisconnectIncidentAsync(RtspException failure, DateTime now, long lastSegmentId)
    {
        if (_openDisconnectIncidentId is not null)
            return;

        var type = failure.Kind switch
        {
            RtspFailureKind.Authentication => CaptureIncidentType.AuthenticationFailure,
            RtspFailureKind.NotSupported => CaptureIncidentType.ApiNotSupported,
            _ => CaptureIncidentType.NetworkFailure
        };

        await TryDbAsync(async db =>
        {
            var incident = new CaptureIncident
            {
                CaptureSessionId = _sessionId,
                ConnectionSegmentId = lastSegmentId > 0 ? lastSegmentId : null,
                Type = type,
                StartedAtUtc = now,
                Reason = failure.Message
            };
            db.CaptureIncidents.Add(incident);
            await db.SaveChangesAsync();
            _openDisconnectIncidentId = incident.Id;
        }, "registrar incidente de conexão");
    }

    private async Task CloseSegmentAsync(DateTime now, string reason)
    {
        var segmentId = Interlocked.Exchange(ref _currentSegmentId, 0);
        _segmentStartedAt = null;
        if (segmentId == 0)
            return;

        var verified = new DateTime(Interlocked.Read(ref _lastVerifiedTicks), DateTimeKind.Utc);
        await TryDbAsync(db => db.ConnectionSegments.Where(x => x.Id == segmentId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.DisconnectedAtUtc, now)
            .SetProperty(x => x.DisconnectReason, reason)
            .SetProperty(x => x.LastVerifiedAtUtc, verified)), "fechar segmento de conexão");
    }

    private async Task FlushLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(_settings.CounterFlushMs), _time, cancellationToken);
            await FlushAsync();
        }
    }

    private async Task FlushAsync()
    {
        CaptureHealth health;
        string? message;
        lock (_healthLock)
        {
            health = _health;
            message = _healthMessage;
        }

        var received = Interlocked.Read(ref _received);
        var persisted = Interlocked.Read(ref _persisted);
        var events = Interlocked.Read(ref _events);
        var parseFailures = Interlocked.Read(ref _parseFailures);
        var excluded = Interlocked.Read(ref _excluded);
        var lost = Interlocked.Read(ref _lost);
        var reconnections = Volatile.Read(ref _reconnections);
        var segmentId = Interlocked.Read(ref _currentSegmentId);
        var verified = new DateTime(Interlocked.Read(ref _lastVerifiedTicks), DateTimeKind.Utc);

        var incidents = new List<CaptureIncident>();
        while (_pendingIncidents.TryDequeue(out var incident))
            incidents.Add(incident);

        var ok = await TryDbAsync(async db =>
        {
            await db.CaptureSessions.Where(x => x.Id == _sessionId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.MessagesReceived, received)
                .SetProperty(x => x.MessagesPersisted, persisted)
                .SetProperty(x => x.EventsNormalized, events)
                .SetProperty(x => x.ParseFailures, parseFailures)
                .SetProperty(x => x.MessagesExcluded, excluded)
                .SetProperty(x => x.MessagesLost, lost)
                .SetProperty(x => x.Reconnections, reconnections)
                .SetProperty(x => x.Health, health)
                .SetProperty(x => x.HealthMessage, message));

            if (segmentId > 0)
                await db.ConnectionSegments.Where(x => x.Id == segmentId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastVerifiedAtUtc, verified));

            if (incidents.Count > 0)
            {
                db.CaptureIncidents.AddRange(incidents);
                await db.SaveChangesAsync();
            }
        }, "gravar contadores da sessão");

        if (!ok)
            foreach (var incident in incidents)
                _pendingIncidents.Enqueue(incident);
    }

    private async Task FinishAsync(CaptureSessionState state, string? reason)
    {
        var now = Now;
        EndOverflow(now);
        lock (_healthLock)
        {
            if (_storageFailureStartedAt is { } started)
            {
                _pendingIncidents.Enqueue(new CaptureIncident
                {
                    CaptureSessionId = _sessionId,
                    Type = CaptureIncidentType.StorageUnavailable,
                    StartedAtUtc = started,
                    Reason = "Banco indisponível para gravação até o fim da sessão.",
                    AffectedRecords = Interlocked.Read(ref _lost) - _storageLostAtStart
                });
                _storageFailureStartedAt = null;
            }
        }

        if (_queue is not null)
            await FlushAsync();

        await TryDbAsync(async db =>
        {
            if (_openDisconnectIncidentId is { } incidentId)
                await db.CaptureIncidents.Where(x => x.Id == incidentId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAtUtc, now));

            if (state != CaptureSessionState.Running)
                await db.CaptureSessions.Where(x => x.Id == _sessionId).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.State, state)
                    .SetProperty(x => x.FinishedAtUtc, now)
                    .SetProperty(x => x.StateReason, reason));
        }, "finalizar sessão");

        _logger.LogInformation("Sessão {SessionId} finalizada neste ciclo: estado {State}, recebidas {Received}, gravadas {Persisted}, perdidas {Lost}",
            _sessionId, state, Interlocked.Read(ref _received), Interlocked.Read(ref _persisted), Interlocked.Read(ref _lost));
    }

    private async Task<bool> TryDbAsync(Func<CollectorDbContext, Task> action, string description)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await action(scope.ServiceProvider.GetRequiredService<CollectorDbContext>());
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Sessão {SessionId}: falha ao {Description}", _sessionId, description);
            return false;
        }
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private sealed record QueuedDocument(byte[] Payload, DateTime ReceivedAtUtc, long? SegmentId);
}
