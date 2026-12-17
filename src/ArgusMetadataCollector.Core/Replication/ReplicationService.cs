using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <inheritdoc />
public class ReplicationService : IReplicationService
{
    private static readonly SemaphoreSlim RunLock = new(1, 1);
    private static string? _schemaEnsuredFor;
    private static bool _platesUnavailableLogged;

    private readonly CollectorDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly IDockStayService _stays;
    private readonly ReplicaStayTracker _tracker;
    private readonly IDockStatusService _dockStatus;
    private readonly DockStatusCache _dockCache;
    private readonly LiveStayState _live;
    private readonly ReplicationSettings _settings;
    private readonly DockStaySettings _staySettings;
    private readonly TimeProvider _time;
    private readonly ILogger<ReplicationService> _logger;

    public ReplicationService(CollectorDbContext db, ISecretProtector protector, IDockStayService stays, ReplicaStayTracker tracker,
        IDockStatusService dockStatus, DockStatusCache dockCache, LiveStayState live, IOptions<ReplicationSettings> settings,
        IOptions<DockStaySettings> staySettings, TimeProvider time, ILogger<ReplicationService> logger)
    {
        _dockStatus = dockStatus ?? throw new ArgumentNullException(nameof(dockStatus));
        _dockCache = dockCache ?? throw new ArgumentNullException(nameof(dockCache));
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _staySettings = staySettings?.Value ?? throw new ArgumentNullException(nameof(staySettings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Vínculos e leituras de placa. Sem permissão nas tabelas de placas (acesso restrito antigo), não envia e não falha.</summary>
    private async Task ReplicatePlatesAsync(ReplicaWriter writer, ReplicationTarget target, int batchSize, CancellationToken cancellationToken)
    {
        if (!await writer.CanWritePlatesAsync(cancellationToken))
        {
            if (!_platesUnavailableLogged)
                _logger.LogWarning("Réplica: sem permissão nas tabelas de placas do Supabase; as placas ficam só no coletor. Rode de novo o script do acesso restrito");
            _platesUnavailableLogged = true;
            return;
        }
        _platesUnavailableLogged = false;

        await writer.SyncPlateLinksAsync(await _db.PlateDockLinks.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken), cancellationToken);
        for (var i = 0; i < Math.Max(1, _settings.MaxBatchesPerCycle); i++)
        {
            var last = target.LastPlateReadId;
            var batch = await _db.PlateReads.AsNoTracking().Where(x => x.Id > last).OrderBy(x => x.Id).Take(batchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;
            await writer.UpsertPlateReadsAsync(batch, cancellationToken);
            // A doca pode ter sido refeita durante o envio (cursor recuado): nunca avança sobre um recuo.
            var sent = batch[^1].Id;
            await _db.ReplicationTargets.Where(x => x.Id == target.Id && x.LastPlateReadId == last)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.LastPlateReadId, sent), cancellationToken);
            target.LastPlateReadId = await _db.ReplicationTargets.Where(x => x.Id == target.Id).Select(x => x.LastPlateReadId).FirstAsync(cancellationToken);
            var entry = _db.Entry(target);
            if (entry.State != EntityState.Detached)
                entry.Property(x => x.LastPlateReadId).IsModified = false;
            if (batch.Count < batchSize)
                break;
        }
    }

    /// <inheritdoc />
    public async Task<ReplicationStatusView> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var last = target?.LastEventId ?? 0;
        var pending = await _db.MetadataEvents.LongCountAsync(x => x.Id > last, cancellationToken);
        return target is null
            ? new ReplicationStatusView(false, false, null, false, null, 0, pending, null, null, null, null)
            : new ReplicationStatusView(target.Enabled, target.ProtectedConnectionString is not null, target.DisplayTarget,
                !string.IsNullOrEmpty(target.RootCertificatePem), target.CollectorId, target.EventsReplicated, pending,
                target.LastSuccessUtc, target.LastAttemptUtc, target.LastError, target.UpdatedAtUtc);
    }

