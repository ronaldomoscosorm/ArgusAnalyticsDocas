using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Posição do worker de início de coleta: última leitura já examinada. Começa na mais recente ao iniciar o serviço.</summary>
public sealed class PlateTriggerState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public long? LastReadId { get; set; }

    /// <summary>Câmeras com coleta iniciada pela placa e o horário, para não repetir a tentativa a cada leitura.</summary>
    public Dictionary<int, DateTime> LastAttemptUtc { get; } = new();
}

/// <inheritdoc />
public class PlateService : IPlateService
{
    private const int MaxRange = 93;
    private const int BatchSize = 2000;

    private readonly CollectorDbContext _db;
    private readonly PlateSettings _settings;
    private readonly ICaptureSessionService _sessions;
    private readonly PlateTriggerState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<PlateService> _logger;

    public PlateService(CollectorDbContext db, IOptions<PlateSettings> settings, ICaptureSessionService sessions, PlateTriggerState state,
        TimeProvider time, ILogger<PlateService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<PlateReadPage> ListReadsAsync(PlateReadQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ToUtc <= query.FromUtc)
            throw new ArgumentException("O fim do período deve ser depois do início.");
        if ((query.ToUtc - query.FromUtc).TotalDays > MaxRange)
            throw new ArgumentException($"O período máximo é de {MaxRange} dias.");

        var reads = _db.PlateReads.AsNoTracking().Where(x => x.TimeUtc >= query.FromUtc && x.TimeUtc < query.ToUtc);
        if (query.CameraId is { } camera)
            reads = reads.Where(x => x.CameraId == camera);
        if (!string.IsNullOrWhiteSpace(query.DockCode))
        {
            var dock = query.DockCode.Trim().ToUpper();
            reads = reads.Where(x => x.DockCode != null && x.DockCode.ToUpper() == dock);
        }
        var plate = PlateReadExtractor.Normalize(query.Plate);
        if (plate.Length > 0)
            reads = reads.Where(x => x.PlateNormalized.Contains(plate));
        if (query.Linked is { } linked)
            reads = linked ? reads.Where(x => x.DockCode != null) : reads.Where(x => x.DockCode == null);

        var total = await reads.CountAsync(cancellationToken);
        var page = await reads.OrderByDescending(x => x.TimeUtc).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(query.Limit, 1, 5000)).ToListAsync(cancellationToken);
        return new PlateReadPage(total, page);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlateDockLink>> ListLinksAsync(int? cameraId, CancellationToken cancellationToken = default)
    {
        var links = _db.PlateDockLinks.AsNoTracking();
        if (cameraId is { } camera)
            links = links.Where(x => x.CameraId == camera);
        return await links.OrderBy(x => x.CameraId).ThenByDescending(x => x.ValidFromUtc).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PlateDockLink> CreateLinkAsync(int cameraId, string? area, string dockCode, bool startCapture, DateTime validFromUtc,
        DateTime? validToUtc, CancellationToken cancellationToken = default)
    {
        var dock = (dockCode ?? string.Empty).Trim().ToUpperInvariant();
        if (dock.Length == 0 || dock.Length > 50)
            throw new ArgumentException("Informe a doca (até 50 caracteres).");
        var areaKey = string.IsNullOrWhiteSpace(area) ? null : area.Trim();
        if (areaKey is { Length: > 50 })
            throw new ArgumentException("A área tem no máximo 50 caracteres.");
        validFromUtc = validFromUtc.ToUniversalTime();
        validToUtc = validToUtc?.ToUniversalTime();
        if (validToUtc <= validFromUtc)
            throw new ArgumentException("O fim da vigência deve ser depois do início.");

        var kind = await _db.Cameras.Where(x => x.Id == cameraId).Select(x => (DeviceKind?)x.Kind).FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
        if (kind != DeviceKind.Camera)
            throw new BusinessRuleException("Este aparelho é um sinalizador: não lê placas.");
        var docks = await _db.DockMappings.AsNoTracking().Select(x => x.DockCode).Distinct().ToListAsync(cancellationToken);
        if (!docks.Any(d => string.Equals(d, dock, StringComparison.OrdinalIgnoreCase)))
            throw new BusinessRuleException($"A doca {dock} não tem cenário vinculado. Vincule primeiro o cenário da câmera da doca.");

        var sameArea = await _db.PlateDockLinks.AsNoTracking()
            .Where(x => x.CameraId == cameraId && (validToUtc == null || x.ValidFromUtc < validToUtc)
                && (x.ValidToUtc == null || x.ValidToUtc > validFromUtc))
            .ToListAsync(cancellationToken);
        if (sameArea.Any(x => string.Equals(x.Area, areaKey, StringComparison.OrdinalIgnoreCase)))
            throw new BusinessRuleException(areaKey is null
                ? "Já existe vínculo desta câmera (qualquer área) com vigência sobreposta. Encerre o anterior primeiro."
                : $"Já existe vínculo da área {areaKey} desta câmera com vigência sobreposta. Encerre o anterior primeiro.");

        var link = new PlateDockLink
        {
            CameraId = cameraId,
            Area = areaKey,
            DockCode = dock,
            StartCapture = startCapture,
            ValidFromUtc = validFromUtc,
            ValidToUtc = validToUtc
        };
        _db.PlateDockLinks.Add(link);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Vínculo de placas {LinkId}: câmera {CameraId}, área {Area}, doca {Dock}, iniciar coleta {Start}",
            link.Id, cameraId, areaKey ?? "qualquer", dock, startCapture);
        await RelinkCameraAsync(cameraId, cancellationToken);
        return link;
    }

