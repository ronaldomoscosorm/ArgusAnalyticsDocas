using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <inheritdoc />
public class StayPhotoService : IStayPhotoService
{
    /// <summary>Diferença de entrada até a qual a permanência em andamento é a mesma do ciclo anterior.</summary>
    private static readonly TimeSpan SameStay = TimeSpan.FromSeconds(90);

    private readonly CollectorDbContext _db;
    private readonly IDockStatusService _docks;
    private readonly IDockStayService _stays;
    private readonly ICredentialStore _credentials;
    private readonly ICaptureMonitor _monitor;
    private readonly StayPhotoRuntime _runtime;
    private readonly StayPhotoStore _store;
    private readonly StayPhotoSettings _settings;
    private readonly CaptureSettings _capture;
    private readonly TimeProvider _time;
    private readonly ILogger<StayPhotoService> _logger;

    public StayPhotoService(CollectorDbContext db, IDockStatusService docks, IDockStayService stays, ICredentialStore credentials, ICaptureMonitor monitor,
        StayPhotoRuntime runtime, StayPhotoStore store, IOptions<StayPhotoSettings> settings, IOptions<CaptureSettings> capture, TimeProvider time,
        ILogger<StayPhotoService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _capture = capture?.Value ?? throw new ArgumentNullException(nameof(capture));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(10, _settings.CaptureIntervalSeconds));

    private static bool Occupied(DockNow? dock) => dock is { HasData: true, Enabled: true, Elapsed: not null };