    /// <inheritdoc />
    public async Task<ReplicationStatusView> UpdateAsync(bool enabled, string? connectionString, string? rootCertificatePem, bool removeConnectionString,
        CancellationToken cancellationToken = default)
    {
        string? display = null;
        if (!string.IsNullOrWhiteSpace(connectionString))
            display = PostgresTarget.Describe(PostgresTarget.Parse(connectionString));
        var pem = string.IsNullOrWhiteSpace(rootCertificatePem) ? rootCertificatePem : PostgresTarget.NormalizeRootCertificate(rootCertificatePem);

        var target = await LoadOrCreateAsync(cancellationToken);
        if (removeConnectionString)
        {
            target.ProtectedConnectionString = null;
            target.DisplayTarget = null;
        }
        else if (display is not null)
        {
            target.ProtectedConnectionString = _protector.Protect(Encoding.UTF8.GetBytes(connectionString!.Trim()));
            target.DisplayTarget = display;
        }
        if (pem is not null)
            target.RootCertificatePem = pem.Length == 0 ? null : pem;

        if (enabled && target.ProtectedConnectionString is null)
            throw new ArgumentException("Para ativar a réplica, informe a connection string do Postgres do Supabase.");

        target.Enabled = enabled;
        target.LastError = null;
        target.UpdatedAtUtc = _time.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
        _schemaEnsuredFor = null;

        _logger.LogInformation("Réplica no Supabase {State}: destino {Target}, certificado raiz próprio {HasRoot}",
            enabled ? "ativada" : "desativada", target.DisplayTarget, target.RootCertificatePem is not null);
        return await GetStatusAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ReplicationTestResult> TestAsync(CancellationToken cancellationToken = default)
    {
        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target?.ProtectedConnectionString is null)
            throw new BusinessRuleException("Réplica não configurada: informe a connection string e salve antes de testar.");

        var connectionString = Decrypt(target);
        try
        {
            await using var dataSource = PostgresTarget.CreateDataSource(connectionString, target.RootCertificatePem, _settings.CommandTimeoutSeconds);
            var writer = new ReplicaWriter(dataSource, target.CollectorId);
            var version = await writer.ServerVersionAsync(cancellationToken);
            var restricted = await writer.EnsureSchemaAsync(cancellationToken);
            _logger.LogInformation("Teste da réplica em {Target}: Postgres {Version}, estrutura argus v{Schema} conferida",
                target.DisplayTarget, version, ReplicaSchema.Version);
            return new ReplicationTestResult(true, restricted
                ? $"Conectado ao Postgres {version} com acesso restrito a este coletor."
                : $"Conectado ao Postgres {version}; estrutura do esquema argus criada/conferida.", version);
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            var message = Describe(ex, connectionString);
            _logger.LogWarning("Teste da réplica em {Target} falhou: {Error}", target.DisplayTarget, message);
            return new ReplicationTestResult(false, message, null);
        }
    }

