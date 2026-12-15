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

namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <inheritdoc />
public class SignalService : ISignalService
{
    private readonly CollectorDbContext _db;
    private readonly IDockStatusService _docks;
    private readonly ICredentialStore _credentials;
    private readonly ICaptureMonitor _monitor;
    private readonly SignalRuntime _runtime;
    private readonly SignalSettings _settings;
    private readonly DockStaySettings _stays;
    private readonly CaptureSettings _capture;
    private readonly TimeProvider _time;
    private readonly ILogger<SignalService> _logger;

    public SignalService(CollectorDbContext db, IDockStatusService docks, ICredentialStore credentials, ICaptureMonitor monitor, SignalRuntime runtime,
        IOptions<SignalSettings> settings, IOptions<DockStaySettings> stays, IOptions<CaptureSettings> capture, TimeProvider time, ILogger<SignalService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _stays = stays?.Value ?? throw new ArgumentNullException(nameof(stays));
        _capture = capture?.Value ?? throw new ArgumentNullException(nameof(capture));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private IReadOnlyList<string> Levels => (_stays.Levels.Length > 0 ? _stays.Levels : DockStaySettings.DefaultLevels)
        .OrderBy(l => l.FromSeconds).Select(l => l.Name).ToList();

    /// <inheritdoc />
    public async Task<SignalOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        var signals = await _db.DockSignals.AsNoTracking().ToListAsync(cancellationToken);
        var cameras = await _db.Cameras.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);
        var now = Now;
        var mapped = (await _db.DockMappings.AsNoTracking().Where(m => m.ValidFromUtc <= now && (m.ValidToUtc == null || m.ValidToUtc > now))
                .Select(m => m.DockCode).ToListAsync(cancellationToken))
            .Select(c => c.ToUpperInvariant());
        var codes = mapped.Concat(signals.Select(s => s.DockCode)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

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

        return new SignalOverview(codes.Select(code =>
        {
            var signal = signals.FirstOrDefault(s => s.DockCode == code);
            var dock = docks.GetValueOrDefault(code);
            if (signal is null)
                return new DockSignalView(code, SignalPlan.SituationOf(dock), null, null, null, null, null, SignalState.Disabled, null, null);
            var desired = SignalPlan.DesiredProfile(signal, dock);
            var demo = DemoOf(signal.Id, now);
            var effective = demo?.Profile ?? desired;
            var tracking = _runtime.Signals.GetValueOrDefault(signal.Id);
            var relevant = signal.Enabled || signal.AppliedProfile is not null || demo is not null;
            var error = relevant ? tracking?.LastError : null;
            var state = error is not null ? SignalState.Failed
                : !signal.Enabled && signal.AppliedProfile is null && demo is null ? SignalState.Disabled
                : signal.AppliedProfile == effective && (effective is null || tracking?.VerifiedAtUtc is not null) ? SignalState.Updated
                : SignalState.Pending;
            return new DockSignalView(code, SignalPlan.SituationOf(dock), OptionsOf(signal), cameras.FirstOrDefault(c => c.Id == signal.CameraId)?.Name,
                desired, signal.AppliedProfile, signal.AppliedAtUtc, state, error, error is null ? null : tracking?.NextAttemptUtc, demo);
        }).ToList(), cameras.Where(c => c.Kind == DeviceKind.Signal || signals.Any(s => s.CameraId == c.Id))
            .Select(c => new SignalDevice(c.Id, c.Name, c.Host)).ToList(), Levels);
    }

