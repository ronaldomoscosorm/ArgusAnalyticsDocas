using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Envia ao Supabase (<c>argus.stay_photos</c>) as fotos de entrada e saída das docas com o envio ligado.</summary>
public sealed class StayPhotoUploader
{
    /// <summary>
    /// As quatro fotos que o painel mostra e o nome de cada uma no Supabase. Sem a foto do caminhão entrando (permanências de antes da 1.0.33 ou
    /// coletor reiniciado), vale a primeira da permanência; sem a de segundos antes da saída, a última. As de "possível troca" ficam só no coletor.
    /// </summary>
    internal static IEnumerable<(string Name, StayPhoto Photo)> ForPanel(IReadOnlyCollection<StayPhoto> photos)
    {
        StayPhoto? Of(StayPhotoKind kind) => photos.FirstOrDefault(p => p.Kind == kind);
        var arriving = Of(StayPhotoKind.Arriving);
        var chosen = new (string Name, StayPhoto? Photo)[]
        {
            ("entry", arriving ?? Of(StayPhotoKind.Entry)),
            ("parked", arriving is null ? Of(StayPhotoKind.Parked) : Of(StayPhotoKind.Entry)),
            ("exit", Of(StayPhotoKind.LastSeen) ?? Of(StayPhotoKind.Exit)),
            ("leaving", Of(StayPhotoKind.Leaving)),
        };
        return chosen.Where(c => c.Photo is not null).Select(c => (c.Name, c.Photo!));
    }

    /// <summary>
    /// Um trecho por caminhão, com as fotos de cada um: sem separação, a permanência inteira. Na separação, a foto de antes do vazio é a última do
    /// primeiro caminhão e a de depois é a entrada do segundo.
    /// </summary>
    internal static IReadOnlyList<(DateTime Start, DateTime End, IReadOnlyList<(string Name, StayPhoto Photo)> Photos)> PiecesOf(StayPhotoSet set, DateTime end)
    {
        var all = ForPanel(set.Photos).ToList();
        var pieces = new List<(DateTime, DateTime, IReadOnlyList<(string, StayPhoto)>)>();
        var start = set.StayStartUtc;
        var current = all.Where(p => p.Name is "entry" or "parked").ToList();
        foreach (var swap in set.Swaps.Where(w => w.State == StaySwapState.Split).OrderBy(w => w.FromUtc))
        {
            if (set.Photos.FirstOrDefault(p => p.Id == swap.BeforePhotoId) is { } before && current.All(c => c.Photo.Id != before.Id))
                current.Add(("exit", before));
            pieces.Add((start, swap.FromUtc, current));
            start = swap.ToUtc;
            current = set.Photos.Where(p => p.Id == swap.AfterPhotoId).Select(p => ("entry", p)).ToList();
        }
        current.AddRange(all.Where(p => p.Name is "exit" or "leaving" && current.All(c => c.Photo.Id != p.Photo.Id)));
        pieces.Add((start, end, current));
        return pieces;
    }

    private readonly CollectorDbContext _db;
    private readonly StayPhotoStore _store;
    private readonly StayPhotoRuntime _runtime;
    private readonly ISecretProtector _protector;
    private readonly ReplicationSettings _replication;
    private readonly TimeProvider _time;
    private readonly ILogger<StayPhotoUploader> _logger;