    /// <inheritdoc />
    public async Task<ReplicationRunResult?> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!await RunLock.WaitAsync(0, cancellationToken))
            return null;
        try
        {
            var target = await _db.ReplicationTargets.FirstOrDefaultAsync(cancellationToken);
            if (target is not { Enabled: true, ProtectedConnectionString: not null })
                return null;

            var now = _time.GetUtcNow().UtcDateTime;
            target.LastAttemptUtc = now;
            var connectionString = Decrypt(target);
            try
            {
                var result = await SendAsync(target, connectionString, now, cancellationToken);
                target.LastSuccessUtc = _time.GetUtcNow().UtcDateTime;
                target.LastError = null;
                await _db.SaveChangesAsync(cancellationToken);
                if (result.Events > 0)
                    _logger.LogInformation("Réplica: {Events} evento(s), {Sessions} sessão(ões), {Stays} permanência(s), {Notifications} alerta(s) enviados{More}",
                        result.Events, result.Sessions, result.Stays, result.Notifications, result.MoreEventsPending ? "; há mais pendentes" : "");
                return result;
            }
            catch (Exception ex) when (IsRemoteFailure(ex))
            {
                var message = Describe(ex, connectionString);
                if (target.LastError != message)
                    _logger.LogWarning("Réplica no Supabase falhou; os dados ficam pendentes e serão reenviados: {Error}", message);
                target.LastError = message;
                await _db.SaveChangesAsync(CancellationToken.None);
                return null;
            }
        }
        finally
        {
            RunLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int?> PublishLiveAsync(CancellationToken cancellationToken = default)
    {
        if (_settings.LiveIntervalSeconds <= 0)
            return null;
        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        // A estrutura e o acesso restrito são conferidos pelo ciclo completo; até lá, nada é enviado.
        if (target is not { Enabled: true, ProtectedConnectionString: not null } || _schemaEnsuredFor != target.DisplayTarget)
            return null;

        await _dockStatus.GetAsync(new HashSet<int>(), cancellationToken);
        var now = _time.GetUtcNow().UtcDateTime;
        var all = _dockCache.Stays;
        var latest = all.GroupBy(s => (s.CameraId, s.DockCode)).Select(g => g.MaxBy(s => s.StartUtc)!)
            .Where(s => s.End == DockStayEnd.Open || s.EndUtc >= now.AddMinutes(-10)).ToList();

        if (!await _live.Gate.WaitAsync(0, cancellationToken))
            return null;
        string? connectionString = null;
        try
        {
            var changed = latest.Where(s => !_live.Published.TryGetValue((s.CameraId, s.DockCode), out var sent) || !SameForPanel(sent, s)).ToList();
            var present = all.Select(s => (s.CameraId, s.DockCode, s.StartUtc)).ToHashSet();
            var vanished = _live.Published.Values.Where(p => p.End == DockStayEnd.Open && !present.Contains((p.CameraId, p.DockCode, p.StartUtc)))
                .Select(p => (p.CameraId, p.DockCode, p.StartUtc)).ToList();
            if (changed.Count == 0 && vanished.Count == 0)
                return 0;

            connectionString = Decrypt(target);
            var cs = connectionString;
            var source = _live.Source($"{cs}|{target.RootCertificatePem}",
                () => PostgresTarget.CreateDataSource(cs, target.RootCertificatePem, _settings.CommandTimeoutSeconds));
            var levels = _staySettings.Levels.Length > 0 ? _staySettings.Levels : DockStaySettings.DefaultLevels;
            var parameters = new DockStayParameters(_staySettings.GapToleranceSeconds, _staySettings.MinimumDurationSeconds, _staySettings.MaxSilenceSeconds,
                _staySettings.CountItemName, levels.ToList(), _staySettings.IsolatedMaxSeconds, _staySettings.IsolatedGapSeconds);
            await new ReplicaWriter(source, target.CollectorId).UpsertLiveStaysAsync(changed, vanished, parameters, now, cancellationToken);

            foreach (var gone in vanished)
                if (_live.Published.TryGetValue((gone.CameraId, gone.DockCode), out var sent) && sent.StartUtc == gone.StartUtc)
                    _live.Published.Remove((gone.CameraId, gone.DockCode));
            foreach (var stay in changed)
                _live.Published[(stay.CameraId, stay.DockCode)] = stay;
            if (_live.LastError is not null)
                _logger.LogInformation("Envio leve das docas ao Supabase normalizado");
            _live.LastError = null;
            return changed.Count + vanished.Count;
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            var message = connectionString is null ? ex.Message : Describe(ex, connectionString);
            if (_live.LastError != message)
                _logger.LogWarning("Envio leve das docas ao Supabase falhou; o ciclo completo continua: {Error}", message);
            _live.LastError = message;
            return null;
        }
        finally
        {
            _live.Gate.Release();
        }
    }

    /// <summary>Muda o que o painel mostra: início, situação, faixa e, depois de fechada, o fim.</summary>
    private static bool SameForPanel(DockStay sent, DockStay now) =>
        sent.StartUtc == now.StartUtc && sent.End == now.End && sent.Level == now.Level && (now.End == DockStayEnd.Open || sent.EndUtc == now.EndUtc);

    private async Task<ReplicationRunResult> SendAsync(ReplicationTarget target, string connectionString, DateTime now, CancellationToken cancellationToken)
    {
        await using var dataSource = PostgresTarget.CreateDataSource(connectionString, target.RootCertificatePem, _settings.CommandTimeoutSeconds);
        var writer = new ReplicaWriter(dataSource, target.CollectorId);
        if (_schemaEnsuredFor != target.DisplayTarget)
        {
            await writer.EnsureSchemaAsync(cancellationToken);
            _schemaEnsuredFor = target.DisplayTarget;
        }

        await writer.UpsertCollectorAsync(Environment.MachineName, AppVersion(), now, cancellationToken);
        await writer.SyncCamerasAsync(await _db.Cameras.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken), cancellationToken);
        var mappings = await _db.DockMappings.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await writer.SyncDockMappingsAsync(mappings, cancellationToken);
        var dockStates = await _db.Docks.AsNoTracking().ToDictionaryAsync(x => x.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);
        await writer.SyncDocksAsync(mappings.Select(m => m.DockCode.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal)
            .Select(code => dockStates.TryGetValue(code, out var d) ? (code, d.Enabled, (DateTime?)d.UpdatedAtUtc) : (code, true, null))
            .ToList(), cancellationToken);
        var sessions = await _db.CaptureSessions.AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        await writer.UpsertSessionsAsync(sessions, cancellationToken);

        var events = 0;
        var batchSize = Math.Clamp(_settings.BatchSize, 50, 5000);
        var more = false;
        for (var i = 0; i < Math.Max(1, _settings.MaxBatchesPerCycle); i++)
        {
            var last = target.LastEventId;
            var batch = await _db.MetadataEvents.AsNoTracking().Include(x => x.Items).AsSplitQuery()
                .Where(x => x.Id > last).OrderBy(x => x.Id).Take(batchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;
            await writer.InsertEventsAsync(batch, cancellationToken);
            target.LastEventId = batch[^1].Id;
            target.EventsReplicated += batch.Count;
            await _db.SaveChangesAsync(cancellationToken);
            events += batch.Count;
            more = batch.Count == batchSize;
        }

        await ReplicatePlatesAsync(writer, target, batchSize, cancellationToken);

        var window = TimeSpan.FromHours(Math.Clamp(_settings.RecentWindowHours, 1, 24 * 7));
        var from = now - window;
        var lastNotification = target.LastNotificationId;
        var notifications = await _db.DockNotifications.AsNoTracking()
            .Where(x => x.Id > lastNotification || x.CreatedAtUtc >= from).OrderBy(x => x.Id).ToListAsync(cancellationToken);
        if (notifications.Count > 0)
        {
            await writer.UpsertNotificationsAsync(notifications, cancellationToken);
            target.LastNotificationId = Math.Max(target.LastNotificationId, notifications[^1].Id);
        }

        var stays = await _tracker.ComputeAsync(_stays, mappings, _staySettings, window, target.LastSuccessUtc, now, cancellationToken);
        await _live.Gate.WaitAsync(cancellationToken);
        try
        {
            await writer.ReplaceStaysAsync(stays, now, cancellationToken);
            _live.Invalidate();
        }
        finally
        {
            _live.Gate.Release();
        }
        _tracker.Commit(stays, mappings);

        return new ReplicationRunResult(events, sessions.Count, stays.Stays.Count, notifications.Count, more);
    }

    private async Task<ReplicationTarget> LoadOrCreateAsync(CancellationToken cancellationToken)
    {
        var target = await _db.ReplicationTargets.FirstOrDefaultAsync(cancellationToken);
        if (target is not null)
            return target;
        target = new ReplicationTarget { CollectorId = Guid.NewGuid() };
        _db.ReplicationTargets.Add(target);
        return target;
    }

    private string Decrypt(ReplicationTarget target) => Encoding.UTF8.GetString(_protector.Unprotect(target.ProtectedConnectionString!));

    private static bool IsRemoteFailure(Exception ex) =>
        ex is NpgsqlException or TimeoutException or System.Security.Authentication.AuthenticationException or ArgumentException
            or System.Net.Sockets.SocketException or IOException
        || (ex is OperationCanceledException && ex.InnerException is TimeoutException);

    private static string Describe(Exception ex, string connectionString)
    {
        var root = ex;
        while (root.InnerException is not null && root is not PostgresException)
            root = root.InnerException;
        var message = root switch
        {
            PostgresException { SqlState: "28P01" } => "Usuário ou senha do banco recusados.",
            PostgresException { SqlState: PostgresErrorCodes.RaiseException } pg => pg.MessageText,
            PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.UndefinedFunction } pg =>
                $"O usuário do banco não tem a permissão necessária. Confira o acesso restrito no Supabase. ({pg.SqlState}: {pg.MessageText})",
            PostgresException pg => $"{pg.SqlState}: {pg.MessageText}",
            System.Security.Authentication.AuthenticationException => "Certificado do servidor não validado. Baixe o certificado do projeto no Supabase (Database → SSL) e cole em Certificado raiz.",
            System.Net.Sockets.SocketException s => $"Servidor inacessível ({s.SocketErrorCode}). Verifique a internet e use o endereço do Session pooler (IPv4).",
            TimeoutException => "Tempo esgotado ao falar com o banco.",
            _ => root.Message,
        };
        message = PostgresTarget.Sanitize(message, connectionString);
        return message.Length > 1900 ? message[..1900] : message;
    }

    private static string? AppVersion() =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
}
