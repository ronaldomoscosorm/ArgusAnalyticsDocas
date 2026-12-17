using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Grava a réplica no Postgres com comandos idempotentes (upsert por chave), em lote via <c>unnest</c>.</summary>
public sealed class ReplicaWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;
    private readonly Guid _collectorId;

    public ReplicaWriter(NpgsqlDataSource dataSource, Guid collectorId)
    {
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _collectorId = collectorId;
    }

    /// <summary>Versão do servidor, para o teste de conexão.</summary>
    public async Task<string> ServerVersionAsync(CancellationToken cancellationToken)
    {
        await using var cmd = _dataSource.CreateCommand("select current_setting('server_version')");
        return (string)(await cmd.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Cria ou atualiza a estrutura; com acesso restrito, só confere a existente e vincula este coletor ao usuário do banco.</summary>
    /// <returns>Verdadeiro quando o acesso é restrito.</returns>
    /// <exception cref="ArgumentException">Estrutura mais antiga que a exigida.</exception>
    public async Task<bool> EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        await using var check = _dataSource.CreateCommand(
            "select coalesce(not has_schema_privilege(to_regnamespace('argus')::oid, 'CREATE'), false)");
        if (!(bool)(await check.ExecuteScalarAsync(cancellationToken))!)
        {
            await using var create = _dataSource.CreateCommand(ReplicaSchema.Sql);
            await create.ExecuteNonQueryAsync(cancellationToken);
            return false;
        }

        await using var claim = _dataSource.CreateCommand("select argus.claim_collector(@c)");
        claim.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
        var version = (int)(await claim.ExecuteScalarAsync(cancellationToken))!;
        if (version < ReplicaSchema.Version)
            throw new ArgumentException($"A estrutura do Supabase está na versão {version} e este coletor exige a {ReplicaSchema.Version}. Atualize o script do acesso restrito.");
        return true;
    }

    public Task UpsertCollectorAsync(string machineName, string? appVersion, DateTime nowUtc, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.collectors (id, machine_name, app_version, last_sync_utc) values (@c, @m, @v, @n)
            on conflict (id) do update set machine_name = excluded.machine_name, app_version = excluded.app_version, last_sync_utc = excluded.last_sync_utc
            """, cancellationToken, P("m", machineName), P("v", appVersion), P("n", Utc(nowUtc)));

    /// <summary>Espelha as câmeras: atualiza as existentes e remove as excluídas localmente.</summary>
    public Task SyncCamerasAsync(IReadOnlyList<Camera> cameras, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.cameras (collector_id, id, name, host, rtsp_port, https_port, created_at_utc, last_confirmed_contact_utc)
            select @c, * from unnest(@id, @name, @host, @rtsp, @https, @created, @contact)
            on conflict (collector_id, id) do update set name = excluded.name, host = excluded.host, rtsp_port = excluded.rtsp_port,
                https_port = excluded.https_port, created_at_utc = excluded.created_at_utc, last_confirmed_contact_utc = excluded.last_confirmed_contact_utc;
            delete from argus.cameras where collector_id = @c and not (id = any(@id));
            """, cancellationToken,
            P("id", cameras.Select(x => x.Id).ToArray()), P("name", cameras.Select(x => x.Name).ToArray()), P("host", cameras.Select(x => x.Host).ToArray()),
            P("rtsp", cameras.Select(x => x.RtspPort).ToArray()), P("https", cameras.Select(x => x.HttpsPort).ToArray()),
            P("created", cameras.Select(x => Utc(x.CreatedAtUtc)).ToArray()), P("contact", cameras.Select(x => Utc(x.LastConfirmedContactUtc)).ToArray()));

    /// <summary>Espelha os vínculos cenário → doca.</summary>
    public Task SyncDockMappingsAsync(IReadOnlyList<DockMapping> mappings, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.dock_mappings (collector_id, id, camera_id, scenario_key, dock_code, valid_from_utc, valid_to_utc)
            select @c, * from unnest(@id, @camera, @scenario, @dock, @from, @to)
            on conflict (collector_id, id) do update set camera_id = excluded.camera_id, scenario_key = excluded.scenario_key,
                dock_code = excluded.dock_code, valid_from_utc = excluded.valid_from_utc, valid_to_utc = excluded.valid_to_utc;
            delete from argus.dock_mappings where collector_id = @c and not (id = any(@id));
            """, cancellationToken,
            P("id", mappings.Select(x => x.Id).ToArray()), P("camera", mappings.Select(x => x.CameraId).ToArray()),
            P("scenario", mappings.Select(x => x.ScenarioKey).ToArray()), P("dock", mappings.Select(x => x.DockCode).ToArray()),
            P("from", mappings.Select(x => Utc(x.ValidFromUtc)).ToArray()), P("to", mappings.Select(x => Utc(x.ValidToUtc)).ToArray()));

    /// <summary>Espelha as docas dos vínculos com a situação ativa/desativada.</summary>
    public Task SyncDocksAsync(IReadOnlyList<(string Code, bool Enabled, DateTime? UpdatedAtUtc)> docks, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.docks (collector_id, dock_code, enabled, updated_at_utc)
            select @c, * from unnest(@code, @enabled, @updated)
            on conflict (collector_id, dock_code) do update set enabled = excluded.enabled, updated_at_utc = excluded.updated_at_utc;
            delete from argus.docks where collector_id = @c and not (dock_code = any(@code));
            """, cancellationToken,
            P("code", docks.Select(x => x.Code).ToArray()), P("enabled", docks.Select(x => x.Enabled).ToArray()),
            P("updated", docks.Select(x => Utc(x.UpdatedAtUtc)).ToArray()));

    /// <summary>Atualiza as sessões de coleta (contadores e estado mudam durante a coleta).</summary>
    public Task UpsertSessionsAsync(IReadOnlyList<CaptureSession> sessions, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.capture_sessions (collector_id, id, camera_id, profile, filters, duration_mode, created_at_utc, started_at_utc, ends_at_utc,
                finished_at_utc, state, state_reason, messages_received, messages_persisted, events_normalized, parse_failures, messages_excluded,
                messages_lost, reconnections, health, health_message)
            select @c, s.id, s.camera, s.profile, s.filters::jsonb, s.mode, s.created, s.started, s.ends, s.finished, s.state, s.reason, s.received,
                s.persisted, s.normalized, s.failures, s.excluded, s.lost, s.reconnections, s.health, s.health_message
            from unnest(@id, @camera, @profile, @filters, @mode, @created, @started, @ends, @finished, @state, @reason, @received, @persisted,
                @normalized, @failures, @excluded, @lost, @reconnections, @health, @health_message)
                as s(id, camera, profile, filters, mode, created, started, ends, finished, state, reason, received, persisted, normalized, failures,
                     excluded, lost, reconnections, health, health_message)
            on conflict (collector_id, id) do update set profile = excluded.profile, filters = excluded.filters, duration_mode = excluded.duration_mode,
                started_at_utc = excluded.started_at_utc, ends_at_utc = excluded.ends_at_utc, finished_at_utc = excluded.finished_at_utc,
                state = excluded.state, state_reason = excluded.state_reason, messages_received = excluded.messages_received,
                messages_persisted = excluded.messages_persisted, events_normalized = excluded.events_normalized, parse_failures = excluded.parse_failures,
                messages_excluded = excluded.messages_excluded, messages_lost = excluded.messages_lost, reconnections = excluded.reconnections,
                health = excluded.health, health_message = excluded.health_message
            """, cancellationToken,
            P("id", sessions.Select(x => x.Id).ToArray()), P("camera", sessions.Select(x => x.CameraId).ToArray()),
            P("profile", sessions.Select(x => x.Profile).ToArray()), P("filters", sessions.Select(x => x.FiltersJson).ToArray()),
            P("mode", sessions.Select(x => x.DurationMode.ToString()).ToArray()), P("created", sessions.Select(x => Utc(x.CreatedAtUtc)).ToArray()),
            P("started", sessions.Select(x => Utc(x.StartedAtUtc)).ToArray()), P("ends", sessions.Select(x => Utc(x.EndsAtUtc)).ToArray()),
            P("finished", sessions.Select(x => Utc(x.FinishedAtUtc)).ToArray()), P("state", sessions.Select(x => x.State.ToString()).ToArray()),
            P("reason", sessions.Select(x => x.StateReason).ToArray()), P("received", sessions.Select(x => x.MessagesReceived).ToArray()),
            P("persisted", sessions.Select(x => x.MessagesPersisted).ToArray()), P("normalized", sessions.Select(x => x.EventsNormalized).ToArray()),
            P("failures", sessions.Select(x => x.ParseFailures).ToArray()), P("excluded", sessions.Select(x => x.MessagesExcluded).ToArray()),
            P("lost", sessions.Select(x => x.MessagesLost).ToArray()), P("reconnections", sessions.Select(x => x.Reconnections).ToArray()),
            P("health", sessions.Select(x => x.Health.ToString()).ToArray()), P("health_message", sessions.Select(x => x.HealthMessage).ToArray()));

    /// <summary>Insere eventos com os itens em JSON; reenvio do mesmo evento é ignorado.</summary>
    public Task InsertEventsAsync(IReadOnlyList<MetadataEvent> events, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.metadata_events (collector_id, id, raw_message_id, notification_index, kind, camera_id, capture_session_id, received_at_utc,
                camera_time_raw, camera_time_utc, topic, operation, analytics_device, scenario_key, analytics_event_type, items)
            select @c, e.id, e.raw, e.idx, e.kind, e.camera, e.session, e.received, e.time_raw, e.time, e.topic, e.op, e.device, e.scenario, e.type, e.items::jsonb
            from unnest(@id, @raw, @idx, @kind, @camera, @session, @received, @time_raw, @time, @topic, @op, @device, @scenario, @type, @items)
                as e(id, raw, idx, kind, camera, session, received, time_raw, time, topic, op, device, scenario, type, items)
            on conflict (collector_id, id) do nothing
            """, cancellationToken,
            P("id", events.Select(x => x.Id).ToArray()), P("raw", events.Select(x => x.RawMessageId).ToArray()),
            P("idx", events.Select(x => x.NotificationIndex).ToArray()), P("kind", events.Select(x => x.Kind.ToString()).ToArray()),
            P("camera", events.Select(x => x.CameraId).ToArray()), P("session", events.Select(x => x.CaptureSessionId).ToArray()),
            P("received", events.Select(x => Utc(x.ReceivedAtUtc)).ToArray()), P("time_raw", events.Select(x => x.CameraTimeRaw).ToArray()),
            P("time", events.Select(x => Utc(x.CameraTimeUtc)).ToArray()), P("topic", events.Select(x => x.Topic).ToArray()),
            P("op", events.Select(x => x.Operation.ToString()).ToArray()), P("device", events.Select(x => x.AnalyticsDevice).ToArray()),
            P("scenario", events.Select(x => x.ScenarioKey).ToArray()), P("type", events.Select(x => x.AnalyticsEventType).ToArray()),
            P("items", events.Select(ItemsJson).ToArray()));

    /// <summary>Atualiza os alertas (a situação do envio muda depois de criados).</summary>
    public Task UpsertNotificationsAsync(IReadOnlyList<DockNotification> notifications, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.dock_notifications (collector_id, id, camera_id, dock_code, stay_start_utc, level, reached_level, triggered_at_utc,
                duration_seconds, created_at_utc, status, attempts, sent_at_utc, recipients, last_error)
            select @c, * from unnest(@id, @camera, @dock, @stay, @level, @reached, @triggered, @duration, @created, @status, @attempts, @sent, @recipients, @error)
            on conflict (collector_id, id) do update set status = excluded.status, attempts = excluded.attempts, sent_at_utc = excluded.sent_at_utc,
                recipients = excluded.recipients, last_error = excluded.last_error
            """, cancellationToken,
            P("id", notifications.Select(x => x.Id).ToArray()), P("camera", notifications.Select(x => x.CameraId).ToArray()),
            P("dock", notifications.Select(x => x.DockCode).ToArray()), P("stay", notifications.Select(x => Utc(x.StayStartUtc)).ToArray()),
            P("level", notifications.Select(x => x.Level).ToArray()), P("reached", notifications.Select(x => x.ReachedLevel).ToArray()),
            P("triggered", notifications.Select(x => Utc(x.TriggeredAtUtc)).ToArray()), P("duration", notifications.Select(x => x.DurationSeconds).ToArray()),
            P("created", notifications.Select(x => Utc(x.CreatedAtUtc)).ToArray()), P("status", notifications.Select(x => x.Status.ToString()).ToArray()),
            P("attempts", notifications.Select(x => x.Attempts).ToArray()), P("sent", notifications.Select(x => Utc(x.SentAtUtc)).ToArray()),
            P("recipients", notifications.Select(x => x.Recipients).ToArray()), P("error", notifications.Select(x => x.LastError).ToArray()));

    /// <summary>
    /// Substitui as permanências que começam a partir do início do ciclo (ou da entrada da que está em andamento na doca) pelo cálculo
    /// atual: as abertas são atualizadas e as que deixaram de existir (ocupação curta que não passou da duração mínima) são removidas.
    /// Nas docas recalculadas desde a entrada, também sai a linha que começa antes dessa entrada e ainda a cobre: é a mesma permanência
    /// gravada com outro início (mudança de versão ou de configuração), e ficaria duplicada.
    /// </summary>
    public Task ReplaceStaysAsync(ReplicaStayBatch batch, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var stays = batch.Stays;
        return ExecuteAsync("""
            delete from argus.dock_stays d where d.collector_id = @c
                and (d.start_utc >= coalesce((select min(f.start) from unnest(@from_camera, @from_dock, @from_start) as f(camera, dock, start)
                                              where f.camera = d.camera_id and f.dock = d.dock_code), @from)
                     -- Doca recalculada desde a entrada: a linha que ainda cobre essa entrada é a mesma permanência com o início antigo.
                     or d.end_utc > (select min(f.start) from unnest(@from_camera, @from_dock, @from_start) as f(camera, dock, start)
                                     where f.camera = d.camera_id and f.dock = d.dock_code))
                and not exists (select 1 from unnest(@camera, @dock, @start) as k(camera, dock, start)
                                where k.camera = d.camera_id and k.dock = d.dock_code and k.start = d.start_utc);
            insert into argus.dock_stays (collector_id, camera_id, dock_code, start_utc, end_utc, duration_seconds, level, end_status, start_uncertain,
                drops_merged, longest_drop_seconds, gap_tolerance_seconds, minimum_duration_seconds, updated_at_utc)
            select @c, s.camera, s.dock, s.start, s.end_utc, s.duration, s.level, s.end_status, s.uncertain, s.drops, s.longest, @tolerance, @minimum, @now
            from unnest(@camera, @dock, @start, @end, @duration, @level, @end_status, @uncertain, @drops, @longest)
                as s(camera, dock, start, end_utc, duration, level, end_status, uncertain, drops, longest)
            on conflict (collector_id, camera_id, dock_code, start_utc) do update set end_utc = excluded.end_utc, duration_seconds = excluded.duration_seconds,
                level = excluded.level, end_status = excluded.end_status, start_uncertain = excluded.start_uncertain, drops_merged = excluded.drops_merged,
                longest_drop_seconds = excluded.longest_drop_seconds, gap_tolerance_seconds = excluded.gap_tolerance_seconds,
                minimum_duration_seconds = excluded.minimum_duration_seconds, updated_at_utc = excluded.updated_at_utc
            """, cancellationToken,
            P("from", Utc(batch.FromUtc)), P("now", Utc(nowUtc)), P("tolerance", batch.Parameters.GapToleranceSeconds),
            P("minimum", batch.Parameters.MinimumDurationSeconds),
            P("from_camera", batch.Docks.Select(x => x.CameraId).ToArray()), P("from_dock", batch.Docks.Select(x => x.DockCode).ToArray()),
            P("from_start", batch.Docks.Select(x => Utc(x.FromUtc)).ToArray()),
            P("camera", stays.Select(x => x.CameraId).ToArray()), P("dock", stays.Select(x => x.DockCode).ToArray()),
            P("start", stays.Select(x => Utc(x.StartUtc)).ToArray()), P("end", stays.Select(x => Utc(x.EndUtc)).ToArray()),
            P("duration", stays.Select(x => x.DurationSeconds).ToArray()), P("level", stays.Select(x => x.Level).ToArray()),
            P("end_status", stays.Select(x => x.End.ToString()).ToArray()), P("uncertain", stays.Select(x => x.StartUncertain).ToArray()),
            P("drops", stays.Select(x => x.DropsMerged).ToArray()), P("longest", stays.Select(x => x.LongestDropSeconds).ToArray()));
    }

    /// <summary>
    /// Envio leve: grava por cima a última permanência de cada doca e apaga as abertas que deixaram de existir (descartadas por durarem
    /// menos que o mínimo). Não toca no restante; o ciclo completo de <see cref="ReplaceStaysAsync"/> corrige qualquer diferença.
    /// </summary>
    public Task UpsertLiveStaysAsync(IReadOnlyList<DockStay> stays, IReadOnlyList<(int CameraId, string DockCode, DateTime StartUtc)> vanished,
        DockStayParameters parameters, DateTime nowUtc, CancellationToken cancellationToken) => ExecuteAsync("""
            delete from argus.dock_stays d where d.collector_id = @c and d.end_status = 'Open'
                and exists (select 1 from unnest(@gone_camera, @gone_dock, @gone_start) as g(camera, dock, start)
                            where g.camera = d.camera_id and g.dock = d.dock_code and g.start = d.start_utc);
            insert into argus.dock_stays (collector_id, camera_id, dock_code, start_utc, end_utc, duration_seconds, level, end_status, start_uncertain,
                drops_merged, longest_drop_seconds, gap_tolerance_seconds, minimum_duration_seconds, updated_at_utc)
            select @c, s.camera, s.dock, s.start, s.end_utc, s.duration, s.level, s.end_status, s.uncertain, s.drops, s.longest, @tolerance, @minimum, @now
            from unnest(@camera, @dock, @start, @end, @duration, @level, @end_status, @uncertain, @drops, @longest)
                as s(camera, dock, start, end_utc, duration, level, end_status, uncertain, drops, longest)
            on conflict (collector_id, camera_id, dock_code, start_utc) do update set end_utc = excluded.end_utc, duration_seconds = excluded.duration_seconds,
                level = excluded.level, end_status = excluded.end_status, start_uncertain = excluded.start_uncertain, drops_merged = excluded.drops_merged,
                longest_drop_seconds = excluded.longest_drop_seconds, updated_at_utc = excluded.updated_at_utc
            """, cancellationToken,
            P("now", Utc(nowUtc)), P("tolerance", parameters.GapToleranceSeconds), P("minimum", parameters.MinimumDurationSeconds),
            P("gone_camera", vanished.Select(x => x.CameraId).ToArray()), P("gone_dock", vanished.Select(x => x.DockCode).ToArray()),
            P("gone_start", vanished.Select(x => Utc(x.StartUtc)).ToArray()),
            P("camera", stays.Select(x => x.CameraId).ToArray()), P("dock", stays.Select(x => x.DockCode).ToArray()),
            P("start", stays.Select(x => Utc(x.StartUtc)).ToArray()), P("end", stays.Select(x => Utc(x.EndUtc)).ToArray()),
            P("duration", stays.Select(x => x.DurationSeconds).ToArray()), P("level", stays.Select(x => x.Level).ToArray()),
            P("end_status", stays.Select(x => x.End.ToString()).ToArray()), P("uncertain", stays.Select(x => x.StartUncertain).ToArray()),
            P("drops", stays.Select(x => x.DropsMerged).ToArray()), P("longest", stays.Select(x => x.LongestDropSeconds).ToArray()));

    /// <summary>
    /// Verdadeiro quando o usuário do banco pode gravar as tabelas de placas. O acesso restrito criado antes da 1.0.22 não tem essas
    /// permissões: as placas ficam só no coletor até o script do acesso restrito ser rodado de novo, e o restante da réplica segue.
    /// </summary>
    public async Task<bool> CanWritePlatesAsync(CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand("""
            select to_regclass('argus.plate_reads') is not null and to_regclass('argus.plate_dock_links') is not null
                and has_table_privilege('argus.plate_reads', 'INSERT, UPDATE') and has_table_privilege('argus.plate_dock_links', 'INSERT, UPDATE, DELETE')
            """);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Espelha os vínculos câmera LPV → doca.</summary>
    public Task SyncPlateLinksAsync(IReadOnlyList<PlateDockLink> links, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.plate_dock_links (collector_id, id, camera_id, area, dock_code, start_capture, valid_from_utc, valid_to_utc)
            select @c, * from unnest(@id, @camera, @area, @dock, @start, @from, @to)
            on conflict (collector_id, id) do update set camera_id = excluded.camera_id, area = excluded.area, dock_code = excluded.dock_code,
                start_capture = excluded.start_capture, valid_from_utc = excluded.valid_from_utc, valid_to_utc = excluded.valid_to_utc;
            delete from argus.plate_dock_links where collector_id = @c and not (id = any(@id));
            """, cancellationToken,
            P("id", links.Select(x => x.Id).ToArray()), P("camera", links.Select(x => x.CameraId).ToArray()),
            P("area", links.Select(x => x.Area).ToArray()), P("dock", links.Select(x => x.DockCode).ToArray()),
            P("start", links.Select(x => x.StartCapture).ToArray()), P("from", links.Select(x => Utc(x.ValidFromUtc)).ToArray()),
            P("to", links.Select(x => Utc(x.ValidToUtc)).ToArray()));

    /// <summary>Grava as leituras de placa; a doca de uma leitura já enviada é atualizada (vínculo criado ou encerrado depois).</summary>
    public Task UpsertPlateReadsAsync(IReadOnlyList<PlateRead> reads, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            insert into argus.plate_reads (collector_id, id, camera_id, capture_session_id, time_utc, received_at_utc, topic, plate, plate_normalized,
                event_type, country, region, area, direction, list_name, confidence, vehicle_id, dock_code, plate_dock_link_id)
            select @c, * from unnest(@id, @camera, @session, @time, @received, @topic, @plate, @normalized, @type, @country, @region, @area,
                @direction, @list, @confidence, @vehicle, @dock, @link)
            on conflict (collector_id, id) do update set dock_code = excluded.dock_code, plate_dock_link_id = excluded.plate_dock_link_id
            """, cancellationToken,
            P("id", reads.Select(x => x.Id).ToArray()), P("camera", reads.Select(x => x.CameraId).ToArray()),
            P("session", reads.Select(x => x.CaptureSessionId).ToArray()), P("time", reads.Select(x => Utc(x.TimeUtc)).ToArray()),
            P("received", reads.Select(x => Utc(x.ReceivedAtUtc)).ToArray()), P("topic", reads.Select(x => x.Topic).ToArray()),
            P("plate", reads.Select(x => x.Plate).ToArray()), P("normalized", reads.Select(x => x.PlateNormalized).ToArray()),
            P("type", reads.Select(x => x.EventType).ToArray()), P("country", reads.Select(x => x.Country).ToArray()),
            P("region", reads.Select(x => x.Region).ToArray()), P("area", reads.Select(x => x.Area).ToArray()),
            P("direction", reads.Select(x => x.Direction).ToArray()), P("list", reads.Select(x => x.ListName).ToArray()),
            P("confidence", reads.Select(x => x.Confidence).ToArray()), P("vehicle", reads.Select(x => x.VehicleId).ToArray()),
            P("dock", reads.Select(x => x.DockCode).ToArray()), P("link", reads.Select(x => x.PlateDockLinkId).ToArray()));

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params NpgsqlParameter[] parameters)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var statement in sql.Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var command = new NpgsqlBatchCommand(statement.TrimEnd(';'));
            command.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = _collectorId });
            foreach (var p in parameters)
                command.Parameters.Add(p.Clone());
            batch.BatchCommands.Add(command);
        }
        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static NpgsqlParameter P<T>(string name, T value) => value switch
    {
        DateTime[] or DateTime?[] => new NpgsqlParameter<T>(name, NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { TypedValue = value },
        DateTime or null when typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTime?) => new NpgsqlParameter<T>(name, NpgsqlDbType.TimestampTz) { TypedValue = value },
        _ => new NpgsqlParameter<T>(name, value),
    };

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? value) => value is null ? null : Utc(value.Value);

    private static string ItemsJson(MetadataEvent e) => JsonSerializer.Serialize(
        e.Items.OrderBy(i => i.Group).ThenBy(i => i.Ordinal)
            .Select(i => new { group = i.Group.ToString(), i.Ordinal, i.Name, i.Value, element = i.IsElementItem }), Json);
}