    /// <inheritdoc />
    public async Task<PlateDockLink> SetStartCaptureAsync(int linkId, bool startCapture, CancellationToken cancellationToken = default)
    {
        var link = await _db.PlateDockLinks.SingleOrDefaultAsync(x => x.Id == linkId, cancellationToken)
            ?? throw new KeyNotFoundException($"Vínculo {linkId} não encontrado.");
        link.StartCapture = startCapture;
        await _db.SaveChangesAsync(cancellationToken);
        return link;
    }

    /// <inheritdoc />
    public async Task<PlateDockLink> EndLinkAsync(int linkId, DateTime validToUtc, CancellationToken cancellationToken = default)
    {
        var link = await _db.PlateDockLinks.SingleOrDefaultAsync(x => x.Id == linkId, cancellationToken)
            ?? throw new KeyNotFoundException($"Vínculo {linkId} não encontrado.");
        if (link.ValidToUtc is not null)
            throw new BusinessRuleException("Este vínculo já está encerrado.");
        validToUtc = validToUtc.ToUniversalTime();
        if (validToUtc <= link.ValidFromUtc)
            throw new ArgumentException("O fim da vigência deve ser depois do início.");
        link.ValidToUtc = validToUtc;
        await _db.SaveChangesAsync(cancellationToken);
        await RelinkCameraAsync(link.CameraId, cancellationToken);
        return link;
    }

