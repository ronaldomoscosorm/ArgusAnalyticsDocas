using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;

namespace RMTecnologia.ArgusMetadataCollector.Core.Recording;

/// <inheritdoc />
public class RecordingTriggerService : IRecordingTriggerService
{
    private readonly CollectorDbContext _db;
    private readonly IDockStatusService _docks;
    private readonly ICredentialStore _credentials;
    private readonly ICaptureMonitor _monitor;
    private readonly RecordingTriggerRuntime _runtime;
    private readonly RecordingTriggerSettings _settings;
    private readonly CaptureSettings _capture;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordingTriggerService> _logger;

    public RecordingTriggerService(CollectorDbContext db, IDockStatusService docks, ICredentialStore credentials, ICaptureMonitor monitor,
        RecordingTriggerRuntime runtime, IOptions<RecordingTriggerSettings> settings, IOptions<CaptureSettings> capture, TimeProvider time,
        ILogger<RecordingTriggerService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _capture = capture?.Value ?? throw new ArgumentNullException(nameof(capture));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private int Refresh => Math.Max(5, _settings.RefreshIntervalSeconds);

    /// <summary>O prazo sempre cobre ao menos dois intervalos de religação, para uma requisição perdida não desligar a entrada.</summary>
    private int Hold => Math.Max(_settings.HoldSeconds, 2 * Refresh + 5);

    private static bool Occupied(DockNow? dock) => dock is { HasData: true, Enabled: true, Elapsed: not null };

    /// <inheritdoc />
    public async Task<RecordingOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        var triggers = await _db.DockRecordingTriggers.AsNoTracking().ToListAsync(cancellationToken);
        var cameras = await _db.Cameras.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);
        var now = Now;
        var mapped = (await _db.DockMappings.AsNoTracking().Where(m => m.ValidFromUtc <= now && (m.ValidToUtc == null || m.ValidToUtc > now))
                .Select(m => m.DockCode).ToListAsync(cancellationToken))
            .Select(c => c.ToUpperInvariant());
        var codes = mapped.Concat(triggers.Select(t => t.DockCode)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

        IReadOnlyDictionary<string, DockNow> docks;
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            docks = await _docks.GetAsync(await OnlineCamerasAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            _runtime.Gate.Release();
        }

        return new RecordingOverview(codes.Select(code =>
        {
            var trigger = triggers.FirstOrDefault(t => t.DockCode == code);
            var dock = docks.GetValueOrDefault(code);
            if (trigger is null)
                return new DockRecordingView(code, SignalPlan.SituationOf(dock), Occupied(dock), null, null, RecordingTriggerState.Disabled, null, null, null, null, null);
            var tracking = _runtime.Triggers.GetValueOrDefault(trigger.Id);
            var testing = tracking?.TestUntilUtc > now ? tracking.TestUntilUtc : null;
            var error = trigger.Enabled || tracking?.Active is not null ? tracking?.LastError : null;
            var state = error is not null ? RecordingTriggerState.Failed
                : tracking?.Active is not null || testing is not null ? RecordingTriggerState.Active
                : trigger.Enabled ? RecordingTriggerState.Idle
                : RecordingTriggerState.Disabled;
            return new DockRecordingView(code, SignalPlan.SituationOf(dock), Occupied(dock), new RecordingTriggerOptions(trigger.CameraId, trigger.Port, trigger.Enabled),
                cameras.FirstOrDefault(c => c.Id == trigger.CameraId)?.Name, state, tracking?.Active is null ? null : tracking.ActiveSinceUtc, tracking?.LastSentUtc,
                error, error is null ? null : tracking?.NextAttemptUtc, testing);
        }).ToList(), cameras.Where(c => c.Kind == DeviceKind.Camera).Select(c => new RecordingCamera(c.Id, c.Name, c.Host)).ToList(), Hold, Refresh,
            Math.Max(1, _settings.TestSeconds));
    }

