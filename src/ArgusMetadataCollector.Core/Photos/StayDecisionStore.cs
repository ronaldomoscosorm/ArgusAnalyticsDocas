using Npgsql;
using NpgsqlTypes;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Uma decisão do administrador como fica no Supabase (<c>argus.stay_decisions</c>).</summary>
/// <param name="Kind"><c>join</c> (continua a anterior), <c>start</c> (nova entrada) ou <c>split</c> (o primeiro caminhão saiu em PreviousEndUtc e o segundo entrou em NewStartUtc).</param>
public sealed record RemoteStayDecision(int CameraId, string DockCode, DateTime StayStartUtc, string Kind, DateTime? PreviousEndUtc, DateTime? NewStartUtc,
    bool Automatic, double? Score, DateTime DecidedAtUtc);

/// <summary>Grava as decisões de junção, de entrada e de separação no Supabase. O painel aplica as ativas (<c>docs/decisoes-permanencias.sql</c>).</summary>
public sealed class StayDecisionStore
{
    public static readonly string[] Kinds = { "join", "start", "split" };

    private readonly NpgsqlDataSource _dataSource;
    private readonly Guid _collectorId;

    public StayDecisionStore(NpgsqlDataSource dataSource, Guid collectorId)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _collectorId = collectorId;
    }

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand("""
            select to_regclass('argus.stay_decisions') is not null
                and has_table_privilege('argus.stay_decisions', 'SELECT, INSERT, UPDATE')
            """);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>O banco já aceita e aplica as separações (<c>docs/separar-caminhoes.sql</c>)?</summary>
    public async Task<bool> CanSplitAsync(CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand("""
            select exists (select 1 from pg_constraint where conrelid = to_regclass('argus.stay_decisions') and contype = 'c'
                           and pg_get_constraintdef(oid) like '%split%')
            """);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Deixa ativa só a decisão informada (ou nenhuma, com <paramref name="decision"/> nula) para a permanência que começou em
    /// <paramref name="stayStartUtc"/>. As outras decisões dessa permanência são desativadas, não apagadas.
    /// </summary>
    public async Task ApplyAsync(int cameraId, string dockCode, DateTime stayStartUtc, RemoteStayDecision? decision, CancellationToken cancellationToken)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var off = new NpgsqlCommand("""
            update argus.stay_decisions set active = false, decided_at_utc = now()
            where collector_id = @c and camera_id = @camera and upper(dock_code) = upper(@dock) and active
              and stay_start_utc between @start - interval '2 seconds' and @start + interval '2 seconds'
              and (@keep::text is null or kind <> @keep)
            """, connection, transaction))
        {
            off.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
            off.Parameters.Add(new NpgsqlParameter<int>("camera", cameraId));
            off.Parameters.Add(new NpgsqlParameter<string>("dock", dockCode));
            off.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Utc(stayStartUtc) });
            off.Parameters.Add(new NpgsqlParameter("keep", NpgsqlDbType.Text) { Value = (object?)decision?.Kind ?? DBNull.Value });
            await off.ExecuteNonQueryAsync(cancellationToken);
        }
        if (decision is not null)
        {
            await using var on = new NpgsqlCommand("""
                insert into argus.stay_decisions (collector_id, camera_id, dock_code, stay_start_utc, kind, previous_end_utc, new_start_utc,
                                                  active, automatic, score, decided_at_utc)
                values (@c, @camera, @dock, @start, @kind, @prev, @new, true, @auto, @score, @at)
                on conflict (collector_id, camera_id, dock_code, stay_start_utc, kind) do update
                  set previous_end_utc = excluded.previous_end_utc, new_start_utc = excluded.new_start_utc, active = true,
                      automatic = excluded.automatic, score = excluded.score, decided_at_utc = excluded.decided_at_utc
                """, connection, transaction);
            on.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
            on.Parameters.Add(new NpgsqlParameter<int>("camera", decision.CameraId));
            on.Parameters.Add(new NpgsqlParameter<string>("dock", decision.DockCode));
            on.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Utc(decision.StayStartUtc) });
            on.Parameters.Add(new NpgsqlParameter<string>("kind", decision.Kind));
            on.Parameters.Add(new NpgsqlParameter("prev", NpgsqlDbType.TimestampTz) { Value = decision.PreviousEndUtc is { } p ? Utc(p) : DBNull.Value });
            on.Parameters.Add(new NpgsqlParameter("new", NpgsqlDbType.TimestampTz) { Value = decision.NewStartUtc is { } n ? Utc(n) : DBNull.Value });
            on.Parameters.Add(new NpgsqlParameter<bool>("auto", decision.Automatic));
            on.Parameters.Add(new NpgsqlParameter("score", NpgsqlDbType.Double) { Value = (object?)decision.Score ?? DBNull.Value });
            on.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = Utc(decision.DecidedAtUtc) });
            await on.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