    /// <inheritdoc />
    public async Task<PhotoOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _db.DockPhotoSettings.AsNoTracking().ToListAsync(cancellationToken);
        var cameras = await _db.Cameras.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);
        var now = Now;
        var mapped = (await _db.DockMappings.AsNoTracking().Where(m => m.ValidFromUtc <= now && (m.ValidToUtc == null || m.ValidToUtc > now))
                .Select(m => m.DockCode).ToListAsync(cancellationToken))
            .Select(c => c.ToUpperInvariant());
        var codes = mapped.Concat(settings.Select(s => s.DockCode)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        var open = await _db.StayPhotoSets.AsNoTracking().Where(s => s.FinalizedAtUtc == null && s.ClosedAtUtc == null)
            .Select(s => new { s.DockCode, s.StayStartUtc, s.LastCaptureUtc, Photos = s.Photos.Count }).ToListAsync(cancellationToken);
        var stored = await _db.StayPhotos.AsNoTracking().GroupBy(_ => 1).Select(g => new { Count = g.Count(), Bytes = g.Sum(p => (long)p.Bytes) })
            .FirstOrDefaultAsync(cancellationToken);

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

        return new PhotoOverview(codes.Select(code =>
        {
            var setting = settings.FirstOrDefault(s => s.DockCode == code);
            var dock = docks.GetValueOrDefault(code);
            var current = open.Where(s => s.DockCode == code).MaxBy(s => s.StayStartUtc);
            if (setting is null)
                return new DockPhotoView(code, SignalPlan.SituationOf(dock), Occupied(dock), null, null, DockPhotoState.Disabled, null, 0, null, null, null);
            var tracking = _runtime.Docks.GetValueOrDefault(setting.Id);
            var error = setting.Enabled ? tracking?.LastError : null;
            var state = !setting.Enabled ? DockPhotoState.Disabled
                : error is not null ? DockPhotoState.Failed
                : current is not null && Occupied(dock) ? DockPhotoState.Capturing
                : DockPhotoState.Idle;
            return new DockPhotoView(code, SignalPlan.SituationOf(dock), Occupied(dock), new DockPhotoOptions(setting.CameraId, setting.Enabled),
                cameras.FirstOrDefault(c => c.Id == setting.CameraId)?.Name, state, current?.StayStartUtc, current?.Photos ?? 0, current?.LastCaptureUtc,
                error, error is null ? null : tracking?.NextAttemptUtc);
        }).ToList(), cameras.Where(c => c.Kind == DeviceKind.Camera).Select(c => new PhotoCamera(c.Id, c.Name, c.Host)).ToList(),
            (int)Interval.TotalSeconds, Math.Max(1, _settings.RetentionDays), stored?.Count ?? 0, stored?.Bytes ?? 0);
    }

    /// <inheritdoc />
    public async Task<PhotoOverview> UpdateAsync(string dockCode, DockPhotoOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var code = NormalizeDock(dockCode);
        var camera = await _db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == options.CameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {options.CameraId} não encontrada em Câmeras.");
        if (camera.Kind != DeviceKind.Camera)
            throw new ArgumentException($"{camera.Name} está cadastrado como sinalizador e não tira fotos. Escolha uma câmera.");
        if (!await _db.DockPhotoSettings.AnyAsync(t => t.DockCode == code, cancellationToken)
            && !(await _db.DockMappings.AsNoTracking().Select(m => m.DockCode).Distinct().ToListAsync(cancellationToken)).Contains(code, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"A doca {code} não tem cenário vinculado. Cadastre o vínculo na tela Docas.");

        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var setting = await _db.DockPhotoSettings.FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken);
            if (setting is null)
                _db.DockPhotoSettings.Add(setting = new DockPhotoSetting { DockCode = code });
            setting.CameraId = options.CameraId;
            setting.Enabled = options.Enabled;
            setting.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(cancellationToken);
            _runtime.Docks.TryRemove(setting.Id, out _);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Fotos da doca {Dock}: câmera {CameraId}, ligado={Enabled}", code, options.CameraId, options.Enabled);
        await RunOnceAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PhotoOverview> RemoveAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var setting = await _db.DockPhotoSettings.FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken)
                ?? throw new KeyNotFoundException($"A doca {code} não tem fotos configuradas.");
            _runtime.Docks.TryRemove(setting.Id, out _);
            _db.DockPhotoSettings.Remove(setting);
            await _db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Fotos da doca {Dock} removidas da configuração; as já guardadas ficam até o prazo", code);
        await RunOnceAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<byte[]> TestAsync(string dockCode, CancellationToken cancellationToken = default)
    {
        var code = NormalizeDock(dockCode);
        var setting = await _db.DockPhotoSettings.AsNoTracking().FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken)
            ?? throw new KeyNotFoundException($"A doca {code} não tem fotos configuradas. Salve a câmera antes de testar.");
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var bytes = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
            _logger.LogInformation("Fotos da doca {Dock}: foto de teste com {Bytes} bytes", code, bytes.Length);
            return bytes;
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<StayPhotoPage> ListAsync(StayPhotoQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var sets = _db.StayPhotoSets.AsNoTracking().Where(s => s.Photos.Any());
        if (!string.IsNullOrWhiteSpace(query.DockCode))
        {
            var code = query.DockCode.Trim().ToUpperInvariant();
            sets = sets.Where(s => s.DockCode == code);
        }
        if (query.FromUtc is { } from)
            sets = sets.Where(s => s.StayStartUtc >= from);
        if (query.ToUtc is { } to)
            sets = sets.Where(s => s.StayStartUtc < to);
        if (query.SuspectOnly)
            sets = sets.Where(s => s.Suspect);
        var total = await sets.CountAsync(cancellationToken);
        var items = await sets.OrderByDescending(s => s.StayStartUtc).Skip((page - 1) * size).Take(size)
            .Include(s => s.Photos).ToListAsync(cancellationToken);
        return new StayPhotoPage(items.Select(s => new StayPhotoSetView(s.Id, s.DockCode, s.StayStartUtc, s.StayEndUtc, s.DurationSeconds, s.Level, s.Suspect,
            (s.Reasons ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries), s.FinalizedAtUtc is not null,
            s.Photos.OrderBy(p => p.CapturedAtUtc).Select(p => new StayPhotoView(p.Id, p.Kind, p.CapturedAtUtc, p.Note, p.Bytes)).ToList())).ToList(),
            total, page, size);
    }

    /// <inheritdoc />
    public async Task<string?> PhotoFileAsync(long photoId, CancellationToken cancellationToken = default)
    {
        var name = await _db.StayPhotos.AsNoTracking().Where(p => p.Id == photoId).Select(p => p.FileName).FirstOrDefaultAsync(cancellationToken);
        return name is not null && _store.FullPath(name) is { } full && File.Exists(full) ? full : null;
    }

    /// <inheritdoc />
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            await CaptureAsync(cancellationToken);
            await FinalizeClosedAsync(cancellationToken);
            await CleanupAsync(cancellationToken);
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    /// <summary>Abre, alimenta e fecha o conjunto de fotos da permanência em andamento de cada doca.</summary>
    private async Task CaptureAsync(CancellationToken cancellationToken)
    {
        var settings = await _db.DockPhotoSettings.AsNoTracking().ToListAsync(cancellationToken);
        var openSets = await _db.StayPhotoSets.Where(s => s.FinalizedAtUtc == null && s.ClosedAtUtc == null).ToListAsync(cancellationToken);
        if (settings.Count == 0 && openSets.Count == 0)
            return;
        var now = Now;
        var docks = settings.Any(s => s.Enabled)
            ? await _docks.GetAsync(await OnlineCamerasAsync(cancellationToken), cancellationToken)
            : new Dictionary<string, DockNow>();

        // Doca removida da configuração: encerra o que estava aberto.
        foreach (var orphan in openSets.Where(s => settings.All(c => c.DockCode != s.DockCode)))
            orphan.ClosedAtUtc = now;

        foreach (var setting in settings)
        {
            var open = openSets.Where(s => s.DockCode == setting.DockCode).MaxBy(s => s.StayStartUtc);
            foreach (var older in openSets.Where(s => s.DockCode == setting.DockCode && s != open))
                older.ClosedAtUtc = now;
            var dock = docks.GetValueOrDefault(setting.DockCode);
            if (!setting.Enabled || !Occupied(dock))
            {
                // Sem dados não dá para saber se o caminhão saiu: o conjunto continua aberto, sem novas fotos.
                if (open is not null && (!setting.Enabled || dock is { HasData: true } or { Enabled: false }))
                    open.ClosedAtUtc = now;
                continue;
            }

            var start = now - dock!.Elapsed!.Value;
            if (open is not null && (open.StayStartUtc - start).Duration() > SameStay)
            {
                open.ClosedAtUtc = now;
                open = null;
            }
            if (open is null)
            {
                open = new StayPhotoSet { DockCode = setting.DockCode, CameraId = setting.CameraId, StayStartUtc = start };
                _db.StayPhotoSets.Add(open);
                openSets.Add(open);
                await _db.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Fotos da doca {Dock}: permanência iniciada às {Start:o}", setting.DockCode, start);
            }

            var tracking = _runtime.Docks.GetOrAdd(setting.Id, _ => new StayPhotoRuntime.Tracking());
            if (tracking.NextAttemptUtc > now || (open.LastCaptureUtc is { } last && now - last < Interval))
                continue;
            try
            {
                var bytes = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
                var name = StayPhotoStore.RelativeName(setting.DockCode, open.Id, now);
                await _store.WriteAsync(name, bytes, cancellationToken);
                _db.StayPhotos.Add(new StayPhoto { StayPhotoSetId = open.Id, Kind = StayPhotoKind.Pending, CapturedAtUtc = now, FileName = name, Bytes = bytes.Length });
                open.LastCaptureUtc = now;
                open.CameraId = setting.CameraId;
                if (tracking.LastError is not null)
                    _logger.LogInformation("Fotos da doca {Dock} voltaram a ser tiradas", setting.DockCode);
                tracking.Failures = 0;
                tracking.LastError = null;
                tracking.NextAttemptUtc = null;
            }
            catch (StayPhotoException ex)
            {
                Fail(setting.DockCode, tracking, ex);
            }
            catch (IOException ex)
            {
                Fail(setting.DockCode, tracking, new StayPhotoException($"Não foi possível gravar a foto em {_store.Root}: {ex.Message}", ex));
            }
            catch (UnauthorizedAccessException ex)
            {
                Fail(setting.DockCode, tracking, new StayPhotoException($"Sem permissão para gravar na pasta de fotos {_store.Root}.", ex, needsAttention: true));
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task FinalizeClosedAsync(CancellationToken cancellationToken)
    {
        var limit = Now.AddSeconds(-Math.Max(0, _settings.FinalizeAfterSeconds));
        var ids = await _db.StayPhotoSets.Where(s => s.FinalizedAtUtc == null && s.ClosedAtUtc != null && s.ClosedAtUtc <= limit)
            .OrderBy(s => s.StayStartUtc).Select(s => s.Id).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            try
            {
                await FinalizeAsync(id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Fotos: falha ao escolher as fotos da permanência {SetId}; ficam a de entrada e a última", id);
                _db.ChangeTracker.Clear();
                await FinalizeAsync(id, cancellationToken, analyze: false);
            }
        }
    }

    /// <summary>Confere a permanência no cálculo do coletor, acha os momentos suspeitos e apaga as fotos que não interessam.</summary>
    private async Task FinalizeAsync(int setId, CancellationToken cancellationToken, bool analyze = true)
    {
        var set = await _db.StayPhotoSets.Include(s => s.Photos).FirstAsync(s => s.Id == setId, cancellationToken);
        var now = Now;
        if (set.Photos.Count == 0)
        {
            _db.StayPhotoSets.Remove(set);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        DockStay? stay = null;
        IReadOnlyList<StaySuspicion> suspicions = Array.Empty<StaySuspicion>();
        if (analyze)
        {
            var report = await _stays.ComputeAsync(new DockStayQuery(null, set.DockCode, set.StayStartUtc.AddMinutes(-15),
                (set.ClosedAtUtc ?? now).AddSeconds(30)), cancellationToken);
            stay = report.Stays.Where(s => string.Equals(s.DockCode, set.DockCode, StringComparison.OrdinalIgnoreCase)
                    && (s.StartUtc - set.StayStartUtc).Duration() <= TimeSpan.FromMinutes(3))
                .MinBy(s => (s.StartUtc - set.StayStartUtc).Duration());
        }
        var start = stay?.StartUtc ?? set.StayStartUtc;
        var end = stay?.EndUtc ?? set.Photos.Max(p => p.CapturedAtUtc);
        if (stay is not null)
        {
            var samples = (await _stays.LoadSamplesAsync(new DockStayQuery(stay.CameraId, set.DockCode, start, end.AddSeconds(1)), cancellationToken: cancellationToken))
                .SelectMany(d => d.Samples);
            suspicions = StayPhotoAnalyzer.FindSuspicions(samples, start, end, _settings);
        }

        var choices = StayPhotoAnalyzer.Choose(set.Photos.Select(p => new PhotoMoment(p.Id, p.CapturedAtUtc)), start, end, suspicions)
            .ToDictionary(c => c.Id);
        foreach (var photo in set.Photos.ToList())
        {
            if (choices.TryGetValue(photo.Id, out var choice))
            {
                photo.Kind = choice.Kind;
                photo.Note = choice.Note.Length > 300 ? choice.Note[..300] : choice.Note;
                continue;
            }
            _store.Delete(photo.FileName);
            _db.StayPhotos.Remove(photo);
            set.Photos.Remove(photo);
        }
        if (set.Photos.Count == 0)
        {
            // Todas as fotos foram tiradas depois da saída: não mostram o caminhão.
            _db.StayPhotoSets.Remove(set);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        set.StayStartUtc = start;
        set.StayEndUtc = end;
        set.DurationSeconds = stay?.DurationSeconds ?? (end - start).TotalSeconds;
        set.Level = stay?.Level;
        set.Suspect = suspicions.Count > 0;
        set.Reasons = suspicions.Count == 0 ? null : string.Join('\n', suspicions.Select(s => s.Describe()));
        if (set.Reasons?.Length > 2000)
            set.Reasons = set.Reasons[..2000];
        set.FinalizedAtUtc = now;
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Fotos da doca {Dock}: permanência de {Start:o} com {Photos} foto(s) guardada(s){Suspect}",
            set.DockCode, start, set.Photos.Count, set.Suspect ? $", {suspicions.Count} momento(s) suspeito(s)" : string.Empty);
    }

    /// <summary>Apaga as fotos mais antigas que o prazo, uma vez por hora.</summary>
    private async Task CleanupAsync(CancellationToken cancellationToken)
    {
        var now = Now;
        if (_runtime.LastCleanupUtc is { } last && now - last < TimeSpan.FromHours(1) && now >= last)
            return;
        _runtime.LastCleanupUtc = now;
        var limit = now.AddDays(-Math.Max(1, _settings.RetentionDays));
        var expired = await _db.StayPhotoSets.Include(s => s.Photos).Where(s => s.FinalizedAtUtc != null && s.StayStartUtc < limit)
            .Take(500).ToListAsync(cancellationToken);
        if (expired.Count == 0)
            return;
        foreach (var photo in expired.SelectMany(s => s.Photos))
            _store.Delete(photo.FileName);
        _db.StayPhotoSets.RemoveRange(expired);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Fotos: {Sets} permanência(s) com mais de {Days} dias apagadas", expired.Count, _settings.RetentionDays);
    }

    private void Fail(string dockCode, StayPhotoRuntime.Tracking tracking, StayPhotoException ex)
    {
        tracking.Failures++;
        var max = Math.Max(2, _settings.MaxRetryDelaySeconds);
        var delay = ex.NeedsAttention ? max : Math.Min(max, Math.Pow(2, Math.Min(tracking.Failures, 10)));
        tracking.NextAttemptUtc = Now.AddSeconds(delay);
        if (tracking.LastError != ex.Message)
            _logger.LogWarning("Fotos da doca {Dock}: foto não tirada: {Error}", dockCode, ex.Message);
        tracking.LastError = ex.Message;
    }

    private async Task<AxisSnapshotClient> ClientAsync(int cameraId, CancellationToken cancellationToken)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleOrDefaultAsync(c => c.Id == cameraId, cancellationToken)
            ?? throw new StayPhotoException("A câmera configurada não existe mais; escolha outra na tela Fotos.", needsAttention: true);
        var changedAt = await _db.CameraCredentials.AsNoTracking().Where(c => c.CameraId == cameraId).Select(c => (DateTime?)c.UpdatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new StayPhotoException("Câmera sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        var fingerprint = $"{camera.Host}|{camera.HttpsPort}|{camera.IgnoreCertificateValidation}|{changedAt.Ticks}|{camera.TrustedCertificatePem}";
        if (_runtime.Client(cameraId, fingerprint) is { } client)
            return client;
        CameraCredentialValue credential;
        try
        {
            credential = await _credentials.GetAsync(cameraId, cancellationToken)
                ?? throw new StayPhotoException("Câmera sem credencial cadastrada (tela Câmeras, botão Credencial).", needsAttention: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not StayPhotoException)
        {
            throw new StayPhotoException("Não foi possível usar a credencial ou o certificado da câmera; cadastre-os de novo em Câmeras.", ex, needsAttention: true);
        }
        return _runtime.Replace(cameraId, fingerprint,
            new AxisSnapshotClient(camera, credential, _capture, TimeSpan.FromSeconds(Math.Max(1, _settings.RequestTimeoutSeconds))));
    }

    /// <summary>Câmeras com a coleta conectada, ou desconectada há menos que <see cref="StayPhotoSettings.StaleAfterSeconds"/>.</summary>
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
