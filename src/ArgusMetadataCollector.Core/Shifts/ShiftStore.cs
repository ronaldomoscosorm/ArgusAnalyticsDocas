using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace RMTecnologia.ArgusMetadataCollector.Core.Shifts;

/// <summary>Lê e grava turnos, turmas e ajustes no Supabase (<c>argus.shift_configs</c>, <c>argus.shift_overrides</c> e <c>argus.shift_config_log</c>).</summary>
/// <remarks>A configuração não fica no banco local: o Supabase é a única fonte, usada também pelas pesquisas do painel.</remarks>
public sealed class ShiftStore
{
    private const int LogLimit = 30;
    private readonly NpgsqlDataSource _dataSource;
    private readonly Guid _collectorId;

    public ShiftStore(NpgsqlDataSource dataSource, Guid collectorId)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _collectorId = collectorId;
    }

    /// <summary>Verdadeiro quando as tabelas existem e o usuário do banco pode ler e gravar nelas.</summary>
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand("""
            select to_regclass('argus.shift_configs') is not null and to_regclass('argus.shift_overrides') is not null
                and to_regclass('argus.shift_config_log') is not null
                and has_table_privilege('argus.shift_configs', 'SELECT, INSERT, UPDATE, DELETE')
                and has_table_privilege('argus.shift_overrides', 'SELECT, INSERT, UPDATE, DELETE')
                and has_table_privilege('argus.shift_config_log', 'SELECT, INSERT')
            """);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task<IReadOnlyList<ShiftConfigVersion>> LoadVersionsAsync(CancellationToken cancellationToken)
    {
        var result = new List<ShiftConfigVersion>();
        await using var command = Command("select valid_from, config::text, updated_at_utc from argus.shift_configs where collector_id = @c order by valid_from");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var config = JsonSerializer.Deserialize<ShiftConfig>(reader.GetString(1), ShiftCalculator.Json) ?? new ShiftConfig(Array.Empty<ShiftDefinition>());
            result.Add(new ShiftConfigVersion(reader.GetFieldValue<DateOnly>(0), config, reader.GetDateTime(2).ToUniversalTime()));
        }
        return result;
    }

    public async Task<IReadOnlyList<ShiftOverride>> LoadOverridesAsync(DateOnly from, CancellationToken cancellationToken)
    {
        var result = new List<ShiftOverride>();
        await using var command = Command("""
            select shift_date, shift_code, teams, note, updated_at_utc from argus.shift_overrides
            where collector_id = @c and shift_date >= @from order by shift_date, shift_code
            """, new NpgsqlParameter<DateOnly>("from", from));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new ShiftOverride(reader.GetFieldValue<DateOnly>(0), reader.GetString(1), reader.GetFieldValue<string[]>(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetDateTime(4).ToUniversalTime()));
        return result;
    }

    public async Task<IReadOnlyList<ShiftLogEntry>> LoadLogAsync(CancellationToken cancellationToken)
    {
        var result = new List<ShiftLogEntry>();
        await using var command = Command($"""
            select changed_at_utc, action, detail::text from argus.shift_config_log where collector_id = @c order by id desc limit {LogLimit}
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new ShiftLogEntry(reader.GetDateTime(0).ToUniversalTime(), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    /// <summary>Grava (ou substitui) a versão que vale a partir de <paramref name="validFrom"/>.</summary>
    public Task SaveVersionAsync(DateOnly validFrom, ShiftConfig config, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(config, ShiftCalculator.Json);
        return ExecuteAsync(cancellationToken, "config-saved", JsonSerializer.Serialize(new { validFrom, config }, ShiftCalculator.Json), """
            insert into argus.shift_configs (collector_id, valid_from, config, updated_at_utc) values (@c, @from, @config, now())
            on conflict (collector_id, valid_from) do update set config = excluded.config, updated_at_utc = excluded.updated_at_utc
            """, new NpgsqlParameter<DateOnly>("from", validFrom), new NpgsqlParameter("config", NpgsqlDbType.Jsonb) { Value = json });
    }

    /// <returns>Falso quando não havia versão nessa data.</returns>
    public async Task<bool> DeleteVersionAsync(DateOnly validFrom, CancellationToken cancellationToken) =>
        await ExecuteAsync(cancellationToken, "config-deleted", JsonSerializer.Serialize(new { validFrom }, ShiftCalculator.Json),
            "delete from argus.shift_configs where collector_id = @c and valid_from = @from", new NpgsqlParameter<DateOnly>("from", validFrom)) > 0;

    public Task SaveOverrideAsync(DateOnly shiftDate, string shiftCode, IReadOnlyList<string> teams, string? note, CancellationToken cancellationToken) =>
        ExecuteAsync(cancellationToken, "override-saved", JsonSerializer.Serialize(new { shiftDate, shiftCode, teams, note }, ShiftCalculator.Json), """
            insert into argus.shift_overrides (collector_id, shift_date, shift_code, teams, note, updated_at_utc) values (@c, @date, @code, @teams, @note, now())
            on conflict (collector_id, shift_date, shift_code) do update set teams = excluded.teams, note = excluded.note, updated_at_utc = excluded.updated_at_utc
            """, new NpgsqlParameter<DateOnly>("date", shiftDate), new NpgsqlParameter<string>("code", shiftCode),
            new NpgsqlParameter<string[]>("teams", teams.ToArray()), new NpgsqlParameter("note", NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });

    /// <returns>Falso quando não havia ajuste nesse dia e turno.</returns>
    public async Task<bool> DeleteOverrideAsync(DateOnly shiftDate, string shiftCode, CancellationToken cancellationToken) =>
        await ExecuteAsync(cancellationToken, "override-deleted", JsonSerializer.Serialize(new { shiftDate, shiftCode }, ShiftCalculator.Json),
            "delete from argus.shift_overrides where collector_id = @c and shift_date = @date and shift_code = @code",
            new NpgsqlParameter<DateOnly>("date", shiftDate), new NpgsqlParameter<string>("code", shiftCode)) > 0;

    /// <summary>Executa a alteração e, se ela mudou alguma linha, registra no histórico, na mesma transação.</summary>
    private async Task<int> ExecuteAsync(CancellationToken cancellationToken, string action, string detail, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
        command.Parameters.AddRange(parameters);
        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected > 0)
        {
            await using var log = new NpgsqlCommand(
                "insert into argus.shift_config_log (collector_id, action, detail) values (@c, @action, @detail)", connection, transaction);
            log.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
            log.Parameters.Add(new NpgsqlParameter<string>("action", action));
            log.Parameters.Add(new NpgsqlParameter("detail", NpgsqlDbType.Jsonb) { Value = detail });
            await log.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return affected;
    }

    private NpgsqlCommand Command(string sql, params NpgsqlParameter[] parameters)
    {
        var command = _dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
        command.Parameters.AddRange(parameters);
        return command;
    }
}
