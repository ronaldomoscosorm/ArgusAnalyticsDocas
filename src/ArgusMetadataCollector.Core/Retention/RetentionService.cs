using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;

namespace RMTecnologia.ArgusMetadataCollector.Core.Retention;

/// <summary>Guarda o resultado da última limpeza enquanto o processo estiver ativo.</summary>
public sealed class RetentionState
{
    private RetentionRunResult? _last;

    public RetentionRunResult? LastRun
    {
        get => Volatile.Read(ref _last);
        set => Volatile.Write(ref _last, value);
    }
}

/// <inheritdoc />
public class RetentionService : IRetentionService
{
    private readonly CollectorDbContext _db;
    private readonly RetentionSettings _settings;
    private readonly RetentionState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<RetentionService> _logger;

    public RetentionService(CollectorDbContext db, IOptions<RetentionSettings> settings, RetentionState state,
        TimeProvider time, ILogger<RetentionService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<RetentionPreview> PreviewAsync(int sessionId, int? retentionDays, CancellationToken cancellationToken = default)
    {
        ValidateDays(retentionDays);
        var current = await _db.CaptureSessions.AsNoTracking()
            .Where(x => x.Id == sessionId)
            .Select(x => new { x.RetentionDays })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException($"Sessão {sessionId} não encontrada.");

        return await BuildPreviewAsync(sessionId, current.RetentionDays, retentionDays, _time.GetUtcNow().UtcDateTime, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RetentionPreview> ChangeRetentionAsync(int sessionId, int? retentionDays, long? confirmedAffectedMessages,
        CancellationToken cancellationToken = default)
    {
        ValidateDays(retentionDays);
        var session = await _db.CaptureSessions.SingleOrDefaultAsync(x => x.Id == sessionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Sessão {sessionId} não encontrada.");

        var preview = await BuildPreviewAsync(sessionId, session.RetentionDays, retentionDays, _time.GetUtcNow().UtcDateTime, cancellationToken);
        if (preview.IsReduction)
        {
            if (confirmedAffectedMessages is null)
                throw new BusinessRuleException(
                    $"A redução do prazo exige confirmação: {preview.AffectedMessages} mensagem(ns) e {preview.AffectedEvents} evento(s) seriam excluídos.");
            if (preview.AffectedMessages > confirmedAffectedMessages)
                throw new BusinessRuleException(
                    $"A quantidade afetada mudou para {preview.AffectedMessages} mensagem(ns) desde a prévia confirmada ({confirmedAffectedMessages}). Consulte a prévia novamente.");
        }

        session.RetentionDays = retentionDays;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Retenção da sessão {SessionId} alterada de {Old} para {New}; {Affected} mensagem(ns) vencida(s) pela nova política",
            sessionId, preview.CurrentRetentionDays?.ToString() ?? "sem exclusão", retentionDays?.ToString() ?? "sem exclusão", preview.AffectedMessages);
        return preview;
    }

    /// <inheritdoc />
    public async Task<RetentionRunResult> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var started = _time.GetUtcNow().UtcDateTime;
        var batchSize = Math.Max(1, _settings.BatchSize);
        long messages = 0, events = 0, bytes = 0;
        string? error = null;

        var sessions = await _db.CaptureSessions.AsNoTracking()
            .Where(x => x.RetentionDays != null)
            .Select(x => new { x.Id, x.RetentionDays })
            .ToListAsync(cancellationToken);

        try
        {
            foreach (var session in sessions)
            {
                var cutoff = started.AddDays(-session.RetentionDays!.Value);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var ids = await _db.RawMessages.AsNoTracking()
                        .Where(x => x.CaptureSessionId == session.Id && x.ReceivedAtUtc < cutoff)
                        .OrderBy(x => x.Id)
                        .Select(x => x.Id)
                        .Take(batchSize)
                        .ToListAsync(cancellationToken);
                    if (ids.Count == 0)
                        break;

                    var (m, e, b) = await DeleteBatchAsync(ids, cancellationToken);
                    messages += m;
                    events += e;
                    bytes += b;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            _logger.LogError(ex, "Falha na limpeza por retenção após excluir {Messages} mensagem(ns)", messages);
        }

        if (messages > 0)
            await TryCheckpointAsync(cancellationToken);

        var result = new RetentionRunResult(started, _time.GetUtcNow().UtcDateTime, sessions.Count, messages, events, bytes, error);
        _state.LastRun = result;

        if (messages > 0)
            _logger.LogInformation("Retenção: {Messages} mensagem(ns), {Events} evento(s) e {Bytes} bytes de payload excluídos em {Sessions} sessão(ões) avaliada(s)",
                messages, events, bytes, sessions.Count);
        return result;
    }

    /// <inheritdoc />
    public async Task<StorageStatus> GetStorageStatusAsync(CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(new SqliteConnectionStringBuilder(_db.Database.GetConnectionString()).DataSource);
        var database = new FileInfo(path);
        var wal = new FileInfo(path + "-wal");

        long? free = null;
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root))
                free = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning("Não foi possível obter o espaço livre do volume de {Path}: {Message}", path, ex.Message);
        }

        var raw = await _db.RawMessages.AsNoTracking()
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.LongCount(), Bytes = g.Sum(x => x.PayloadSize) })
            .SingleOrDefaultAsync(cancellationToken);
        var eventCount = await _db.MetadataEvents.LongCountAsync(cancellationToken);

        return new StorageStatus(path,
            database.Exists ? database.Length : 0,
            wal.Exists ? wal.Length : 0,
            free,
            raw?.Count ?? 0,
            raw?.Bytes ?? 0,
            eventCount,
            _state.LastRun);
    }

    private async Task<RetentionPreview> BuildPreviewAsync(int sessionId, int? currentDays, int? newDays, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var isReduction = newDays is not null && (currentDays is null || newDays < currentDays);
        if (newDays is null)
            return new RetentionPreview(sessionId, currentDays, newDays, false, null, 0, 0, 0);

        var cutoff = nowUtc.AddDays(-newDays.Value);
        var raw = await _db.RawMessages.AsNoTracking()
            .Where(x => x.CaptureSessionId == sessionId && x.ReceivedAtUtc < cutoff)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.LongCount(), Bytes = g.Sum(x => x.PayloadSize) })
            .SingleOrDefaultAsync(cancellationToken);
        var eventCount = await _db.MetadataEvents.AsNoTracking()
            .LongCountAsync(x => x.CaptureSessionId == sessionId && x.ReceivedAtUtc < cutoff, cancellationToken);

        return new RetentionPreview(sessionId, currentDays, newDays, isReduction, cutoff, raw?.Count ?? 0, eventCount, raw?.Bytes ?? 0);
    }

    private async Task<(long Messages, long Events, long Bytes)> DeleteBatchAsync(List<long> ids, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var bytes = await _db.RawMessages.Where(x => ids.Contains(x.Id)).SumAsync(x => x.PayloadSize, cancellationToken);
        await _db.MetadataEventItems.Where(x => ids.Contains(x.MetadataEvent!.RawMessageId)).ExecuteDeleteAsync(cancellationToken);
        var events = await _db.MetadataEvents.Where(x => ids.Contains(x.RawMessageId)).ExecuteDeleteAsync(cancellationToken);
        var messages = await _db.RawMessages.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return (messages, events, bytes);
    }

    /// <remarks>
    /// Devolve o WAL ao tamanho mínimo. Páginas liberadas no arquivo principal são reutilizadas pelo SQLite;
    /// o arquivo só encolhe com VACUUM, que não é executado automaticamente por bloquear a coleta.
    /// </remarks>
    private async Task TryCheckpointAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning("Checkpoint do WAL após a limpeza não concluído: {Message}", ex.Message);
        }
    }

    private static void ValidateDays(int? retentionDays)
    {
        if (retentionDays is < 1)
            throw new ArgumentException("Retenção deve ser de pelo menos 1 dia, ou sem exclusão automática.");
    }
}