    /// <inheritdoc />
    public async Task DeleteLinkAsync(int linkId, CancellationToken cancellationToken = default)
    {
        var link = await _db.PlateDockLinks.SingleOrDefaultAsync(x => x.Id == linkId, cancellationToken)
            ?? throw new KeyNotFoundException($"Vínculo {linkId} não encontrado.");
        _db.PlateDockLinks.Remove(link);
        await _db.SaveChangesAsync(cancellationToken);
        await RelinkCameraAsync(link.CameraId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListAreasAsync(int cameraId, CancellationToken cancellationToken = default) =>
        await _db.PlateReads.AsNoTracking().Where(x => x.CameraId == cameraId && x.Area != null)
            .Select(x => x.Area!).Distinct().OrderBy(x => x).Take(50).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<int> BackfillAsync(DateTime? fromUtc, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled)
            return 0;
        // Poucos tópicos distintos: o filtro do LPV é aplicado em memória e a busca usa a lista exata.
        var topics = (await _db.MetadataEvents.AsNoTracking().Where(x => x.Topic != null).Select(x => x.Topic!).Distinct()
                .ToListAsync(cancellationToken))
            .Where(t => PlateReadExtractor.IsPlateTopic(t, _settings)).ToList();
        if (topics.Count == 0)
            return 0;

        var links = await _db.PlateDockLinks.AsNoTracking().ToListAsync(cancellationToken);
        var created = 0;
        long last = 0;
        while (true)
        {
            var candidates = _db.MetadataEvents.AsNoTracking()
                .Where(x => x.Id > last && x.Kind == MetadataEventKind.Notification && topics.Contains(x.Topic!));
            if (fromUtc is { } from)
                candidates = candidates.Where(x => x.ReceivedAtUtc >= from);
            var batch = await candidates.Include(x => x.Items).OrderBy(x => x.Id).Take(BatchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;
            last = batch[^1].Id;

            var keys = batch.Select(x => x.RawMessageId).Distinct().ToList();
            var existing = (await _db.PlateReads.AsNoTracking().Where(x => keys.Contains(x.RawMessageId))
                    .Select(x => new { x.RawMessageId, x.NotificationIndex }).ToListAsync(cancellationToken))
                .Select(x => (x.RawMessageId, x.NotificationIndex)).ToHashSet();
            var reads = batch.Where(e => !existing.Contains((e.RawMessageId, e.NotificationIndex)))
                .Select(e => PlateReadExtractor.Extract(e, _settings)).OfType<PlateRead>().ToList();
            foreach (var read in reads)
                PlateLinkResolver.Apply(links, read);
            _db.PlateReads.AddRange(reads);
            await _db.SaveChangesAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            created += reads.Count;
        }

        _logger.LogInformation("Leituras de placa separadas dos eventos gravados: {Count}", created);
        return created;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<StayKey, StayPlate>> MatchStaysAsync(IReadOnlyList<DockStay> stays, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stays);
        if (stays.Count == 0)
            return new Dictionary<StayKey, StayPlate>();
        var window = TimeSpan.FromSeconds(Math.Max(0, _settings.StayMatchWindowSeconds));
        var from = stays.Min(s => s.StartUtc) - window;
        var to = stays.Max(s => s.EndUtc);
        var docks = stays.Select(s => s.DockCode.ToUpper()).Distinct().ToList();
        var reads = await _db.PlateReads.AsNoTracking()
            .Where(x => x.DockCode != null && docks.Contains(x.DockCode.ToUpper()) && x.TimeUtc >= from && x.TimeUtc <= to)
            .ToListAsync(cancellationToken);
        return PlateStayMatcher.Match(stays, reads, _settings.StayMatchWindowSeconds);
    }

    /// <inheritdoc />
    public async Task RunTriggersOnceAsync(CancellationToken cancellationToken = default)
    {
        await _state.Gate.WaitAsync(cancellationToken);
        try
        {
            if (_state.LastReadId is null)
            {
                // Leituras anteriores ao início do serviço não iniciam coleta.
                _state.LastReadId = await _db.PlateReads.MaxAsync(x => (long?)x.Id, cancellationToken) ?? 0;
                return;
            }

            var reads = await _db.PlateReads.AsNoTracking().Where(x => x.Id > _state.LastReadId && x.PlateDockLinkId != null)
                .OrderBy(x => x.Id).Take(500).ToListAsync(cancellationToken);
            if (reads.Count == 0)
            {
                _state.LastReadId = await _db.PlateReads.MaxAsync(x => (long?)x.Id, cancellationToken) ?? _state.LastReadId;
                return;
            }
            _state.LastReadId = reads[^1].Id;

            var linkIds = reads.Select(x => x.PlateDockLinkId!.Value).Distinct().ToList();
            var starting = await _db.PlateDockLinks.AsNoTracking().Where(x => linkIds.Contains(x.Id) && x.StartCapture)
                .Select(x => x.Id).ToListAsync(cancellationToken);
            var now = _time.GetUtcNow().UtcDateTime;
            foreach (var read in reads.Where(r => starting.Contains(r.PlateDockLinkId!.Value) && r.TimeUtc >= now.AddMinutes(-10)))
                await StartDockCaptureAsync(read, now, cancellationToken);
        }
        finally
        {
            _state.Gate.Release();
        }
    }

    private async Task StartDockCaptureAsync(PlateRead read, DateTime now, CancellationToken cancellationToken)
    {
        var dock = read.DockCode!.ToUpper();
        var cameras = await _db.DockMappings.AsNoTracking()
            .Where(m => m.DockCode.ToUpper() == dock && m.ValidFromUtc <= now && (m.ValidToUtc == null || now < m.ValidToUtc))
            .Select(m => m.CameraId).Distinct().ToListAsync(cancellationToken);

        foreach (var camera in cameras)
        {
            if (await _db.CaptureSessions.AnyAsync(x => x.CameraId == camera && x.State == CaptureSessionState.Running, cancellationToken))
                continue;
            if (_state.LastAttemptUtc.TryGetValue(camera, out var attempted) && now - attempted < TimeSpan.FromMinutes(1))
                continue;
            _state.LastAttemptUtc[camera] = now;

            var previous = await _db.CaptureSessions.AsNoTracking().Where(x => x.CameraId == camera)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync(cancellationToken);
            try
            {
                var session = await _sessions.StartAsync(new StartCaptureRequest
                {
                    CameraId = camera,
                    Profile = previous?.Profile ?? "Operacional",
                    Options = previous is null ? new CaptureOptions() : CaptureOptions.FromJson(previous.FiltersJson),
                    DurationMode = CaptureDurationMode.Duration,
                    Duration = TimeSpan.FromMinutes(Math.Max(1, _settings.TriggeredCaptureMinutes)),
                    RetentionDays = previous?.RetentionDays
                }, cancellationToken);
                _logger.LogInformation("Placa {Plate} lida na doca {Dock}: coleta {SessionId} iniciada na câmera {CameraId} por {Minutes} min",
                    read.Plate, read.DockCode, session.Id, camera, _settings.TriggeredCaptureMinutes);
            }
            catch (Exception ex) when (ex is BusinessRuleException or ArgumentException or KeyNotFoundException)
            {
                _logger.LogWarning("Placa {Plate} lida na doca {Dock}: coleta da câmera {CameraId} não iniciada: {Reason}",
                    read.Plate, read.DockCode, camera, ex.Message);
            }
        }
    }

    /// <summary>Refaz a doca das leituras da câmera depois de mudar os vínculos.</summary>
    private async Task RelinkCameraAsync(int cameraId, CancellationToken cancellationToken)
    {
        var links = await _db.PlateDockLinks.AsNoTracking().Where(x => x.CameraId == cameraId).ToListAsync(cancellationToken);
        long last = 0;
        var changed = 0;
        long? firstChanged = null;
        while (true)
        {
            var batch = await _db.PlateReads.Where(x => x.CameraId == cameraId && x.Id > last).OrderBy(x => x.Id).Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;
            last = batch[^1].Id;
            foreach (var read in batch)
            {
                var before = (read.DockCode, read.PlateDockLinkId);
                PlateLinkResolver.Apply(links, read);
                if (before != (read.DockCode, read.PlateDockLinkId))
                {
                    changed++;
                    firstChanged ??= read.Id;
                }
            }
            await _db.SaveChangesAsync(cancellationToken);
            _db.ChangeTracker.Clear();
        }
        if (firstChanged is { } first)
        {
            // A réplica reenvia a partir da primeira leitura alterada.
            await _db.ReplicationTargets.Where(x => x.LastPlateReadId >= first)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.LastPlateReadId, first - 1), cancellationToken);
            _logger.LogInformation("Leituras de placa da câmera {CameraId} com doca refeita: {Count}", cameraId, changed);
        }
    }
}