    public StayPhotoUploader(CollectorDbContext db, StayPhotoStore store, StayPhotoRuntime runtime, ISecretProtector protector,
        IOptions<ReplicationSettings> replication, TimeProvider time, ILogger<StayPhotoUploader> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _replication = replication?.Value ?? throw new ArgumentNullException(nameof(replication));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Envia até 20 permanências pendentes. Uma falha mantém as que faltam na fila para a próxima rodada.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        // Envio desligado na doca depois de a permanência entrar na fila: não vai mais.
        await _db.StayPhotoSets.Where(s => s.UploadPending && !_db.DockPhotoSettings.Any(d => d.DockCode == s.DockCode && d.CloudUpload))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.UploadPending, false), cancellationToken);
        var pending = await _db.StayPhotoSets.AsNoTracking().Include(s => s.Photos).Include(s => s.Swaps).Where(s => s.UploadPending && s.FinalizedAtUtc != null)
            .OrderBy(s => s.StayStartUtc).Take(20).ToListAsync(cancellationToken);
        if (pending.Count == 0)
            return;

        var target = await _db.ReplicationTargets.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target?.ProtectedConnectionString is null)
        {
            Fail("Configure a conexão com o Supabase (menu Supabase): as fotos ficam guardadas e são enviadas depois.");
            return;
        }
        var connectionString = Encoding.UTF8.GetString(_protector.Unprotect(target.ProtectedConnectionString));
        try
        {
            await using var dataSource = PostgresTarget.CreateDataSource(connectionString, target.RootCertificatePem, _replication.CommandTimeoutSeconds);
            await using (var ready = dataSource.CreateCommand("""
                select to_regclass('argus.stay_photos') is not null and has_table_privilege(to_regclass('argus.stay_photos'), 'SELECT, INSERT, UPDATE')
                """))
                if (await ready.ExecuteScalarAsync(cancellationToken) is not true)
                {
                    Fail("O Supabase não tem a tabela argus.stay_photos ou este acesso não pode gravar nela. Rode docs/fotos-permanencias.sql.");
                    return;
                }
            var sent = 0;
            foreach (var set in pending)
            {
                sent += await SendAsync(dataSource, target.CollectorId, set, cancellationToken);
                await _db.StayPhotoSets.Where(s => s.Id == set.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.UploadPending, false)
                    .SetProperty(s => s.UploadedAtUtc, _time.GetUtcNow().UtcDateTime), cancellationToken);
            }
            _runtime.UploadError = null;
            _runtime.LastUploadUtc = _time.GetUtcNow().UtcDateTime;
            _logger.LogInformation("Fotos: {Photos} foto(s) de {Stays} permanência(s) enviada(s) ao Supabase", sent, pending.Count);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException
                                       or System.Security.Authentication.AuthenticationException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Fail("Não foi possível enviar as fotos ao Supabase: " + PostgresTarget.Sanitize(ex.Message, connectionString));
        }
    }

    private void Fail(string message)
    {
        if (_runtime.UploadError != message)
            _logger.LogWarning("Fotos: {Error}", message);
        _runtime.UploadError = message;
    }

    private async Task<int> SendAsync(NpgsqlDataSource dataSource, Guid collectorId, StayPhotoSet set, CancellationToken cancellationToken)
    {
        if (set.StayEndUtc is not { } end || (set.StayCameraId ?? await MappedCameraAsync(set, cancellationToken)) is not { } camera)
            return 0;
        var sent = 0;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var pieces = PiecesOf(set, end);
        if (set.UploadedAtUtc is not null)
            await ClearOldPiecesAsync(connection, transaction, collectorId, camera, set, end, pieces, cancellationToken);
        foreach (var (pieceStart, pieceEnd, name, photo) in pieces.SelectMany(p => p.Photos.Select(x => (p.Start, p.End, x.Name, x.Photo))))
        {
            // Apagada pelo prazo ou à mão antes do envio: segue com as outras.
            if (_store.FullPath(photo.FileName) is not { } path || !File.Exists(path))
                continue;
            // Tamanho que a tabela recusa: uma foto estragada não pode travar a fila.
            if (new FileInfo(path).Length is 0 or > 3_000_000)
            {
                _logger.LogWarning("Fotos: {File} vazia ou grande demais; não vai ao Supabase", photo.FileName);
                continue;
            }
            await using var command = new NpgsqlCommand("""
                insert into argus.stay_photos (collector_id, camera_id, dock_code, stay_start_utc, stay_end_utc, kind, captured_at_utc, jpeg)
                values (@c, @camera, @dock, @start, @end, @kind, @at, @jpeg)
                on conflict (collector_id, camera_id, dock_code, stay_start_utc, kind) do update
                  set stay_end_utc = excluded.stay_end_utc, captured_at_utc = excluded.captured_at_utc, jpeg = excluded.jpeg, uploaded_at_utc = now()
                """, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = collectorId });
            command.Parameters.Add(new NpgsqlParameter<int>("camera", camera));
            command.Parameters.Add(new NpgsqlParameter<string>("dock", set.DockCode));
            command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Utc(pieceStart) });
            command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = Utc(pieceEnd) });
            command.Parameters.Add(new NpgsqlParameter<string>("kind", name));
            command.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = Utc(photo.CapturedAtUtc) });
            command.Parameters.Add(new NpgsqlParameter("jpeg", NpgsqlDbType.Bytea) { Value = await File.ReadAllBytesAsync(path, cancellationToken) });
            await command.ExecuteNonQueryAsync(cancellationToken);
            sent++;
        }
        await transaction.CommitAsync(cancellationToken);
        return sent;
    }

    /// <summary>
    /// Fotos já enviadas desta permanência, antes de ela ser separada ou de a separação ser desfeita: acerta o fim de cada trecho e apaga as que não
    /// são mais de nenhum. Uma foto que ainda vale fica, mesmo que o arquivo local já tenha sido apagado.
    /// </summary>
    private static async Task ClearOldPiecesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid collectorId, int camera, StayPhotoSet set,
        DateTime end, IReadOnlyList<(DateTime Start, DateTime End, IReadOnlyList<(string Name, StayPhoto Photo)> Photos)> pieces, CancellationToken cancellationToken)
    {
        var keep = pieces.SelectMany(p => p.Photos.Select(x => (p.Start, p.End, x.Name))).ToList();
        await using var command = new NpgsqlCommand("""
            with keep as (select * from unnest(@starts, @ends, @kinds) as k(stay_start_utc, stay_end_utc, kind)),
            gone as (
              delete from argus.stay_photos p
              where p.collector_id = @c and p.camera_id = @camera and p.dock_code = @dock and p.stay_start_utc >= @start and p.stay_start_utc < @end
                and not exists (select 1 from keep k where k.stay_start_utc = p.stay_start_utc and k.kind = p.kind))
            update argus.stay_photos p set stay_end_utc = k.stay_end_utc from keep k
            where p.collector_id = @c and p.camera_id = @camera and p.dock_code = @dock and p.stay_start_utc = k.stay_start_utc and p.kind = k.kind
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = collectorId });
        command.Parameters.Add(new NpgsqlParameter<int>("camera", camera));
        command.Parameters.Add(new NpgsqlParameter<string>("dock", set.DockCode));
        command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Utc(set.StayStartUtc) });
        command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = Utc(end) });
        command.Parameters.Add(new NpgsqlParameter("starts", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = keep.Select(k => Utc(k.Start)).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("ends", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = keep.Select(k => Utc(k.End)).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = keep.Select(k => k.Name).ToArray() });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>A 1.0.27 não gravava a câmera da permanência: vale a do vínculo da doca na hora da entrada.</summary>
    private async Task<int?> MappedCameraAsync(StayPhotoSet set, CancellationToken cancellationToken) =>
        await _db.DockMappings.AsNoTracking()
            .Where(m => m.DockCode == set.DockCode && m.ValidFromUtc <= set.StayStartUtc && (m.ValidToUtc == null || m.ValidToUtc > set.StayStartUtc))
            .OrderByDescending(m => m.ValidFromUtc).Select(m => (int?)m.CameraId).FirstOrDefaultAsync(cancellationToken);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

/// <summary>Envio das fotos a cada 30 s, separado das capturas: uma internet lenta não pode atrasar a conferência ao vivo.</summary>
public sealed class StayPhotoUploadWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<StayPhotoUploadWorker> _logger;

    public StayPhotoUploadWorker(IServiceScopeFactory scopes, ILogger<StayPhotoUploadWorker> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<StayPhotoUploader>().RunOnceAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        _logger.LogError(ex, "Falha inesperada no envio das fotos; novas tentativas seguem sem repetir este registro");
                    failing = true;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