    /// <inheritdoc />
    public async Task<SignalOverview> UpdateAsync(string dockCode, SignalOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var code = NormalizeDock(dockCode);
        var free = Profile(options.FreeProfile, "da doca livre") ?? throw new ArgumentException("Informe o perfil da doca livre.");
        var noData = Profile(options.NoDataProfile, "sem dados");
        var levels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (level, profile) in options.LevelProfiles ?? new Dictionary<string, string>())
        {
            if (!Levels.Contains(level, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"Faixa desconhecida: {level}. Faixas: {string.Join(", ", Levels)}.");
            if (Profile(profile, $"da faixa {level}") is { } value)
                levels[level] = value;
        }
        var kind = await _db.Cameras.Where(c => c.Id == options.CameraId).Select(c => (DeviceKind?)c.Kind).FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException($"Aparelho {options.CameraId} não encontrado em Câmeras.");
        // O aparelho já configurado continua aceito, mesmo cadastrado antes do tipo existir.
        if (kind != DeviceKind.Signal && !await _db.DockSignals.AnyAsync(s => s.DockCode == code && s.CameraId == options.CameraId, cancellationToken))
            throw new ArgumentException("Escolha um aparelho marcado como sinalizador na tela Câmeras.");
        var now = Now;
        if (!await _db.DockSignals.AnyAsync(s => s.DockCode == code, cancellationToken)
            && !(await _db.DockMappings.AsNoTracking().Select(m => m.DockCode).Distinct().ToListAsync(cancellationToken)).Contains(code, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"A doca {code} não tem cenário vinculado. Cadastre o vínculo na tela Docas.");

        await ChangeAsync(async () =>
        {
            var signal = await _db.DockSignals.FirstOrDefaultAsync(s => s.DockCode == code, cancellationToken);
            if (signal is null)
                _db.DockSignals.Add(signal = new DockSignal { DockCode = code });
            else if (signal.CameraId != options.CameraId && signal.AppliedProfile is not null)
                throw new BusinessRuleException($"O sinalizador da doca {code} ainda está aceso no aparelho anterior. Desligue-o, aguarde apagar e então troque o aparelho.");
            signal.CameraId = options.CameraId;
            signal.Enabled = options.Enabled;
            signal.FreeProfile = free;
            signal.NoDataProfile = noData;
            signal.LevelProfiles = SignalPlan.SerializeLevels(levels);
            signal.UpdatedAtUtc = now;
        }, cancellationToken);
        _logger.LogInformation("Sinalizador da doca {Dock}: aparelho {CameraId}, ligado={Enabled}", code, options.CameraId, options.Enabled);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SignalOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        await ChangeAsync(async () =>
        {
            var signal = await _db.DockSignals.FirstOrDefaultAsync(s => s.DockCode == code, cancellationToken)
                ?? throw new KeyNotFoundException($"A doca {code} não tem sinalizador.");
            if (signal.Enabled || signal.AppliedProfile is not null)
                throw new BusinessRuleException($"Desligue o sinalizador da doca {code} e aguarde apagar antes de remover; senão a luz fica acesa no aparelho.");
            _db.DockSignals.Remove(signal);
            _runtime.Signals.TryRemove(signal.Id, out _);
            _runtime.Demos.TryRemove(signal.Id, out _);
        }, cancellationToken);
        _logger.LogInformation("Sinalizador da doca {Dock} removido", code);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListProfilesAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        if (!await _db.Cameras.AnyAsync(c => c.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Aparelho {cameraId} não encontrado em Câmeras.");
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            return await (await ClientAsync(cameraId, cancellationToken)).GetProfilesAsync(cancellationToken);
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string> TestAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        var signal = await _db.DockSignals.AsNoTracking().FirstOrDefaultAsync(s => s.DockCode == code, cancellationToken)
            ?? throw new KeyNotFoundException($"A doca {code} não tem sinalizador.");
        var available = await RequireProfilesAsync(signal, SignalPlan.ManagedProfiles(signal, Levels).Where(p => p != signal.AppliedProfile), cancellationToken);
        if (!signal.Enabled)
            return $"O aparelho respondeu e tem todos os perfis ({available.Count} no total). Nada foi aceso: o sinalizador está desligado.";

        if (_runtime.Signals.TryGetValue(signal.Id, out var tracking))
        {
            tracking.NextAttemptUtc = null;
            tracking.VerifiedAtUtc = null;
        }
        await RunOnceAsync(cancellationToken);
        if (_runtime.Signals.GetValueOrDefault(signal.Id)?.LastError is { } error)
            throw new SignalException(error);
        var applied = await _db.DockSignals.AsNoTracking().Where(s => s.Id == signal.Id).Select(s => s.AppliedProfile).FirstOrDefaultAsync(cancellationToken);
        return applied is null
            ? "O aparelho respondeu e tem todos os perfis. A doca está sem perfil a acender agora: a luz foi apagada."
            : $"O aparelho aceitou o perfil \"{applied}\". Confira a cor no sinalizador.";
    }

    /// <inheritdoc />
    public async Task<SignalOverview> StartDemoAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        var signal = await _db.DockSignals.AsNoTracking().FirstOrDefaultAsync(s => s.DockCode == code, cancellationToken)
            ?? throw new KeyNotFoundException($"A doca {code} não tem sinalizador.");
        var profiles = SignalPlan.DemoProfiles(signal, Levels);
        await RequireProfilesAsync(signal, profiles, cancellationToken);

        var step = Math.Max(1, _settings.DemoStepSeconds);
        _runtime.Demos[signal.Id] = new SignalRuntime.Demo(profiles, Now, step);
        var tracking = _runtime.Signals.GetOrAdd(signal.Id, _ => new SignalRuntime.Tracking());
        tracking.NextAttemptUtc = null;
        tracking.VerifiedAtUtc = null;
        _logger.LogInformation("Teste de cores no sinalizador da doca {Dock}: {Profiles}, {Step} s cada", code, string.Join(" → ", profiles), step);
        await RunOnceAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SignalOverview> StopDemoAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        var signal = await _db.DockSignals.AsNoTracking().FirstOrDefaultAsync(s => s.DockCode == code, cancellationToken)
            ?? throw new KeyNotFoundException($"A doca {code} não tem sinalizador.");
        if (_runtime.Demos.TryRemove(signal.Id, out _))
        {
            _logger.LogInformation("Teste de cores no sinalizador da doca {Dock} interrompido", code);
            await RunOnceAsync(cancellationToken);
        }
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var now = Now;
            foreach (var (id, demo) in _runtime.Demos)
                if (demo.StepAt(now) is null)
                    _runtime.Demos.TryRemove(id, out _);
            var demos = _runtime.Demos.Keys.ToHashSet();
            var signals = (await _db.DockSignals.ToListAsync(cancellationToken))
                .Where(s => s.Enabled || s.AppliedProfile != null || demos.Contains(s.Id)).ToList();
            if (signals.Count == 0)
                return;
            var docks = signals.Any(s => s.Enabled)
                ? await _docks.GetAsync(await OnlineCamerasAsync(cancellationToken), cancellationToken)
                : new Dictionary<string, DockNow>();
            var levels = Levels;

            var work = new List<SignalWork>();
            foreach (var signal in signals)
            {
                var tracking = _runtime.Signals.GetOrAdd(signal.Id, _ => new SignalRuntime.Tracking());
                var desired = DemoOf(signal.Id, now)?.Profile ?? SignalPlan.DesiredProfile(signal, docks.GetValueOrDefault(signal.DockCode));
                var item = new SignalWork(signal, desired, tracking);
                if (!IsDue(item))
                    continue;
                try
                {
                    item.Client = await ClientAsync(signal.CameraId, cancellationToken);
                    work.Add(item);
                }
                catch (SignalException ex)
                {
                    Fail(item, ex);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Sinalizador da doca {Dock}: credencial ou certificado inválido", signal.DockCode);
                    Fail(item, new SignalException("Não foi possível usar a credencial ou o certificado do aparelho; cadastre-os de novo em Câmeras.", ex, needsAttention: true));
                }
            }
            if (work.Count == 0)
                return;

            try
            {
                // Um aparelho por vez para cada endereço; aparelhos diferentes em paralelo.
                await Parallel.ForEachAsync(work.GroupBy(w => w.Signal.CameraId),
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _settings.MaxConcurrentDevices), CancellationToken = cancellationToken },
                    async (group, ct) =>
                    {
                        foreach (var item in group)
                        {
                            try
                            {
                                await SyncAsync(item, levels, ct);
                                Succeed(item);
                            }
                            catch (SignalException ex)
                            {
                                Fail(item, ex);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _logger.LogError(ex, "Falha inesperada no sinalizador da doca {Dock}", item.Signal.DockCode);
                                Fail(item, new SignalException("Falha inesperada; veja o log do serviço.", ex));
                            }
                        }
                    });
            }
            finally
            {
                // Grava o perfil aceso mesmo ao encerrar, para apagá-lo depois.
                await _db.SaveChangesAsync(CancellationToken.None);
            }
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    private bool IsDue(SignalWork item)
    {
        if (item.Tracking.NextAttemptUtc > Now)
            return false;
        return item.Tracking.Failures > 0 || item.Desired != item.Signal.AppliedProfile || NeedsVerification(item);
    }

    private bool NeedsVerification(SignalWork item) => item.Desired is not null
        && (item.Tracking.VerifiedAtUtc is not { } verified || Now - verified >= TimeSpan.FromSeconds(Math.Max(5, _settings.RefreshIntervalSeconds)));

    /// <summary>Na troca, apaga o perfil anterior e acende o novo. Na conferência, apaga todos os outros perfis do coletor e reacende o atual.</summary>
    private async Task SyncAsync(SignalWork item, IReadOnlyList<string> levels, CancellationToken cancellationToken)
    {
        var client = item.Client!;
        var signal = item.Signal;
        var verify = item.Tracking.Failures > 0 || NeedsVerification(item);
        var toStop = verify
            ? SignalPlan.ManagedProfiles(signal, levels).Where(p => p != item.Desired).ToList()
            : signal.AppliedProfile is { } applied && applied != item.Desired ? new List<string> { applied } : new List<string>();

        foreach (var profile in toStop)
        {
            try
            {
                await client.StopAsync(profile, cancellationToken);
            }
            catch (SignalException ex) when (ex.RejectedByDevice)
            {
                // Parar um perfil que não está ativo (ou que não existe) não impede acender o correto.
                _logger.LogDebug("Sinalizador da doca {Dock}: stop de \"{Profile}\" recusado: {Error}", signal.DockCode, profile, ex.Message);
            }
        }
        if (signal.AppliedProfile is not null && signal.AppliedProfile != item.Desired)
        {
            signal.AppliedProfile = null;
            signal.AppliedAtUtc = null;
        }

        if (item.Desired is { } desired)
        {
            await client.StartAsync(desired, cancellationToken);
            if (signal.AppliedProfile != desired)
            {
                signal.AppliedProfile = desired;
                signal.AppliedAtUtc = Now;
                _logger.LogInformation("Sinalizador da doca {Dock}: perfil \"{Profile}\"", signal.DockCode, desired);
            }
            item.Tracking.VerifiedAtUtc = Now;
        }
        else
        {
            item.Tracking.VerifiedAtUtc = null;
            if (toStop.Count > 0)
                _logger.LogInformation("Sinalizador da doca {Dock} apagado", signal.DockCode);
        }
    }

    private void Succeed(SignalWork item)
    {
        if (item.Tracking.LastError is not null)
            _logger.LogInformation("Sinalizador da doca {Dock} voltou a ser atualizado", item.Signal.DockCode);
        item.Tracking.Failures = 0;
        item.Tracking.LastError = null;
        item.Tracking.NextAttemptUtc = null;
    }

    private void Fail(SignalWork item, SignalException ex)
    {
        item.Tracking.Failures++;
        var max = Math.Max(2, _settings.MaxRetryDelaySeconds);
        var delay = ex.NeedsAttention ? max : Math.Min(max, Math.Pow(2, Math.Min(item.Tracking.Failures, 10)));
        item.Tracking.NextAttemptUtc = Now.AddSeconds(delay);
        if (item.Tracking.LastError != ex.Message)
            _logger.LogWarning("Sinalizador da doca {Dock} não atualizado: {Error}", item.Signal.DockCode, ex.Message);
        item.Tracking.LastError = ex.Message;
    }

    private async Task<AxisSirenLightClient> ClientAsync(int cameraId, CancellationToken cancellationToken)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleAsync(c => c.Id == cameraId, cancellationToken);
        var changedAt = await _db.CameraCredentials.AsNoTracking().Where(c => c.CameraId == cameraId).Select(c => (DateTime?)c.UpdatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new SignalException("Aparelho sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        var fingerprint = $"{camera.Host}|{camera.HttpsPort}|{camera.IgnoreCertificateValidation}|{changedAt.Ticks}|{camera.TrustedCertificatePem}";
        if (_runtime.Client(cameraId, fingerprint) is { } client)
            return client;
        var credential = await _credentials.GetAsync(cameraId, cancellationToken)
            ?? throw new SignalException("Aparelho sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        return _runtime.Replace(cameraId, fingerprint,
            new AxisSirenLightClient(camera, credential, _capture, TimeSpan.FromSeconds(Math.Max(1, _settings.RequestTimeoutSeconds))));
    }

    /// <summary>Câmeras com a coleta conectada, ou desconectada há menos que <see cref="SignalSettings.StaleAfterSeconds"/>.</summary>
    private async Task<IReadOnlySet<int>> OnlineCamerasAsync(CancellationToken cancellationToken)
    {
        var limit = Now.AddSeconds(-Math.Max(1, _settings.StaleAfterSeconds));
        var sessions = await _db.CaptureSessions.AsNoTracking().Where(s => s.State == CaptureSessionState.Running)
            .Select(s => new { s.Id, s.CameraId }).ToListAsync(cancellationToken);
        return sessions.Where(s => _monitor.Get(s.Id) is { } live && (live.Connected || live.LastVerifiedAtUtc > limit || live.LastDocumentAtUtc > limit))
            .Select(s => s.CameraId).ToHashSet();
    }

    private SignalDemoView? DemoOf(int signalId, DateTime now) =>
        _runtime.Demos.TryGetValue(signalId, out var demo) && demo.StepAt(now) is { } step
            ? new SignalDemoView(demo.Profiles[step], step + 1, demo.Profiles.Count, demo.Profiles, demo.EndsAtUtc)
            : null;

    /// <summary>Lê os perfis do aparelho e recusa quando falta algum.</summary>
    private async Task<IReadOnlyList<string>> RequireProfilesAsync(DockSignal signal, IEnumerable<string> required, CancellationToken cancellationToken)
    {
        var available = await ListProfilesAsync(signal.CameraId, cancellationToken);
        var missing = required.Distinct(StringComparer.Ordinal).Where(p => !available.Contains(p, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
            throw new SignalException($"O aparelho não tem o(s) perfil(is) {string.Join(", ", missing.Select(m => $"\"{m}\""))}. "
                + $"Perfis no aparelho: {(available.Count == 0 ? "nenhum" : string.Join(", ", available))}.", needsAttention: true);
        return available;
    }

    private static SignalOptions OptionsOf(DockSignal signal) =>
        new(signal.CameraId, signal.Enabled, signal.FreeProfile, signal.NoDataProfile, SignalPlan.ParseLevels(signal.LevelProfiles));

    private static string NormalizeDock(string dockCode)
    {
        var code = (dockCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length is 0 or > 50)
            throw new ArgumentException("Informe o código da doca (até 50 caracteres).");
        return code;
    }

    private static string? Profile(string? value, string what)
    {
        var profile = value?.Trim();
        if (string.IsNullOrEmpty(profile))
            return null;
        if (profile.Length > SignalPlan.MaxProfileLength)
            throw new ArgumentException($"O perfil {what} pode ter no máximo {SignalPlan.MaxProfileLength} caracteres.");
        return profile;
    }

    /// <summary>Grava uma alteração sem concorrer com o ciclo e libera nova conferência imediata.</summary>
    private async Task ChangeAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            await change();
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var tracking in _runtime.Signals.Values)
            {
                tracking.NextAttemptUtc = null;
                tracking.VerifiedAtUtc = null;
            }
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    private sealed record SignalWork(DockSignal Signal, string? Desired, SignalRuntime.Tracking Tracking)
    {
        public AxisSirenLightClient? Client { get; set; }
    }
}
