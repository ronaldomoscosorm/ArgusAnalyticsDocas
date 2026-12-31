using System.Text;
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
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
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
    private readonly ISecretProtector _protector;
    private readonly ReplicationSettings _replication;
    private readonly IPhotoAi _ai;
    private readonly TimeProvider _time;
    private readonly ILogger<StayPhotoService> _logger;

    public StayPhotoService(CollectorDbContext db, IDockStatusService docks, IDockStayService stays, ICredentialStore credentials, ICaptureMonitor monitor,
        StayPhotoRuntime runtime, StayPhotoStore store, IOptions<StayPhotoSettings> settings, IOptions<CaptureSettings> capture, ISecretProtector protector,
        IOptions<ReplicationSettings> replication, IPhotoAi ai, TimeProvider time, ILogger<StayPhotoService> logger)
    {
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _replication = replication?.Value ?? throw new ArgumentNullException(nameof(replication));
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
            return new DockPhotoView(code, SignalPlan.SituationOf(dock), Occupied(dock), OptionsOf(setting),
                cameras.FirstOrDefault(c => c.Id == setting.CameraId)?.Name, state, current?.StayStartUtc, current?.Photos ?? 0, current?.LastCaptureUtc,
                error, error is null ? null : tracking?.NextAttemptUtc);
        }).ToList(), cameras.Where(c => c.Kind == DeviceKind.Camera).Select(c => new PhotoCamera(c.Id, c.Name, c.Host)).ToList(),
            (int)Interval.TotalSeconds, Math.Max(1, _settings.RetentionDays), stored?.Count ?? 0, stored?.Bytes ?? 0, Threshold, PhotoRegion.Default,
            new PhotoAiView(await _db.PhotoAiKeys.AnyAsync(cancellationToken), _settings.AiModel, _runtime.AiCallsOn(Today), Math.Max(0, _settings.AiMaxCallsPerDay),
                _runtime.AiLastAnswerUtc, _runtime.AiLastError),
            new PhotoUploadView(await _db.StayPhotoSets.CountAsync(s => s.UploadPending, cancellationToken), _runtime.LastUploadUtc, _runtime.UploadError));
    }

    private static DockPhotoOptions OptionsOf(DockPhotoSetting setting) =>
        new(setting.CameraId, setting.Enabled, PhotoRegion.From(setting.RegionX, setting.RegionY, setting.RegionWidth, setting.RegionHeight),
            setting.AutoJoin, setting.AutoJoinThreshold, setting.LiveCheck, setting.AiCheck, setting.CloudUpload);

    /// <inheritdoc />
    public async Task<PhotoOverview> UpdateAsync(string dockCode, DockPhotoOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var code = NormalizeDock(dockCode);
        var camera = await _db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == options.CameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {options.CameraId} não encontrada em Câmeras.");
        if (camera.Kind != DeviceKind.Camera)
            throw new ArgumentException($"{camera.Name} está cadastrado como sinalizador e não tira fotos. Escolha uma câmera.");
        if (options.AutoJoinThreshold is < 0.5 or > 0.99)
            throw new ArgumentException("A nota da junção automática deve ficar entre 0,50 e 0,99.");
        if (options.Region is { } r && (r.Width < 0.02 || r.Height < 0.02 || r.X < 0 || r.Y < 0 || r.X + r.Width > 1.001 || r.Y + r.Height > 1.001))
            throw new ArgumentException("A região da vaga precisa ficar dentro da foto.");
        if (!await _db.DockPhotoSettings.AnyAsync(t => t.DockCode == code, cancellationToken)
            && !(await _db.DockMappings.AsNoTracking().Select(m => m.DockCode).Distinct().ToListAsync(cancellationToken)).Contains(code, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"A doca {code} não tem cenário vinculado. Cadastre o vínculo na tela Docas.");

        if (options.AiCheck && !await _db.PhotoAiKeys.AnyAsync(cancellationToken))
            throw new ArgumentException("Cadastre a chave da API do Claude antes de ligar a consulta na doca.");

        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var setting = await _db.DockPhotoSettings.FirstOrDefaultAsync(t => t.DockCode == code, cancellationToken);
            if (setting is null)
                _db.DockPhotoSettings.Add(setting = new DockPhotoSetting { DockCode = code });
            setting.CameraId = options.CameraId;
            setting.Enabled = options.Enabled;
            var region = options.Region?.Clamp();
            setting.RegionX = region?.X;
            setting.RegionY = region?.Y;
            setting.RegionWidth = region?.Width;
            setting.RegionHeight = region?.Height;
            setting.AutoJoin = options.AutoJoin;
            setting.AutoJoinThreshold = Math.Round(options.AutoJoinThreshold, 2);
            setting.LiveCheck = options.LiveCheck;
            setting.AiCheck = options.AiCheck;
            setting.CloudUpload = options.CloudUpload;
            setting.UpdatedAtUtc = Now;
            await _db.SaveChangesAsync(cancellationToken);
            _runtime.Docks.TryRemove(setting.Id, out _);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Fotos da doca {Dock}: câmera {CameraId}, ligado={Enabled}, região={Region}, junção automática={AutoJoin} (nota {Threshold}), conferência ao vivo={LiveCheck}, Claude={AiCheck}, envio ao Supabase={CloudUpload}",
            code, options.CameraId, options.Enabled, options.Region is null ? "padrão" : options.Region.ToString(), options.AutoJoin, options.AutoJoinThreshold, options.LiveCheck, options.AiCheck, options.CloudUpload);
        // Ligar o envio manda também o que já está guardado e nunca foi enviado.
        if (options.CloudUpload)
            await _db.StayPhotoSets.Where(s => s.DockCode == code && s.FinalizedAtUtc != null && s.Level != null && s.UploadedAtUtc == null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.UploadPending, true), cancellationToken);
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
        switch ((query.Filter ?? (query.SuspectOnly ? "suspect" : "all")).ToLowerInvariant())
        {
            case "marked":
                sets = sets.Where(s => s.Suspect || s.SameTruckScore != null || s.AlreadySinceUtc != null || s.Decision != StayDecision.None || s.Swaps.Any());
                break;
            case "suspect":
                sets = sets.Where(s => s.Suspect);
                break;
            case "same":
                sets = sets.Where(s => s.SameTruckScore != null);
                break;
            case "already":
                sets = sets.Where(s => s.AlreadySinceUtc != null);
                break;
            case "decided":
                sets = sets.Where(s => s.Decision != StayDecision.None || s.Swaps.Any(w => w.State != StaySwapState.Open));
                break;
        }
        var total = await sets.CountAsync(cancellationToken);
        var items = await sets.OrderByDescending(s => s.StayStartUtc).Skip((page - 1) * size).Take(size)
            .Include(s => s.Photos).Include(s => s.Swaps).ToListAsync(cancellationToken);
        var previousIds = items.Where(s => s.SameTruckSetId != null).Select(s => s.SameTruckSetId!.Value).Distinct().ToList();
        var lastPhotos = await _db.StayPhotos.AsNoTracking().Where(p => previousIds.Contains(p.StayPhotoSetId) && !Moments.Contains(p.Kind))
            .GroupBy(p => p.StayPhotoSetId).Select(g => new { SetId = g.Key, Id = g.OrderByDescending(p => p.CapturedAtUtc).Select(p => p.Id).First() })
            .ToDictionaryAsync(x => x.SetId, x => x.Id, cancellationToken);
        return new StayPhotoPage(items.Select(s => ViewOf(s, s.SameTruckSetId is { } prev && lastPhotos.TryGetValue(prev, out var photo) ? photo : null)).ToList(),
            total, page, size);
    }

    private static StayPhotoSetView ViewOf(StayPhotoSet s, long? sameTruckPhotoId) =>
        new(s.Id, s.DockCode, s.StayStartUtc, s.StayEndUtc, s.DurationSeconds, s.Level, s.Suspect,
            (s.Reasons ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries), s.FinalizedAtUtc is not null,
            s.Photos.OrderBy(p => p.CapturedAtUtc).Select(p => new StayPhotoView(p.Id, p.Kind, p.CapturedAtUtc, p.Note, p.Bytes)).ToList(),
            s.SameTruckScore, sameTruckPhotoId, s.PreviousEndUtc, s.AlreadySinceUtc, s.AlreadyScore, s.AlreadyPhotoId,
            s.Decision, s.DecisionAutomatic, s.DecidedAtUtc, s.DecisionPending, s.DecisionError,
            s.FinalizedAtUtc is not null && s.StayCameraId is not null && s.Level is not null, s.AiVerdict, s.AiReason,
            s.Swaps.OrderBy(w => w.FromUtc).Select(w => new StaySwapView(w.Id, w.FromUtc, w.ToUtc, (w.ToUtc - w.FromUtc).TotalSeconds, w.ColorScore,
                w.BeforePhotoId, w.AfterPhotoId, w.State, w.Automatic, w.DecidedAtUtc, w.Pending, w.Error, w.AiVerdict, w.AiReason)).ToList());

    /// <inheritdoc />
    public async Task<StayPhotoSetView> DecideAsync(int setId, StayDecisionAction action, CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var set = await _db.StayPhotoSets.Include(s => s.Photos).FirstOrDefaultAsync(s => s.Id == setId, cancellationToken)
                ?? throw new KeyNotFoundException($"Permanência com fotos {setId} não encontrada.");
            if (set.FinalizedAtUtc is null)
                throw new ArgumentException("A permanência ainda está em andamento. Decida depois que o caminhão sair.");
            if (action is StayDecisionAction.Join or StayDecisionAction.AdjustStart && (set.StayCameraId is null || set.Level is null))
                throw new ArgumentException("Esta presença não virou permanência no coletor (menos de 1 minuto): não há tempo para juntar ou ajustar.");

            switch (action)
            {
                case StayDecisionAction.Join:
                    set.PreviousEndUtc ??= await PreviousEndAsync(set, cancellationToken)
                        ?? throw new ArgumentException("Não há permanência anterior desta doca na hora antes da entrada.");
                    set.Decision = StayDecision.Joined;
                    break;
                case StayDecisionAction.AdjustStart:
                    if (set.AlreadySinceUtc is null)
                        throw new ArgumentException("Esta permanência não tem a marcação \"caminhão já estava na doca\".");
                    set.Decision = StayDecision.StartAdjusted;
                    break;
                case StayDecisionAction.KeepSeparate:
                    set.Decision = StayDecision.KeptSeparate;
                    break;
                case StayDecisionAction.KeepStart:
                    set.Decision = StayDecision.KeptStart;
                    break;
                default:
                    set.Decision = StayDecision.None;
                    break;
            }
            set.DecisionAutomatic = false;
            set.DecidedAtUtc = Now;
            // Só a junção e o ajuste mudam o Supabase, mas manter ou desfazer pode precisar desativar uma decisão já enviada.
            set.DecisionPending = true;
            set.DecisionError = null;
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Fotos da doca {Dock}: decisão {Decision} para a permanência de {Start:o}", set.DockCode, set.Decision, set.StayStartUtc);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        return await SyncAndViewAsync(setId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<StayPhotoSetView> DecideSwapAsync(int setId, int swapId, StaySwapAction action, CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var swap = await _db.StaySwaps.Include(w => w.Set).FirstOrDefaultAsync(w => w.Id == swapId && w.StayPhotoSetId == setId, cancellationToken)
                ?? throw new KeyNotFoundException($"Possível troca {swapId} não encontrada na permanência {setId}.");
            await SetSwapStateAsync(swap, action switch
            {
                StaySwapAction.Split => StaySwapState.Split,
                StaySwapAction.Keep => StaySwapState.Kept,
                _ => StaySwapState.Open,
            }, automatic: false, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Fotos da doca {Dock}: decisão {State} para o vazio de {From:o} a {To:o}", swap.Set!.DockCode, swap.State, swap.FromUtc, swap.ToUtc);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        return await SyncAndViewAsync(setId, cancellationToken);
    }

    /// <summary>Muda a decisão de um vazio e põe na fila o que ela altera no Supabase: a decisão e as fotos de cada caminhão.</summary>
    private async Task SetSwapStateAsync(StaySwap swap, StaySwapState state, bool automatic, CancellationToken cancellationToken)
    {
        var changesPanel = swap.State == StaySwapState.Split || state == StaySwapState.Split;
        swap.State = state;
        swap.Automatic = automatic;
        swap.DecidedAtUtc = Now;
        swap.Error = null;
        if (!changesPanel)
            return;
        swap.Pending = true;
        var set = swap.Set!;
        if (set.Level is not null && await _db.DockPhotoSettings.AnyAsync(d => d.DockCode == set.DockCode && d.CloudUpload, cancellationToken))
            set.UploadPending = true;
    }

    private async Task<StayPhotoSetView> SyncAndViewAsync(int setId, CancellationToken cancellationToken)
    {
        _runtime.LastSyncAttemptUtc = null;
        await SyncPendingAsync(cancellationToken);
        var saved = await _db.StayPhotoSets.AsNoTracking().Include(s => s.Photos).Include(s => s.Swaps).FirstAsync(s => s.Id == setId, cancellationToken);
        var previousPhoto = saved.SameTruckSetId is { } prev
            ? await _db.StayPhotos.AsNoTracking().Where(p => p.StayPhotoSetId == prev && !Moments.Contains(p.Kind)).OrderByDescending(p => p.CapturedAtUtc).Select(p => (long?)p.Id)
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        return ViewOf(saved, previousPhoto);
    }

    /// <summary>Saída da permanência anterior desta doca, na hora antes da entrada, pelo cálculo do coletor.</summary>
    private async Task<DateTime?> PreviousEndAsync(StayPhotoSet set, CancellationToken cancellationToken)
    {
        var report = await _stays.ComputeAsync(new DockStayQuery(set.StayCameraId, set.DockCode, set.StayStartUtc.AddHours(-1), set.StayStartUtc.AddSeconds(1)),
            cancellationToken);
        return report.Stays.Where(s => string.Equals(s.DockCode, set.DockCode, StringComparison.OrdinalIgnoreCase) && s.StartUtc < set.StayStartUtc.AddSeconds(-2)
                && s.EndUtc <= set.StayStartUtc.AddSeconds(2))
            .Select(s => (DateTime?)s.EndUtc).Max();
    }

    /// <summary>Envia ao Supabase as decisões pendentes. Sem conexão, tenta de novo no máximo a cada minuto.</summary>
    private async Task SyncPendingAsync(CancellationToken cancellationToken)
    {
        var now = Now;
        if (_runtime.LastSyncAttemptUtc is { } last && now - last < TimeSpan.FromMinutes(1) && now >= last)
            return;
        var pending = await _db.StayPhotoSets.Where(s => s.DecisionPending).OrderBy(s => s.DecidedAtUtc).Take(50).ToListAsync(cancellationToken);
        var swaps = await _db.StaySwaps.Include(w => w.Set).Where(w => w.Pending).OrderBy(w => w.DecidedAtUtc).Take(50).ToListAsync(cancellationToken);
        if (pending.Count == 0 && swaps.Count == 0)
            return;
        _runtime.LastSyncAttemptUtc = now;
        void Fail(string error)
        {
            foreach (var set in pending.Where(s => s.DecisionPending))
                set.DecisionError = error;
            foreach (var swap in swaps.Where(w => w.Pending))
                swap.Error = error;
        }

        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target?.ProtectedConnectionString is null)
        {
            Fail("Configure a conexão com o Supabase (menu Supabase): a decisão fica guardada e é enviada depois.");
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }
        var connectionString = Encoding.UTF8.GetString(_protector.Unprotect(target.ProtectedConnectionString));
        try
        {
            await using var dataSource = PostgresTarget.CreateDataSource(connectionString, target.RootCertificatePem, _replication.CommandTimeoutSeconds);
            var store = new StayDecisionStore(dataSource, target.CollectorId);
            if (!await store.IsReadyAsync(cancellationToken))
            {
                await new ReplicaWriter(dataSource, target.CollectorId).EnsureSchemaAsync(cancellationToken);
                if (!await store.IsReadyAsync(cancellationToken))
                    throw new BusinessRuleException("O Supabase não tem a tabela argus.stay_decisions ou este acesso não pode gravar nela. Rode docs/decisoes-permanencias.sql.");
            }
            foreach (var set in pending)
            {
                if (set.StayCameraId is not { } camera)
                {
                    set.DecisionPending = false;
                    continue;
                }
                RemoteStayDecision? remote = set.Decision switch
                {
                    StayDecision.Joined when set.PreviousEndUtc is not null => new(camera, set.DockCode, set.StayStartUtc, "join", set.PreviousEndUtc, null,
                        set.DecisionAutomatic, set.SameTruckScore, set.DecidedAtUtc ?? now),
                    StayDecision.StartAdjusted when set.AlreadySinceUtc is not null => new(camera, set.DockCode, set.StayStartUtc, "start", null,
                        set.AlreadySinceUtc, false, set.AlreadyScore, set.DecidedAtUtc ?? now),
                    _ => null,
                };
                await store.ApplyAsync(camera, set.DockCode, set.StayStartUtc, remote, cancellationToken);
                set.DecisionPending = false;
                set.DecisionError = null;
            }
            var sent = pending.Count;
            var canSplit = swaps.Count > 0 && await store.CanSplitAsync(cancellationToken);
            foreach (var swap in swaps)
            {
                var set = swap.Set!;
                if (set.StayCameraId is not { } camera)
                {
                    swap.Pending = false;
                    continue;
                }
                if (!canSplit && swap.State == StaySwapState.Split)
                {
                    swap.Error = "O Supabase ainda não aceita separar caminhões. Rode docs/separar-caminhoes.sql; a decisão é enviada depois.";
                    continue;
                }
                // A chave é a entrada do segundo caminhão: cabe mais de uma separação por permanência.
                await store.ApplyAsync(camera, set.DockCode, swap.ToUtc, swap.State != StaySwapState.Split ? null
                    : new RemoteStayDecision(camera, set.DockCode, swap.ToUtc, "split", swap.FromUtc, swap.ToUtc, swap.Automatic, swap.ColorScore,
                        swap.DecidedAtUtc ?? now), cancellationToken);
                swap.Pending = false;
                swap.Error = null;
                sent++;
            }
            if (sent > 0)
                _logger.LogInformation("Fotos: {Count} decisão(ões) enviada(s) ao Supabase", sent);
        }
        catch (Exception ex) when (ex is BusinessRuleException or Npgsql.NpgsqlException or TimeoutException or System.Security.Authentication.AuthenticationException
                                       or System.Net.Sockets.SocketException or IOException
                                   || (ex is OperationCanceledException && ex.InnerException is TimeoutException))
        {
            var message = ex is BusinessRuleException ? ex.Message : "Não foi possível falar com o Supabase: " + PostgresTarget.Sanitize(ex.Message, connectionString);
            if (message.Length > 500)
                message = message[..500];
            Fail(message);
            _logger.LogWarning("Fotos: decisões não enviadas ao Supabase em {Target}: {Error}", target.DisplayTarget, message);
        }
        await _db.SaveChangesAsync(cancellationToken);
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
            await ApplyReviewsAsync(cancellationToken);
            await ApplySwapReviewsAsync(cancellationToken);
            await FindOlderSwapsAsync(cancellationToken);
            await SyncPendingAsync(cancellationToken);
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
            var tracking = _runtime.Docks.GetOrAdd(setting.Id, _ => new StayPhotoRuntime.Tracking());
            if (!setting.Enabled || !Occupied(dock))
            {
                tracking.Recent.Clear();
                if (setting.Enabled && dock?.OpenSinceUtc is { } arrived && tracking.Arrival?.SinceUtc != arrived && now - arrived <= MomentReach
                    && !(tracking.NextAttemptUtc > now) && await SnapshotAsync(setting, tracking, cancellationToken) is { } arriving)
                    tracking.Arrival = (arrived, new StayPhotoRuntime.Moment(now, arriving));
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
                tracking.Recent.Clear();
                if (tracking.Arrival is { } arrival && (arrival.SinceUtc - start).Duration() <= TimeSpan.FromSeconds(1))
                    await SaveMomentAsync(setting, open, tracking, StayPhotoKind.Arriving, arrival.Photo, cancellationToken);
                tracking.Arrival = null;
            }

            if (tracking.NextAttemptUtc > now)
                continue;
            if (dock.EmptySinceUtc is { } leftAt && tracking.LeavingGapUtc != leftAt)
            {
                tracking.LeavingGapUtc = leftAt;
                await CaptureDepartureAsync(setting, open, tracking, leftAt, now, cancellationToken);
            }
            if (setting.LiveCheck && dock.EmptySinceUtc is { } emptySince)
            {
                await ConfirmPresenceAsync(setting, open, tracking, emptySince, now, cancellationToken);
                continue;
            }
            tracking.Gap = null;
            if (open.LastCaptureUtc is { } last && now - last < (setting.LiveCheck ? await LiveIntervalAsync(open.Id, cancellationToken) : Interval))
            {
                if ((tracking.Recent.Count == 0 || now - tracking.Recent[^1].AtUtc >= MomentInterval) && await SnapshotAsync(setting, tracking, cancellationToken) is { } recent)
                    Remember(tracking, new StayPhotoRuntime.Moment(now, recent));
                continue;
            }
            try
            {
                var bytes = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
                var name = StayPhotoStore.RelativeName(setting.DockCode, open.Id, now);
                await _store.WriteAsync(name, bytes, cancellationToken);
                _db.StayPhotos.Add(new StayPhoto { StayPhotoSetId = open.Id, Kind = StayPhotoKind.Pending, CapturedAtUtc = now, FileName = name, Bytes = bytes.Length });
                Remember(tracking, new StayPhotoRuntime.Moment(now, bytes, Stored: true));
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

    /// <summary>
    /// A câmera acabou de deixar de detectar o caminhão: guarda a última foto de antes e a primeira de depois. A situação da doca chega até 15 s
    /// atrasada, e por isso as duas costumam já estar na memória. Cada queda guarda as suas, e a finalização descarta as que não forem da saída.
    /// </summary>
    private async Task CaptureDepartureAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.Tracking tracking, DateTime leftAt, DateTime now,
        CancellationToken cancellationToken)
    {
        if (tracking.Recent.LastOrDefault(m => m.AtUtc <= leftAt) is { Stored: false } before)
            await SaveMomentAsync(setting, open, tracking, StayPhotoKind.LastSeen, before, cancellationToken);
        var after = tracking.Recent.FirstOrDefault(m => m.AtUtc > leftAt);
        // Depois de um reinício ou de uma falha, a vaga já pode estar vazia há tempo.
        if (after is null && now - leftAt <= MomentReach && await SnapshotAsync(setting, tracking, cancellationToken) is { } bytes)
            after = new StayPhotoRuntime.Moment(now, bytes);
        if (after is not null)
            await SaveMomentAsync(setting, open, tracking, StayPhotoKind.Leaving, after, cancellationToken);
    }

    private static void Remember(StayPhotoRuntime.Tracking tracking, StayPhotoRuntime.Moment moment)
    {
        tracking.Recent.Add(moment);
        if (tracking.Recent.Count > 5)
            tracking.Recent.RemoveAt(0);
    }

    /// <summary>Foto que não vai para o disco; nula se a câmera falhar.</summary>
    private async Task<byte[]?> SnapshotAsync(DockPhotoSetting setting, StayPhotoRuntime.Tracking tracking, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
            tracking.Failures = 0;
            tracking.LastError = null;
            tracking.NextAttemptUtc = null;
            return bytes;
        }
        catch (StayPhotoException ex)
        {
            Fail(setting.DockCode, tracking, ex);
            return null;
        }
    }

    /// <summary>
    /// Grava uma foto de <see cref="Moments"/>. As das quedas dos últimos minutos ficam todas, e a finalização escolhe pela saída registrada: na D05,
    /// em 24/12/2026, um relance de 1 s às 05:47:08 trocou a foto do caminhão, que saiu às 05:46:19, por uma da vaga vazia.
    /// </summary>
    private async Task SaveMomentAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.Tracking tracking, StayPhotoKind kind,
        StayPhotoRuntime.Moment moment, CancellationToken cancellationToken)
    {
        // 1 ms a mais: a mesma foto, ou outra do mesmo ciclo, pode estar gravada na permanência, e o nome do arquivo vem do horário.
        var at = moment.AtUtc.AddMilliseconds(1);
        var name = StayPhotoStore.RelativeName(setting.DockCode, open.Id, at);
        try
        {
            await _store.WriteAsync(name, moment.Bytes, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(setting.DockCode, tracking, new StayPhotoException($"Não foi possível gravar a foto em {_store.Root}: {ex.Message}", ex));
            return;
        }
        var keepFrom = at - MomentHistory;
        foreach (var older in await _db.StayPhotos.Where(p => p.StayPhotoSetId == open.Id && p.Kind == kind
                     && (p.CapturedAtUtc < keepFrom || p.FileName == name)).ToListAsync(cancellationToken))
        {
            if (older.FileName != name)
                _store.Delete(older.FileName);
            _db.StayPhotos.Remove(older);
        }
        _db.StayPhotos.Add(new StayPhoto { StayPhotoSetId = open.Id, Kind = kind, CapturedAtUtc = at, FileName = name, Bytes = moment.Bytes.Length });
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Fotos do caminhão entrando e saindo. Não entram em nenhuma comparação: a vaga pode estar vazia ou o caminhão em movimento.</summary>
    private static readonly StayPhotoKind[] Moments = { StayPhotoKind.Arriving, StayPhotoKind.LastSeen, StayPhotoKind.Leaving };

    /// <summary>Até quanto depois da detecção, ou do fim dela, a foto ainda pode mostrar o caminhão entrando ou saindo.</summary>
    private static readonly TimeSpan MomentReach = TimeSpan.FromSeconds(30);

    /// <summary>Por quanto tempo ficam as fotos de cada queda, até se saber qual delas foi a saída.</summary>
    private static readonly TimeSpan MomentHistory = TimeSpan.FromMinutes(10);

    /// <summary>Uma foto na memória a cada ciclo (5 s).</summary>
    private static readonly TimeSpan MomentInterval = TimeSpan.FromSeconds(4);

    /// <summary>
    /// A conferência ao vivo precisa de duas fotos do caminhão parado: no começo da permanência as fotos saem mais juntas.
    /// </summary>
    private async Task<TimeSpan> LiveIntervalAsync(int setId, CancellationToken cancellationToken)
    {
        var early = TimeSpan.FromSeconds(20);
        return Interval > early && await _db.StayPhotos.CountAsync(p => p.StayPhotoSetId == setId && !Moments.Contains(p.Kind), cancellationToken) < 4 ? early : Interval;
    }

    /// <summary>
    /// A câmera deixou de detectar o caminhão: tira uma foto e, se ela mostra o mesmo caminhão, grava a confirmação, que mantém a doca ocupada
    /// no cálculo das permanências (sinalizador, overlay, painel e histórico). Uma foto diferente não encerra nada: vale a tolerância de sempre.
    /// </summary>
    private async Task ConfirmPresenceAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.Tracking tracking, DateTime emptySince, DateTime now,
        CancellationToken cancellationToken)
    {
        // Com o Claude confirmando o caminhão nesta queda, a conferência vai além do limite comum: caixas ou uma empilhadeira na frente da cabine
        // podem tapar o caminhão por muito tempo (D05 em 30/12/2026: 46 min sem detecção, de 13:42:16 a 14:28:42, e saída falsa às 13:42:15).
        var maxMinutes = tracking.Gap is { AiConfirmedUtc: not null } confirmed && confirmed.EmptySinceUtc == emptySince && _settings.LiveCheckAiMaxMinutes > 0
            ? Math.Max(_settings.LiveCheckAiMaxMinutes, _settings.LiveCheckMaxMinutes) : _settings.LiveCheckMaxMinutes;
        if (now - emptySince > TimeSpan.FromMinutes(Math.Max(1, maxMinutes)))
            return;
        var region = await RegionAsync(setting.DockCode, cancellationToken);
        if (tracking.Gap is not { } gap || gap.EmptySinceUtc != emptySince)
        {
            // Um relance encerra a queda antes de a resposta do Claude chegar: a pergunta continua valendo, com o horário da foto dela. Sem isso, a
            // "vaga vazia" só vinha depois dos relances e não os tirava da permanência (D05 em 28/12/2026: saída às 00:35:16, relances de uma máquina
            // de limpeza até 00:35:56 e a resposta só às 00:36:27).
            var pending = tracking.Gap?.Question;
            tracking.Gap = gap = new StayPhotoRuntime.LiveGap(emptySince, await ParkedReferenceAsync(open, emptySince, region, cancellationToken));
            if (pending is { } question && now - question.AtUtc <= TimeSpan.FromMinutes(5))
                gap.Question = question;
        }
        await ReadAnswerAsync(setting, open, gap, cancellationToken);
        if (gap.Released || gap.LastCheckUtc is { } last && now - last < TimeSpan.FromSeconds(Math.Max(2, _settings.LiveCheckIntervalSeconds) - 1))
            return;
        if (gap.Reference is not null && !gap.ReferenceTrusted && !await CheckReferenceAsync(setting, open, tracking, gap, region, cancellationToken))
            return;
        if (gap.Reference is null)
        {
            // Sem foto confiável do caminhão parado de antes da queda, não há com o que comparar: pergunta ao Claude se há caminhão na vaga, numa foto
            // só. "Caminhão na vaga" confirma e faz dessa foto a referência; "vaga vazia" encerra a queda. Até a 1.0.41 a queda não era conferida, e a
            // doca liberava na tolerância (D05 em 30/12/2026, 13:42:16, com caixas na frente da cabine).
            if (!setting.AiCheck || gap.AiClosed || gap.Question is not null || now - emptySince < TimeSpan.FromSeconds(15))
                return;
            gap.LastCheckUtc = now;
            try
            {
                var photo = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
                tracking.Failures = 0;
                tracking.LastError = null;
                tracking.NextAttemptUtc = null;
                if (await AskBayAsync(photo, region, cancellationToken) is { } bay)
                    gap.Question = (bay.Answer, photo, now, 0);
            }
            catch (StayPhotoException ex)
            {
                Fail(setting.DockCode, tracking, ex);
            }
            return;
        }
        gap.LastCheckUtc = now;
        try
        {
            var bytes = await (await ClientAsync(setting.CameraId, cancellationToken)).SnapshotAsync(_settings.Resolution, _settings.Compression, cancellationToken);
            tracking.Failures = 0;
            tracking.LastError = null;
            tracking.NextAttemptUtc = null;
            var reference = StayPhotoSimilarity.Score(gap.Reference, bytes, region) ?? 0;
            // Só depois de um "mesmo caminhão" do Claude as fotos se comparam também com a que ele confirmou (refeita a cada 2 min, com a foto de antes
            // da queda). Sem isso, cada foto se compara só com o caminhão parado: comparada com a última confirmada, a vaga se esvaziava aos poucos e se
            // confirmava sozinha (D05 em 26/12/2026: caminhão saiu às 07:09:57 e a doca ficou ocupada até 07:24:31, com o Claude dizendo "vaga livre").
            var score = gap.AiConfirmedUtc is not null && gap.LastConfirmed is { } previous
                ? Math.Max(reference, StayPhotoSimilarity.Score(previous, bytes, region) ?? 0) : reference;
            var byAi = gap.AiConfirmedUtc is not null && reference < LiveThreshold;
            if (setting.AiCheck && !gap.AiClosed && gap.Question is null && now - emptySince >= TimeSpan.FromSeconds(15)
                && (score < LiveThreshold || (byAi && now - gap.AiConfirmedUtc >= TimeSpan.FromMinutes(2)))
                && await AskAsync(gap.Reference, bytes, region, cancellationToken) is { } question)
                gap.Question = (question.Answer, bytes, now, score);
            if (score < LiveThreshold)
            {
                if (gap.LeavingPending)
                {
                    gap.LeavingPending = false;
                    await SaveMomentAsync(setting, open, tracking, StayPhotoKind.Leaving, new StayPhotoRuntime.Moment(now, bytes), cancellationToken);
                }
                return;
            }
            await SaveProofAsync(setting, open, gap, bytes, now, score, byAi, cancellationToken);
            // Quedas curtas são rotina; só interessa no log a que teria liberado a doca.
            if (!gap.Logged && now - emptySince > TimeSpan.FromSeconds(45))
            {
                gap.Logged = true;
                _logger.LogInformation("Fotos da doca {Dock}: câmera sem detectar o caminhão desde {Since:o}; a foto confirma que ele continua na vaga (nota {Score:0.00})",
                    setting.DockCode, emptySince, score);
            }
        }
        catch (StayPhotoException ex)
        {
            Fail(setting.DockCode, tracking, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(setting.DockCode, tracking, new StayPhotoException($"Não foi possível gravar a foto em {_store.Root}: {ex.Message}", ex));
        }
    }

    /// <summary>
    /// Com o Claude ligado na doca, a foto de referência só confirma o caminhão pela nota depois de o Claude ver um caminhão nela. Verdadeiro quando a
    /// conferência pode seguir neste ciclo; falso enquanto espera a resposta. "Vaga vazia" ou dúvida tiram a referência: a queda segue como sem
    /// referência (pergunta ao Claude sobre a foto atual).
    /// </summary>
    /// <remarks>
    /// D05 em 31/12/2026: a câmera contou 1 caminhão às 07:27:34 com a vaga vazia e a contagem parou ali. As fotos "do caminhão parado" dessa
    /// permanência eram da vaga vazia; quando a contagem voltou a 0 (08:00:54), cada foto da vaga vazia se pareceu com a referência (notas 0,89 a 0,99)
    /// e 13 confirmações juntaram a permanência falsa ao caminhão que entrou às 08:03:38.
    /// </remarks>
    private async Task<bool> CheckReferenceAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.Tracking tracking, StayPhotoRuntime.LiveGap gap,
        PhotoRegion region, CancellationToken cancellationToken)
    {
        if (!setting.AiCheck)
        {
            gap.ReferenceTrusted = true;
            return true;
        }
        var candidate = gap.Reference!;
        if (tracking.Reference is not { } check || check.SetId != open.Id || !check.Photo.AsSpan().SequenceEqual(candidate))
        {
            // Sem chave ou no limite do dia: vale a regra de antes, só pela nota.
            if (await AskBayAsync(candidate, region, cancellationToken) is not { } question)
            {
                gap.ReferenceTrusted = true;
                return true;
            }
            tracking.Reference = new StayPhotoRuntime.ReferenceCheck(open.Id, candidate, question.Answer);
            return false;
        }
        if (check.Truck is null)
        {
            if (!check.Answer.IsCompleted)
                return false;
            var answer = Note(await check.Answer);
            // Erro (sem internet, sem crédito): não dá para conferir, e vale a regra de antes.
            check.Truck = answer.Error is not null || answer.Verdict == PhotoAiVerdict.TruckInBay;
            _logger.LogInformation("Fotos da doca {Dock}: foto de referência da permanência de {Start:o}, o Claude respondeu {Verdict}: {Reason}",
                setting.DockCode, open.StayStartUtc, answer.Verdict, answer.Reason ?? answer.Error);
        }
        if (check.Truck == true)
            gap.ReferenceTrusted = true;
        else
            gap.Reference = null;
        return true;
    }

    private async Task SaveProofAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.LiveGap gap, byte[] bytes, DateTime at, double score,
        bool byAi, CancellationToken cancellationToken)
    {
        var name = StayPhotoStore.RelativeName(setting.DockCode, open.Id, at);
        await _store.WriteAsync(name, bytes, cancellationToken);
        _db.StayPhotos.Add(new StayPhoto { StayPhotoSetId = open.Id, Kind = StayPhotoKind.Pending, CapturedAtUtc = at, FileName = name, Bytes = bytes.Length });
        _db.DockPresenceProofs.Add(new DockPresenceProof { DockCode = setting.DockCode, AtUtc = at, Score = Math.Round(score, 3), ByAi = byAi });
        open.LastCaptureUtc = open.LastCaptureUtc > at ? open.LastCaptureUtc : at;
        await _db.SaveChangesAsync(cancellationToken);
        gap.LastConfirmed = bytes;
        gap.LeavingPending = true;
    }

    /// <summary>Aplica a resposta do Claude sobre a queda, se já chegou. "Mesmo caminhão" vale como confirmação no horário da foto enviada.</summary>
    private async Task ReadAnswerAsync(DockPhotoSetting setting, StayPhotoSet open, StayPhotoRuntime.LiveGap gap, CancellationToken cancellationToken)
    {
        if (gap.Question is not { Answer.IsCompleted: true } question)
            return;
        gap.Question = null;
        var answer = Note(await question.Answer);
        _logger.LogInformation("Fotos da doca {Dock}: em dúvida desde {Since:o} (nota {Score:0.00}), o Claude respondeu {Verdict}: {Reason}",
            setting.DockCode, gap.EmptySinceUtc, question.Score, answer.Verdict, answer.Reason ?? answer.Error);
        switch (answer.Verdict)
        {
            case PhotoAiVerdict.SameTruck:
            case PhotoAiVerdict.TruckInBay:
                // "Caminhão na vaga" responde à pergunta feita sem referência: a foto confirmada passa a ser a referência da queda.
                if (answer.Verdict == PhotoAiVerdict.TruckInBay && gap.Reference is null)
                {
                    gap.Reference = question.Photo;
                    gap.ReferenceTrusted = true;
                }
                var renewed = gap.AiConfirmedUtc is not null;
                gap.AiConfirmedUtc = question.AtUtc;
                if (renewed)
                    break;
                try
                {
                    await SaveProofAsync(setting, open, gap, question.Photo, question.AtUtc, question.Score, byAi: true, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("Fotos da doca {Dock}: não foi possível gravar a foto confirmada: {Error}", setting.DockCode, ex.Message);
                }
                break;
            case PhotoAiVerdict.Uncertain:
                gap.AiClosed = ++gap.AiUnanswered >= 3;
                break;
            default:
                // Vaga vazia ou outro caminhão: a foto analisada já não mostrava o caminhão. Encerra a conferência desta queda e apaga as confirmações
                // gravadas desde ela. A prova de vaga vazia encerra a permanência no começo da queda (DockStays:VacancyEndsStay), e a doca libera
                // sem esperar a tolerância.
                gap.AiClosed = true;
                gap.Released = true;
                gap.LastConfirmed = null;
                gap.AiConfirmedUtc = null;
                var wrong = await _db.DockPresenceProofs.Where(p => p.DockCode == setting.DockCode && p.AtUtc >= question.AtUtc && p.AtUtc >= gap.EmptySinceUtc)
                    .ToListAsync(cancellationToken);
                _db.DockPresenceProofs.RemoveRange(wrong);
                // Prova de vaga vazia: os relances curtos seguintes (empilhadeira na vaga) deixam de esticar a permanência (D05 em 27/12/2026, 23:28:29),
                // e o caminhão seguinte, mesmo antes da tolerância, é outra permanência (D05 em 31/12/2026, 03:41:19).
                _db.DockVacancyProofs.Add(new DockVacancyProof { DockCode = setting.DockCode, AtUtc = question.AtUtc });
                await _db.SaveChangesAsync(cancellationToken);
                if (wrong.Count > 0)
                    _logger.LogInformation("Fotos da doca {Dock}: {Count} confirmação(ões) desde {At:o} apagada(s) pela resposta do Claude", setting.DockCode, wrong.Count, question.AtUtc);
                break;
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Now, Helpers.BrazilTime.SaoPaulo));

    private PhotoAiAnswer Note(PhotoAiAnswer answer)
    {
        _runtime.AiLastError = answer.Error;
        if (answer.Error is null)
            _runtime.AiLastAnswerUtc = Now;
        return answer;
    }

    private sealed record AiQuestion(Task<PhotoAiAnswer> Answer);

    /// <summary>
    /// Começa uma consulta ao Claude, sem esperar a resposta: o ciclo das fotos atende todas as docas e não pode parar por uma. Nulo sem chave ou
    /// no limite do dia.
    /// </summary>
    private Task<AiQuestion?> AskAsync(byte[] reference, byte[] current, PhotoRegion region, CancellationToken cancellationToken) =>
        AskAsync((ai, key) => ai.CompareAsync(key, reference, current, region), cancellationToken);

    /// <summary>Como <see cref="AskAsync(byte[], byte[], PhotoRegion, CancellationToken)"/>, perguntando só se há caminhão na vaga da foto.</summary>
    private Task<AiQuestion?> AskBayAsync(byte[] photo, PhotoRegion region, CancellationToken cancellationToken) =>
        AskAsync((ai, key) => ai.CheckBayAsync(key, photo, region), cancellationToken);

    private async Task<AiQuestion?> AskAsync(Func<IPhotoAi, string, Task<PhotoAiAnswer>> ask, CancellationToken cancellationToken)
    {
        if (await _db.PhotoAiKeys.AsNoTracking().Select(k => k.ProtectedApiKey).FirstOrDefaultAsync(cancellationToken) is not { } sealedKey)
            return null;
        string key;
        try
        {
            key = Encoding.UTF8.GetString(_protector.Unprotect(sealedKey));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _runtime.AiLastError = "Não foi possível ler a chave da API gravada; cadastre-a de novo.";
            return null;
        }
        if (!_runtime.TryUseAi(Today, _settings.AiMaxCallsPerDay))
        {
            _runtime.AiLastError = $"Limite de {_settings.AiMaxCallsPerDay} consultas por dia atingido; volta amanhã.";
            return null;
        }
        return new AiQuestion(Task.Run(() => ask(_ai, key), CancellationToken.None));
    }

    /// <inheritdoc />
    public async Task<PhotoOverview> SetAiKeyAsync(string? apiKey, CancellationToken cancellationToken = default)
    {
        var key = apiKey?.Trim();
        if (!string.IsNullOrEmpty(key) && await _ai.CheckKeyAsync(key, cancellationToken) is { } problem)
            throw new ArgumentException($"A chave não foi gravada. {problem}");
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            _db.PhotoAiKeys.RemoveRange(await _db.PhotoAiKeys.ToListAsync(cancellationToken));
            if (!string.IsNullOrEmpty(key))
                _db.PhotoAiKeys.Add(new PhotoAiKey { ProtectedApiKey = _protector.Protect(Encoding.UTF8.GetBytes(key)), UpdatedAtUtc = Now });
            else
                foreach (var setting in await _db.DockPhotoSettings.Where(s => s.AiCheck).ToListAsync(cancellationToken))
                    setting.AiCheck = false;
            await _db.SaveChangesAsync(cancellationToken);
            _runtime.AiLastError = null;
        }
        finally
        {
            _runtime.Gate.Release();
        }
        _logger.LogInformation("Fotos: chave da API do Claude {Action}", string.IsNullOrEmpty(key) ? "removida; consulta desligada em todas as docas" : "gravada");
        return await GetAsync(cancellationToken);
    }

    /// <summary>
    /// Aplica as respostas do Claude sobre permanências encerradas: "mesmo caminhão" marca (e junta, com a junção automática ligada); outro caminhão
    /// ou vaga vazia tira a marcação. Uma decisão já tomada pelo administrador não muda.
    /// </summary>
    private async Task ApplyReviewsAsync(CancellationToken cancellationToken)
    {
        foreach (var (setId, review) in _runtime.Reviews.Where(r => r.Value.Answer.IsCompleted).ToList())
        {
            _runtime.Reviews.TryRemove(setId, out _);
            var answer = Note(await review.Answer);
            var set = await _db.StayPhotoSets.FirstOrDefaultAsync(s => s.Id == setId, cancellationToken);
            if (set is null)
                continue;
            _logger.LogInformation("Fotos da doca {Dock}: permanência de {Start:o} e a anterior (nota {Score:0.00}), o Claude respondeu {Verdict}: {Reason}",
                set.DockCode, set.StayStartUtc, review.Score, answer.Verdict, answer.Reason ?? answer.Error);
            if (answer.Error is not null)
                continue;
            set.AiVerdict = answer.Verdict.ToString();
            set.AiReason = answer.Reason;
            if (set.Decision == StayDecision.None && answer.Verdict == PhotoAiVerdict.SameTruck)
            {
                set.SameTruckSetId = review.PreviousSetId;
                set.SameTruckScore = Math.Round(review.Score, 3);
                set.PreviousEndUtc = review.PreviousEndUtc;
                if (await _db.DockPhotoSettings.AnyAsync(d => d.DockCode == set.DockCode && d.AutoJoin && d.AiCheck, cancellationToken))
                    JoinAutomatically(set);
            }
            else if (set.Decision == StayDecision.None && answer.Verdict is PhotoAiVerdict.DifferentTruck or PhotoAiVerdict.EmptyBay)
            {
                set.SameTruckSetId = null;
                set.SameTruckScore = null;
                set.PreviousEndUtc = null;
            }
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private void JoinAutomatically(StayPhotoSet set)
    {
        set.Decision = StayDecision.Joined;
        set.DecisionAutomatic = true;
        set.DecidedAtUtc = Now;
        set.DecisionPending = true;
    }

    private double LiveThreshold => Math.Clamp(_settings.LiveCheckThreshold, 0.75, 0.99);

    /// <summary>
    /// Foto do caminhão parado, para comparar durante a queda: a mais recente tirada com o caminhão detectado (ou confirmada pelo Claude) que seja
    /// parecida com outra tirada pelo menos 15 s antes dela e com o caminhão parado do começo da permanência. Uma foto do caminhão saindo, com a
    /// vaga quase vazia, não tem par e não serve: se servisse, a vaga vazia seria confundida com o caminhão.
    /// </summary>
    private async Task<byte[]?> ParkedReferenceAsync(StayPhotoSet open, DateTime emptySince, PhotoRegion region, CancellationToken cancellationToken)
    {
        var photos = await _db.StayPhotos.AsNoTracking().Where(p => p.StayPhotoSetId == open.Id && !Moments.Contains(p.Kind) && p.CapturedAtUtc < emptySince)
            .OrderByDescending(p => p.CapturedAtUtc).Take(30).Select(p => new { p.FileName, p.CapturedAtUtc }).ToListAsync(cancellationToken);
        if (photos.Count < 2)
            return null;
        var oldest = photos[^1].CapturedAtUtc;
        // Só as confirmações do Claude servem: uma confirmação pela nota pode ser da vaga vazia, e duas fotos da vaga vazia são parecidas entre si.
        var proofs = (await _db.DockPresenceProofs.AsNoTracking().Where(p => p.DockCode == open.DockCode && p.AtUtc >= oldest && p.ByAi)
            .Select(p => p.AtUtc).ToListAsync(cancellationToken)).ToHashSet();
        var counts = (await _stays.LoadSamplesAsync(new DockStayQuery(null, open.DockCode, open.StayStartUtc.AddMinutes(-1), emptySince.AddMinutes(1)),
                cancellationToken: cancellationToken))
            .Select(d => d.Samples.Where(s => s.Count is not null).OrderBy(s => s.TimeUtc).ToList()).ToList();
        bool Detected(DateTime at) => counts.Any(samples =>
            samples.Where(s => s.TimeUtc <= at).GroupBy(s => s.ScenarioKey).Any(g => g.Last().Count > 0));
        byte[]? Read(string name) => _store.FullPath(name) is { } full && File.Exists(full) ? File.ReadAllBytes(full) : null;

        // Âncora: o caminhão parado no começo desta permanência (o primeiro par de fotos parecidas com detecção). A referência precisa se parecer com
        // ela: a câmera também conta caminhões passando perto da vaga, e uma foto "com detecção" pode ser da vaga já vazia. Foi o caso da D05 em
        // 27/12/2026: caminhão fora da vaga por volta de 06:52:16, referência da vaga vazia e saída registrada às 06:52:56 (vazia × parado: 0,61).
        var first = await _db.StayPhotos.AsNoTracking().Where(p => p.StayPhotoSetId == open.Id && !Moments.Contains(p.Kind) && p.CapturedAtUtc < emptySince)
            .OrderBy(p => p.CapturedAtUtc).Take(8).Select(p => new { p.FileName, p.CapturedAtUtc }).ToListAsync(cancellationToken);
        var early = first.Where(p => Detected(p.CapturedAtUtc)).Select(p => (p.CapturedAtUtc, Bytes: Read(p.FileName))).Where(p => p.Bytes is not null).ToList();
        byte[]? anchor = null;
        for (var i = 0; i < early.Count && anchor is null; i++)
            for (var j = i + 1; j < early.Count; j++)
                if (early[j].CapturedAtUtc - early[i].CapturedAtUtc >= TimeSpan.FromSeconds(15)
                    && StayPhotoSimilarity.Score(early[i].Bytes!, early[j].Bytes!, region) >= LiveThreshold)
                {
                    anchor = early[j].Bytes;
                    break;
                }
        if (anchor is null)
            return null;
        var sameTruck = Math.Clamp(_settings.SimilarityThreshold, 0.05, 0.99);

        var good = photos.Where(p => proofs.Contains(p.CapturedAtUtc) || Detected(p.CapturedAtUtc)).Take(8)
            .Select(p => (p.CapturedAtUtc, Bytes: Read(p.FileName))).Where(p => p.Bytes is not null).ToList();
        for (var i = 0; i < good.Count; i++)
        {
            if (StayPhotoSimilarity.Score(anchor, good[i].Bytes!, region) is not { } likeAnchor || likeAnchor < sameTruck)
                continue;
            for (var j = i + 1; j < good.Count; j++)
                if (good[i].CapturedAtUtc - good[j].CapturedAtUtc >= TimeSpan.FromSeconds(15)
                    && StayPhotoSimilarity.Score(good[i].Bytes!, good[j].Bytes!, region) >= LiveThreshold)
                    return good[i].Bytes;
        }
        return null;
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
        // As fotos do caminhão entrando e saindo ficam à parte: não são prova de que ele estava na vaga.
        var moments = set.Photos.Where(p => Moments.Contains(p.Kind)).OrderBy(p => p.CapturedAtUtc).ToList();
        foreach (var photo in moments)
            set.Photos.Remove(photo);
        void Discard(StayPhoto photo)
        {
            _store.Delete(photo.FileName);
            _db.StayPhotos.Remove(photo);
        }
        if (set.Photos.Count == 0)
        {
            moments.ForEach(Discard);
            _db.StayPhotoSets.Remove(set);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        DockStay? stay = null;
        IReadOnlyList<StaySuspicion> suspicions = Array.Empty<StaySuspicion>();
        IReadOnlyList<(StaySwap Swap, StayPhotoRuntime.SwapReview Review)> questions = Array.Empty<(StaySwap, StayPhotoRuntime.SwapReview)>();
        if (analyze)
        {
            // Com o instante atual: sem ele, um relance depois da saída ainda não conta como isolado e empurra o fim da permanência.
            var until = (set.ClosedAtUtc ?? now).AddSeconds(30);
            var report = await _stays.ComputeAsync(new DockStayQuery(null, set.DockCode, set.StayStartUtc.AddMinutes(-15), until,
                AsOfUtc: now < until ? now : until), cancellationToken);
            // Presença com menos de 1 min não é permanência: sem esta checagem, as fotos dela iam para a permanência seguinte
            // (D05 em 23/12/2026, 03:12 e 04:32). Uma permanência que começa depois da última foto não é a das fotos.
            var lastPhoto = set.Photos.Max(p => p.CapturedAtUtc);
            stay = report.Stays.Where(s => string.Equals(s.DockCode, set.DockCode, StringComparison.OrdinalIgnoreCase) && s.StartUtc <= lastPhoto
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
            (suspicions, questions) = await CheckMomentsAsync(set, suspicions, start, end, cancellationToken);
        }

        var choices = StayPhotoAnalyzer.Choose(set.Photos.Select(p => new PhotoMoment(p.Id, p.CapturedAtUtc)), start, end, suspicions)
            .ToDictionary(c => c.Id);
        // A de entrada costuma mostrar o caminhão ainda chegando; esta mostra ele parado.
        var entry = set.Photos.FirstOrDefault(p => choices.TryGetValue(p.Id, out var c) && c.Kind == StayPhotoKind.Entry);
        if (entry is not null && moments.All(p => p.Kind != StayPhotoKind.Arriving) && set.Photos.OrderBy(p => p.CapturedAtUtc)
                .FirstOrDefault(p => p.CapturedAtUtc >= entry.CapturedAtUtc.AddSeconds(15) && p.CapturedAtUtc <= end) is { } parked && !choices.ContainsKey(parked.Id))
            choices[parked.Id] = new PhotoChoice(parked.Id, StayPhotoKind.Parked, "Parado");
        foreach (var photo in set.Photos.ToList())
        {
            if (choices.TryGetValue(photo.Id, out var choice))
            {
                photo.Kind = choice.Kind;
                photo.Note = choice.Note.Length > 300 ? choice.Note[..300] : choice.Note;
                continue;
            }
            Discard(photo);
            set.Photos.Remove(photo);
        }
        if (set.Photos.Count == 0)
        {
            // Todas as fotos foram tiradas depois da saída: não mostram o caminhão.
            moments.ForEach(Discard);
            _db.StayPhotoSets.Remove(set);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        var lastKept = set.Photos.Max(p => p.CapturedAtUtc);
        var reach = MomentReach.Add(TimeSpan.FromSeconds(1));
        // Uma de cada: a última antes da saída e a primeira depois dela; sem foto depois, a mais perto.
        var lastSeen = moments.LastOrDefault(p => p.Kind == StayPhotoKind.LastSeen && p.CapturedAtUtc > lastKept && p.CapturedAtUtc <= end.AddMilliseconds(1));
        var leaving = moments.Where(p => p.Kind == StayPhotoKind.Leaving && (p.CapturedAtUtc - end).Duration() <= reach).ToList();
        var left = leaving.FirstOrDefault(p => p.CapturedAtUtc >= end) ?? leaving.LastOrDefault();
        foreach (var photo in moments)
        {
            var valid = photo.Kind == StayPhotoKind.Arriving ? (photo.CapturedAtUtc - start).Duration() <= reach : photo == lastSeen || photo == left;
            if (!valid)
            {
                Discard(photo);
                continue;
            }
            photo.Note = photo.Kind switch { StayPhotoKind.Arriving => "Entrando", StayPhotoKind.LastSeen => "Antes de sair", _ => "Saindo" };
            set.Photos.Add(photo);
        }

        set.StayStartUtc = start;
        set.StayEndUtc = end;
        set.StayCameraId = stay?.CameraId;
        set.DurationSeconds = stay?.DurationSeconds ?? (end - start).TotalSeconds;
        set.Level = stay?.Level;
        set.Suspect = suspicions.Count > 0;
        set.Reasons = suspicions.Count == 0 ? null : string.Join('\n', suspicions.Select(s => s.Describe()));
        if (set.Reasons?.Length > 2000)
            set.Reasons = set.Reasons[..2000];
        set.FinalizedAtUtc = now;
        set.SwapsChecked = true;
        set.UploadPending = stay is not null && await _db.DockPhotoSettings.AnyAsync(d => d.DockCode == set.DockCode && d.CloudUpload, cancellationToken);
        if (stay is not null)
            await MarkAsync(set, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        foreach (var (swap, review) in questions)
            _runtime.SwapReviews[swap.Id] = review;
        _logger.LogInformation("Fotos da doca {Dock}: permanência de {Start:o} com {Photos} foto(s) guardada(s){Suspect}{Marks}",
            set.DockCode, start, set.Photos.Count, set.Suspect ? $", {suspicions.Count} momento(s) suspeito(s)" : string.Empty,
            (set.SameTruckScore is { } same ? $", provável mesmo caminhão da anterior (nota {same:0.00})" : string.Empty)
            + (set.AlreadySinceUtc is { } since ? $", caminhão já estava na doca às {since:o}" : string.Empty)
            + (set.DecisionAutomatic ? ", tempos juntados automaticamente" : string.Empty)
            + string.Concat(set.Swaps.Where(w => w.State == StaySwapState.Split)
                .Select(w => $", outro caminhão a partir de {w.ToUtc:o} (cor {w.ColorScore:0.00}): permanência separada")));
        if (set.DecisionPending || set.Swaps.Any(w => w.Pending))
            await SyncPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Confere pelas fotos cada momento suspeito. Com o mesmo caminhão antes e depois, não é troca. Nos vazios longos, compara o caminhão parado dos
    /// dois lados: cor bem diferente separa a permanência; em dúvida, pergunta ao Claude, se ligado na doca; o resto fica para o administrador.
    /// </summary>
    private async Task<(IReadOnlyList<StaySuspicion>, IReadOnlyList<(StaySwap, StayPhotoRuntime.SwapReview)>)> CheckMomentsAsync(StayPhotoSet set,
        IReadOnlyList<StaySuspicion> found, DateTime start, DateTime end, CancellationToken cancellationToken)
    {
        var region = await RegionAsync(set.DockCode, cancellationToken);
        var aiCheck = await _db.DockPhotoSettings.AnyAsync(d => d.DockCode == set.DockCode && d.AiCheck, cancellationToken);
        var ordered = set.Photos.Where(p => p.CapturedAtUtc <= end).OrderBy(p => p.CapturedAtUtc).ToList();
        var bytes = new Dictionary<long, byte[]?>();
        byte[]? Read(StayPhoto photo)
        {
            if (!bytes.TryGetValue(photo.Id, out var data))
                bytes[photo.Id] = data = _store.FullPath(photo.FileName) is { } path && File.Exists(path) ? File.ReadAllBytes(path) : null;
            return data;
        }

        // A foto mais perto do vazio que tem outra parecida, 15 s ou mais distante, do mesmo lado: o caminhão parado, e não entrando ou saindo.
        StayPhoto? Parked(IEnumerable<StayPhoto> nearestFirst)
        {
            var side = nearestFirst.Take(6).Where(p => Read(p) is not null).ToList();
            for (var i = 0; i < side.Count; i++)
                for (var j = i + 1; j < side.Count; j++)
                    if ((side[i].CapturedAtUtc - side[j].CapturedAtUtc).Duration() >= TimeSpan.FromSeconds(15)
                        && StayPhotoSimilarity.Score(Read(side[i])!, Read(side[j])!, region) >= LiveThreshold
                        && StayPhotoSimilarity.ColorScore(Read(side[i])!, Read(side[j])!, region) >= _settings.SwapColorThreshold)
                        return side[i];
            return null;
        }

        var gaps = await ExactGapsAsync(set.DockCode, found, cancellationToken);
        var kept = new List<StaySuspicion>();
        var questions = new List<(StaySwap, StayPhotoRuntime.SwapReview)>();
        for (var i = 0; i < found.Count; i++)
        {
            var moment = found[i];
            if (gaps[i] is not { } gap)
            {
                var last = ordered.LastOrDefault(p => p.CapturedAtUtc <= moment.FromUtc);
                var next = ordered.FirstOrDefault(p => p.CapturedAtUtc >= moment.ToUtc);
                if (last is null || next is null || !(ScoreFiles(last.FileName, next.FileName, region) >= Threshold))
                    kept.Add(moment);
                continue;
            }

            var from = gaps.Take(i).Where(g => g is not null).Select(g => g!.Value.To).DefaultIfEmpty(start).Max();
            var to = gaps.Skip(i + 1).Where(g => g is not null).Select(g => g!.Value.From).DefaultIfEmpty(end).Min();
            var earlier = ordered.Where(p => p.CapturedAtUtc >= from && p.CapturedAtUtc <= gap.From).Reverse().ToList();
            var later = ordered.Where(p => p.CapturedAtUtc >= gap.To && p.CapturedAtUtc <= to).ToList();
            var parkedBefore = Parked(earlier);
            var parkedAfter = Parked(later);
            var before = parkedBefore ?? earlier.FirstOrDefault();
            var after = parkedAfter ?? later.FirstOrDefault();
            var score = before is null || after is null ? null : ScoreFiles(before.FileName, after.FileName, region);
            var swap = new StaySwap { Set = set, FromUtc = gap.From, ToUtc = gap.To, Reason = moment.Describe(), BeforePhotoId = before?.Id, AfterPhotoId = after?.Id };
            Task<PhotoAiAnswer>? answer = null;
            var firstPiece = false;
            if (parkedBefore is not null && parkedAfter is not null && score is not null)
            {
                var color = StayPhotoSimilarity.ColorScore(Read(parkedBefore)!, Read(parkedAfter)!, region);
                swap.ColorScore = color is { } c ? Math.Round(c, 3) : null;
                if (color < _settings.SwapColorThreshold && score < Threshold)
                    await SetSwapStateAsync(swap, StaySwapState.Split, automatic: true, cancellationToken);
                else if (aiCheck && score < LiveThreshold)
                    answer = (await AskAsync(Read(parkedBefore)!, Read(parkedAfter)!, region, cancellationToken))?.Answer;
            }
            else if (aiCheck && parkedBefore is null && before is not null && from == start && _settings.FalseStartMaxSeconds > 0
                     && (gap.From - start).TotalSeconds <= _settings.FalseStartMaxSeconds)
            {
                // Começo sem caminhão parado na foto: pode ser uma empilhadeira contada como caminhão (D05 em 24/12/2026, 02:47, e em 29/12/2026,
                // 06:10). Pela foto, e não pelo tempo: em 23/12/2026, 15:34:57, a detecção curta era o caminhão entrando.
                answer = (await AskBayAsync(Read(before)!, region, cancellationToken))?.Answer;
                firstPiece = answer is not null;
            }
            if (score >= Threshold && answer is null)
                continue;
            set.Swaps.Add(swap);
            if (answer is not null)
                questions.Add((swap, new StayPhotoRuntime.SwapReview(answer, firstPiece)));
            kept.Add(moment with { BeforePhotoId = before?.Id, AfterPhotoId = after?.Id });
        }
        return (kept, questions);
    }

    /// <summary>
    /// Início e fim do maior vazio de cada momento; nulo quando o momento não tem vazio longo. Uma foto que confirmou o caminhão no meio do vazio
    /// (conferência ao vivo) adia o início: até ali, o primeiro caminhão ainda estava na vaga.
    /// </summary>
    private async Task<IReadOnlyList<(DateTime From, DateTime To)?>> ExactGapsAsync(string dockCode, IReadOnlyList<StaySuspicion> moments,
        CancellationToken cancellationToken)
    {
        var gaps = new List<(DateTime From, DateTime To)?>();
        foreach (var moment in moments)
        {
            if (moment is not { GapFromUtc: { } from, GapToUtc: { } to })
            {
                gaps.Add(null);
                continue;
            }
            var proof = await _db.DockPresenceProofs.AsNoTracking().Where(p => p.DockCode == dockCode && p.AtUtc > from && p.AtUtc < to)
                .MaxAsync(p => (DateTime?)p.AtUtc, cancellationToken);
            if (proof is { } seen)
                from = seen;
            gaps.Add((to - from).TotalSeconds >= Math.Max(1, _settings.SuspectGapSeconds) ? (from, to) : null);
        }
        return gaps;
    }

    /// <summary>Aplica as respostas do Claude sobre possíveis trocas: outro caminhão separa, o mesmo tira a marcação, e na dúvida fica para o administrador.</summary>
    private async Task ApplySwapReviewsAsync(CancellationToken cancellationToken)
    {
        foreach (var (swapId, review) in _runtime.SwapReviews.Where(r => r.Value.Answer.IsCompleted).ToList())
        {
            _runtime.SwapReviews.TryRemove(swapId, out _);
            var answer = Note(await review.Answer);
            var swap = await _db.StaySwaps.Include(w => w.Set).ThenInclude(s => s!.Swaps).FirstOrDefaultAsync(w => w.Id == swapId, cancellationToken);
            if (swap?.Set is not { } set)
                continue;
            if (review.FirstPiece)
                _logger.LogInformation("Fotos da doca {Dock}: começo da permanência até o vazio de {From:o} a {To:o}, o Claude respondeu {Verdict} sobre a foto: {Reason}",
                    set.DockCode, swap.FromUtc, swap.ToUtc, answer.Verdict, answer.Reason ?? answer.Error);
            else
                _logger.LogInformation("Fotos da doca {Dock}: vazio de {From:o} a {To:o} (cor {Color:0.00}), o Claude respondeu {Verdict}: {Reason}",
                    set.DockCode, swap.FromUtc, swap.ToUtc, swap.ColorScore, answer.Verdict, answer.Reason ?? answer.Error);
            if (answer.Error is not null)
                continue;
            swap.AiVerdict = answer.Verdict.ToString();
            swap.AiReason = answer.Reason;
            if (review.FirstPiece)
            {
                // Sem caminhão antes do vazio: separando, o trecho do começo fica como "Não é caminhão" pelo tempo mínimo, e a entrada passa
                // para o fim do vazio. Com caminhão ou em dúvida, fica para o administrador.
                if (swap.State == StaySwapState.Open && answer.Verdict == PhotoAiVerdict.EmptyBay)
                    await SetSwapStateAsync(swap, StaySwapState.Split, automatic: true, cancellationToken);
            }
            else if (swap.State == StaySwapState.Open && answer.Verdict == PhotoAiVerdict.DifferentTruck)
                await SetSwapStateAsync(swap, StaySwapState.Split, automatic: true, cancellationToken);
            else if (swap.State == StaySwapState.Open && answer.Verdict == PhotoAiVerdict.SameTruck)
            {
                var reasons = (set.Reasons ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(r => r != swap.Reason).ToList();
                set.Reasons = reasons.Count == 0 ? null : string.Join('\n', reasons);
                set.Suspect = reasons.Count > 0;
                set.Swaps.Remove(swap);
                _db.StaySwaps.Remove(swap);
            }
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Permanências marcadas antes da 1.0.34: acha o vazio exato, para o administrador poder separar. Nunca separa sozinho, porque das fotos do
    /// caminhão parado só ficou uma de cada lado.
    /// </summary>
    private async Task FindOlderSwapsAsync(CancellationToken cancellationToken)
    {
        var sets = await _db.StayPhotoSets.Include(s => s.Photos).Include(s => s.Swaps)
            .Where(s => !s.SwapsChecked && s.Suspect && s.FinalizedAtUtc != null && s.Level != null && s.StayEndUtc != null)
            .OrderByDescending(s => s.StayStartUtc).Take(3).ToListAsync(cancellationToken);
        foreach (var set in sets)
        {
            var end = set.StayEndUtc!.Value;
            var samples = (await _stays.LoadSamplesAsync(new DockStayQuery(set.StayCameraId, set.DockCode, set.StayStartUtc, end.AddSeconds(1)),
                cancellationToken: cancellationToken)).SelectMany(d => d.Samples);
            var reasons = (set.Reasons ?? string.Empty).Split('\n');
            var moments = StayPhotoAnalyzer.FindSuspicions(samples, set.StayStartUtc, end, _settings).Where(m => reasons.Contains(m.Describe())).ToList();
            var gaps = await ExactGapsAsync(set.DockCode, moments, cancellationToken);
            var photos = set.Photos.Where(p => !Moments.Contains(p.Kind)).OrderBy(p => p.CapturedAtUtc).ToList();
            for (var i = 0; i < moments.Count; i++)
                if (gaps[i] is { } gap)
                    set.Swaps.Add(new StaySwap
                    {
                        FromUtc = gap.From, ToUtc = gap.To, Reason = moments[i].Describe(),
                        BeforePhotoId = photos.LastOrDefault(p => p.CapturedAtUtc <= gap.From)?.Id,
                        AfterPhotoId = photos.FirstOrDefault(p => p.CapturedAtUtc >= gap.To)?.Id,
                    });
            set.SwapsChecked = true;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private double Threshold => Math.Clamp(_settings.SimilarityThreshold, 0.05, 0.99);

    private async Task<PhotoRegion> RegionAsync(string dockCode, CancellationToken cancellationToken)
    {
        var setting = await _db.DockPhotoSettings.AsNoTracking().FirstOrDefaultAsync(d => d.DockCode == dockCode, cancellationToken);
        return PhotoRegion.From(setting?.RegionX, setting?.RegionY, setting?.RegionWidth, setting?.RegionHeight) ?? PhotoRegion.Default;
    }

    /// <summary>Nota entre duas fotos guardadas; nula se algum arquivo não existir ou não puder ser lido.</summary>
    private double? ScoreFiles(string first, string second, PhotoRegion region)
    {
        try
        {
            if (_store.FullPath(first) is not { } a || _store.FullPath(second) is not { } b || !File.Exists(a) || !File.Exists(b))
                return null;
            return StayPhotoSimilarity.Score(File.ReadAllBytes(a), File.ReadAllBytes(b), region);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Arquivo apagado, sem permissão ou imagem que o leitor recusa: sem nota, a foto não decide nada.
            _logger.LogWarning("Fotos: não foi possível comparar {First} e {Second}: {Error}", first, second, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Marca "provável mesmo caminhão" (a anterior terminou há pouco e a última foto dela é parecida com a primeira desta) e
    /// "caminhão já estava na doca" (uma presença curta, minutos antes e depois da saída do caminhão anterior, tem foto parecida). Com a junção automática ligada e nota alta, junta.
    /// </summary>
    private async Task MarkAsync(StayPhotoSet set, CancellationToken cancellationToken)
    {
        var first = set.Photos.Where(p => !Moments.Contains(p.Kind)).OrderBy(p => p.CapturedAtUtc).FirstOrDefault();
        if (first is null || set.StayEndUtc is null)
            return;
        var region = await RegionAsync(set.DockCode, cancellationToken);
        var start = set.StayStartUtc;

        var window = TimeSpan.FromMinutes(Math.Max(1, _settings.SameTruckWindowMinutes));
        var previous = await _db.StayPhotoSets.AsNoTracking().Include(s => s.Photos)
            .Where(s => s.Id != set.Id && s.DockCode == set.DockCode && s.FinalizedAtUtc != null && s.Level != null && s.StayEndUtc != null
                        && s.StayEndUtc <= start && s.StayEndUtc >= start - window)
            .OrderByDescending(s => s.StayEndUtc).FirstOrDefaultAsync(cancellationToken);
        var last = previous?.Photos.Where(p => !Moments.Contains(p.Kind)).OrderBy(p => p.CapturedAtUtc).LastOrDefault();
        var compared = last is null ? null : ScoreFiles(last.FileName, first.FileName, region);
        if (previous is not null && compared is { } same && same >= Threshold)
        {
            set.SameTruckSetId = previous.Id;
            set.SameTruckScore = Math.Round(same, 3);
            set.PreviousEndUtc = previous.StayEndUtc;
        }

        // Só valem as presenças curtas depois da saída do caminhão anterior: uma presença de antes dessa saída é do caminhão
        // anterior (ex.: D05 em 22/12/2026, relances do Scania às 13:49 e 13:51, antes da saída às 13:57, marcavam o Mercedes de 14:07).
        var lookback = TimeSpan.FromMinutes(Math.Max(1, _settings.AlreadyPresentWindowMinutes));
        var from = start - lookback;
        var lastEnd = await _db.StayPhotoSets.AsNoTracking()
            .Where(s => s.Id != set.Id && s.DockCode == set.DockCode && s.FinalizedAtUtc != null && s.Level != null
                        && s.StayEndUtc != null && s.StayEndUtc <= start && s.StayEndUtc > from)
            .MaxAsync(s => s.StayEndUtc, cancellationToken);
        if (lastEnd is { } end)
            from = end;
        var shortOnes = await _db.StayPhotoSets.AsNoTracking().Include(s => s.Photos)
            .Where(s => s.Id != set.Id && s.DockCode == set.DockCode && s.FinalizedAtUtc != null && s.Level == null
                        && s.StayStartUtc < start && s.StayStartUtc >= from)
            .OrderBy(s => s.StayStartUtc).ToListAsync(cancellationToken);
        foreach (var candidate in shortOnes)
        {
            if (candidate.Photos.Where(p => !Moments.Contains(p.Kind)).OrderBy(p => p.CapturedAtUtc).FirstOrDefault() is not { } photo)
                continue;
            if (ScoreFiles(photo.FileName, first.FileName, region) is { } score && score >= Threshold)
            {
                set.AlreadySinceUtc = candidate.StayStartUtc;
                set.AlreadyScore = Math.Round(score, 3);
                set.AlreadyPhotoId = photo.Id;
                break;
            }
        }

        var setting = await _db.DockPhotoSettings.AsNoTracking().FirstOrDefaultAsync(d => d.DockCode == set.DockCode, cancellationToken);
        if (setting is { AutoJoin: true } && set.SameTruckScore >= Math.Clamp(setting.AutoJoinThreshold, 0.05, 0.99))
        {
            JoinAutomatically(set);
        }
        // Nota alta já responde; só abaixo da nota de junção vale pagar uma consulta.
        else if (setting is { AiCheck: true } && previous?.StayEndUtc is { } previousEnd && compared is { } doubt
                 && doubt < Math.Clamp(setting.AutoJoinThreshold, 0.05, 0.99)
                 && _store.FullPath(last!.FileName) is { } before && _store.FullPath(first.FileName) is { } after
                 && await AskAsync(await File.ReadAllBytesAsync(before, cancellationToken), await File.ReadAllBytesAsync(after, cancellationToken), region,
                     cancellationToken) is { } question)
        {
            _runtime.Reviews[set.Id] = new StayPhotoRuntime.StayReview(question.Answer, previous.Id, previousEnd, doubt);
        }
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