    /// <inheritdoc />
    public async Task<RecordingOverview> UpdateAsync(string dockCode, RecordingTriggerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var code = NormalizeDock(dockCode);
        if (options.Port is < AxisVirtualInputClient.MinPort or > AxisVirtualInputClient.MaxPort)
            throw new ArgumentException($"A entrada virtual deve ficar entre {AxisVirtualInputClient.MinPort} e {AxisVirtualInputClient.MaxPort}.");
        if (!await _db.Cameras.AnyAsync(c => c.Id == options.CameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {options.CameraId} não encontrada em Câmeras.");
        if (!await _db.DockRecordingTriggers.AnyAsync(t => t.DockCode == code, cancellationToken)
            && !(await _db.DockMappings.AsNoTracking().Select(m => m.DockCode).Distinct().ToListAsync(cancellationToken)).Contains(code, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"A doca {code} não tem cenário vinculado. Cadastre o vínculo na tela Docas.");
        if (await _db.DockRecordingTriggers.AnyAsync(t => t.DockCode != code && t.CameraId == options.CameraId && t.Port == options.Port, cancellationToken))
            throw new ArgumentException($"A entrada {options.Port} dessa câmera já é usada por outra doca. Escolha outra entrada.");

        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var trigger = await _db.DockRecordingTriggers.FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken);
            if (trigger is null)
                _db.DockRecordingTriggers.Add(trigger = new DockRecordingTrigger { DockCode = code });
            trigger.CameraId = options.CameraId;
            trigger.Port = options.Port;
            trigger.Enabled = options.Enabled;
            trigger.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(cancellationToken);
            // Nova tentativa imediata, sem esperar o recuo de uma falha anterior.
            if (_runtime.Triggers.TryGetValue(trigger.Id, out var tracking))
            {
                tracking.NextAttemptUtc = null;
                tracking.Failures = 0;
                tracking.LastError = null;
            }
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Sinal de gravação da doca {Dock}: câmera {CameraId}, entrada {Port}, ligado={Enabled}", code, options.CameraId, options.Port, options.Enabled);
        await RunOnceAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RecordingOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var trigger = await _db.DockRecordingTriggers.FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken)
                ?? throw new KeyNotFoundException($"A doca {code} não tem sinal de gravação.");
            if (_runtime.Triggers.TryRemove(trigger.Id, out var tracking) && tracking.Active is { } active)
            {
                try
                {
                    await (await ClientAsync(active.CameraId, cancellationToken)).DeactivateAsync(active.Port, cancellationToken);
                }
                catch (RecordingTriggerException ex)
                {
                    // A entrada desliga sozinha ao fim do prazo.
                    _logger.LogWarning("Sinal de gravação da doca {Dock} removido sem desligar a entrada: {Error}", code, ex.Message);
                }
            }
            _db.DockRecordingTriggers.Remove(trigger);
            await _db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Sinal de gravação da doca {Dock} removido", code);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RecordingOverview> TestAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var trigger = await _db.DockRecordingTriggers.AsNoTracking().FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken)
                ?? throw new KeyNotFoundException($"A doca {code} não tem sinal de gravação. Salve a câmera e a entrada antes de testar.");
            var seconds = Math.Max(1, _settings.TestSeconds);
            await (await ClientAsync(trigger.CameraId, cancellationToken)).ActivateAsync(trigger.Port, seconds, cancellationToken);
            var tracking = _runtime.Triggers.GetOrAdd(trigger.Id, _ => new RecordingTriggerRuntime.Tracking());
            tracking.TestUntilUtc = Now.AddSeconds(seconds);
            // Se a doca estiver ocupada, o próximo ciclo religa com o prazo normal.
            tracking.LastSentUtc = null;
            _logger.LogInformation("Sinal de gravação da doca {Dock}: teste de {Seconds} s na entrada {Port}", code, seconds, trigger.Port);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var triggers = await _db.DockRecordingTriggers.AsNoTracking().ToListAsync(cancellationToken);
            triggers = triggers.Where(t => t.Enabled || _runtime.Triggers.GetValueOrDefault(t.Id)?.Active is not null).ToList();
            if (triggers.Count == 0)
                return;
            var docks = triggers.Any(t => t.Enabled)
                ? await _docks.GetAsync(await OnlineCamerasAsync(cancellationToken), cancellationToken)
                : new Dictionary<string, DockNow>();

            foreach (var trigger in triggers)
            {
                var tracking = _runtime.Triggers.GetOrAdd(trigger.Id, _ => new RecordingTriggerRuntime.Tracking());
                var now = Now;
                if (tracking.NextAttemptUtc > now)
                    continue;
                var dock = docks.GetValueOrDefault(trigger.DockCode);
                (int CameraId, int Port)? desired = trigger.Enabled && Occupied(dock) ? (trigger.CameraId, trigger.Port) : null;
                try
                {
                    if (tracking.Active is { } active && active != desired)
                    {
                        // Sem dados da doca não dá para saber se o caminhão saiu: a entrada não é desligada, só deixa de ser religada.
                        var unknown = desired is null && trigger.Enabled && dock is null or { HasData: false, Enabled: true };
                        if (!unknown && !(tracking.TestUntilUtc > now && active == (trigger.CameraId, trigger.Port)))
                        {
                            await (await ClientAsync(active.CameraId, cancellationToken)).DeactivateAsync(active.Port, cancellationToken);
                            _logger.LogInformation("Sinal de gravação da doca {Dock} desligado (entrada {Port})", trigger.DockCode, active.Port);
                        }
                        tracking.Active = null;
                        tracking.ActiveSinceUtc = null;
                        tracking.LastSentUtc = null;
                    }
                    if (desired is { } target && (tracking.Active != target || tracking.LastSentUtc is not { } sent || now - sent >= TimeSpan.FromSeconds(Refresh)))
                    {
                        await (await ClientAsync(target.CameraId, cancellationToken)).ActivateAsync(target.Port, Hold, cancellationToken);
                        if (tracking.Active != target)
                        {
                            tracking.ActiveSinceUtc = now;
                            _logger.LogInformation("Sinal de gravação da doca {Dock} ligado (entrada {Port})", trigger.DockCode, target.Port);
                        }
                        tracking.Active = target;
                        tracking.LastSentUtc = now;
                    }
                    if (tracking.LastError is not null)
                        _logger.LogInformation("Sinal de gravação da doca {Dock} voltou a ser atualizado", trigger.DockCode);
                    tracking.Failures = 0;
                    tracking.LastError = null;
                    tracking.NextAttemptUtc = null;
                }
                catch (RecordingTriggerException ex)
                {
                    Fail(trigger, tracking, ex);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Falha inesperada no sinal de gravação da doca {Dock}", trigger.DockCode);
                    Fail(trigger, tracking, new RecordingTriggerException("Falha inesperada; veja o log do serviço.", ex));
                }
            }
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    private void Fail(DockRecordingTrigger trigger, RecordingTriggerRuntime.Tracking tracking, RecordingTriggerException ex)
    {
        tracking.Failures++;
        var max = Math.Max(2, _settings.MaxRetryDelaySeconds);
        var delay = ex.NeedsAttention ? max : Math.Min(max, Math.Pow(2, Math.Min(tracking.Failures, 10)));
        tracking.NextAttemptUtc = Now.AddSeconds(delay);
        if (tracking.LastError != ex.Message)
            _logger.LogWarning("Sinal de gravação da doca {Dock} não atualizado: {Error}", trigger.DockCode, ex.Message);
        tracking.LastError = ex.Message;
    }

    private async Task<AxisVirtualInputClient> ClientAsync(int cameraId, CancellationToken cancellationToken)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleOrDefaultAsync(c => c.Id == cameraId, cancellationToken)
            ?? throw new RecordingTriggerException("A câmera configurada não existe mais; escolha outra na tela Gravação.", needsAttention: true);
        var changedAt = await _db.CameraCredentials.AsNoTracking().Where(c => c.CameraId == cameraId).Select(c => (DateTime?)c.UpdatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new RecordingTriggerException("Câmera sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        var fingerprint = $"{camera.Host}|{camera.HttpsPort}|{camera.IgnoreCertificateValidation}|{changedAt.Ticks}|{camera.TrustedCertificatePem}";
        if (_runtime.Client(cameraId, fingerprint) is { } client)
            return client;
        CameraCredentialValue credential;
        try
        {
            credential = await _credentials.GetAsync(cameraId, cancellationToken)
                ?? throw new RecordingTriggerException("Câmera sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RecordingTriggerException)
        {
            throw new RecordingTriggerException("Não foi possível usar a credencial ou o certificado da câmera; cadastre-os de novo em Câmeras.", ex, needsAttention: true);
        }
        return _runtime.Replace(cameraId, fingerprint,
            new AxisVirtualInputClient(camera, credential, _capture, TimeSpan.FromSeconds(Math.Max(1, _settings.RequestTimeoutSeconds))));
    }

    /// <summary>Câmeras com a coleta conectada, ou desconectada há menos que <see cref="RecordingTriggerSettings.StaleAfterSeconds"/>.</summary>
    private async Task<IReadOnlySet<int>> OnlineCamerasAsync(CancellationToken cancellationToken)
    {
        var limit = Now.AddSeconds(-Math.Max(1, _settings.StaleAfterSeconds));
        var sessions = await _db.CaptureSessions.AsNoTracking().Where(s => s.State == CaptureSessionState.Running)
            .Select(s => new { s.Id, s.CameraId }).ToListAsync(cancellationToken);
        return sessions.Where(s => _monitor.Get(s.Id) is { } live && (live.Connected || live.LastVerifiedAtUtc > limit || live.LastDocumentAtUtc > limit))
            .Select(s => s.CameraId).ToHashSet();
    }

    private static string NormalizeDock(string dockCode)
    {
        var code = (dockCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length is 0 or > 50)
            throw new ArgumentException("Informe o código da doca (até 50 caracteres).");
        return code;
    }
}
