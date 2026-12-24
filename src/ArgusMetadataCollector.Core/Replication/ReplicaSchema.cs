namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Estrutura da réplica no Postgres, no esquema <c>argus</c>.</summary>
/// <remarks>
/// Fora do esquema <c>public</c>, as tabelas não ficam expostas pela API REST do Supabase; o RLS ligado sem políticas bloqueia
/// os papéis <c>anon</c> e <c>authenticated</c> mesmo que o esquema seja exposto depois. Todas as chaves incluem
/// <c>collector_id</c>, para que vários coletores usem o mesmo projeto sem colisão de Ids. Os comandos são idempotentes.
/// </remarks>
public static class ReplicaSchema
{
    public const int Version = 2;

    public const string Sql = """
        create schema if not exists argus;

        create table if not exists argus.schema_info (
            id int primary key default 1 check (id = 1),
            version int not null,
            updated_at_utc timestamptz not null default now());

        create table if not exists argus.collectors (
            id uuid primary key,
            machine_name text not null,
            app_version text,
            first_seen_utc timestamptz not null default now(),
            last_sync_utc timestamptz not null);

        create table if not exists argus.cameras (
            collector_id uuid not null,
            id int not null,
            name text not null,
            host text not null,
            rtsp_port int not null,
            https_port int not null,
            created_at_utc timestamptz not null,
            last_confirmed_contact_utc timestamptz,
            primary key (collector_id, id));

        create table if not exists argus.dock_mappings (
            collector_id uuid not null,
            id int not null,
            camera_id int not null,
            scenario_key text not null,
            dock_code text not null,
            valid_from_utc timestamptz not null,
            valid_to_utc timestamptz,
            primary key (collector_id, id));

        create table if not exists argus.docks (
            collector_id uuid not null,
            dock_code text not null,
            enabled boolean not null,
            updated_at_utc timestamptz,
            primary key (collector_id, dock_code));

        create table if not exists argus.capture_sessions (
            collector_id uuid not null,
            id int not null,
            camera_id int not null,
            profile text not null,
            filters jsonb not null,
            duration_mode text not null,
            created_at_utc timestamptz not null,
            started_at_utc timestamptz,
            ends_at_utc timestamptz,
            finished_at_utc timestamptz,
            state text not null,
            state_reason text,
            messages_received bigint not null,
            messages_persisted bigint not null,
            events_normalized bigint not null,
            parse_failures bigint not null,
            messages_excluded bigint not null,
            messages_lost bigint not null,
            reconnections int not null,
            health text not null,
            health_message text,
            primary key (collector_id, id));

        create table if not exists argus.metadata_events (
            collector_id uuid not null,
            id bigint not null,
            raw_message_id bigint not null,
            notification_index int not null,
            kind text not null,
            camera_id int,
            capture_session_id int,
            received_at_utc timestamptz not null,
            camera_time_raw text,
            camera_time_utc timestamptz,
            topic text,
            operation text not null,
            analytics_device int,
            scenario_key text,
            analytics_event_type text,
            items jsonb not null,
            primary key (collector_id, id));
        create index if not exists ix_metadata_events_camera_time on argus.metadata_events (collector_id, camera_id, camera_time_utc);
        create index if not exists ix_metadata_events_scenario_time on argus.metadata_events (collector_id, scenario_key, camera_time_utc);

        create table if not exists argus.dock_stays (
            collector_id uuid not null,
            camera_id int not null,
            dock_code text not null,
            start_utc timestamptz not null,
            end_utc timestamptz not null,
            duration_seconds double precision not null,
            level text,
            end_status text not null,
            start_uncertain boolean not null,
            drops_merged int not null,
            longest_drop_seconds double precision not null,
            gap_tolerance_seconds int not null,
            minimum_duration_seconds int not null,
            updated_at_utc timestamptz not null,
            primary key (collector_id, camera_id, dock_code, start_utc));

        create table if not exists argus.dock_notifications (
            collector_id uuid not null,
            id bigint not null,
            camera_id int not null,
            dock_code text not null,
            stay_start_utc timestamptz not null,
            level text not null,
            reached_level text,
            triggered_at_utc timestamptz not null,
            duration_seconds double precision not null,
            created_at_utc timestamptz not null,
            status text not null,
            attempts int not null,
            sent_at_utc timestamptz,
            recipients text,
            last_error text,
            primary key (collector_id, id));

        create table if not exists argus.plate_dock_links (
            collector_id uuid not null,
            id int not null,
            camera_id int not null,
            area text,
            dock_code text not null,
            start_capture boolean not null,
            valid_from_utc timestamptz not null,
            valid_to_utc timestamptz,
            primary key (collector_id, id));

        create table if not exists argus.plate_reads (
            collector_id uuid not null,
            id bigint not null,
            camera_id int,
            capture_session_id int,
            time_utc timestamptz not null,
            received_at_utc timestamptz not null,
            topic text,
            plate text not null,
            plate_normalized text not null,
            event_type text,
            country text,
            region text,
            area text,
            direction text,
            list_name text,
            confidence double precision,
            vehicle_id text,
            dock_code text,
            plate_dock_link_id int,
            primary key (collector_id, id));
        create index if not exists ix_plate_reads_time on argus.plate_reads (collector_id, time_utc);
        create index if not exists ix_plate_reads_dock_time on argus.plate_reads (collector_id, upper(dock_code), time_utc) where dock_code is not null;
        create index if not exists ix_plate_reads_plate on argus.plate_reads (plate_normalized);

        -- Turnos e turmas (coletor 1.0.25+). A configuração é um JSON por data de início de validade; ver ShiftCalculator.
        create table if not exists argus.shift_configs (
            collector_id uuid not null,
            valid_from date not null,
            config jsonb not null,
            updated_at_utc timestamptz not null default now(),
            primary key (collector_id, valid_from));

        create table if not exists argus.shift_overrides (
            collector_id uuid not null,
            shift_date date not null,
            shift_code text not null,
            teams text[] not null,
            note text,
            updated_at_utc timestamptz not null default now(),
            primary key (collector_id, shift_date, shift_code));

        create table if not exists argus.shift_config_log (
            collector_id uuid not null,
            id bigint generated always as identity,
            changed_at_utc timestamptz not null default now(),
            action text not null,
            detail jsonb not null,
            primary key (collector_id, id));

        -- Decisões do administrador na tela Fotos (coletor 1.0.28+): juntar os tempos ou ajustar a entrada. Ver docs/decisoes-permanencias.sql.
        -- O tipo split só entra por docs/separar-caminhoes.sql, junto com a view que o aplica: o coletor confere por esta restrição.
        create table if not exists argus.stay_decisions (
            collector_id uuid not null,
            camera_id int not null,
            dock_code text not null,
            stay_start_utc timestamptz not null,
            kind text not null check (kind in ('join', 'start')),
            previous_end_utc timestamptz,
            new_start_utc timestamptz,
            active boolean not null default true,
            automatic boolean not null default false,
            score double precision,
            decided_at_utc timestamptz not null default now(),
            primary key (collector_id, camera_id, dock_code, stay_start_utc, kind));

        alter table argus.schema_info enable row level security;
        alter table argus.collectors enable row level security;
        alter table argus.cameras enable row level security;
        alter table argus.dock_mappings enable row level security;
        alter table argus.docks enable row level security;
        alter table argus.capture_sessions enable row level security;
        alter table argus.metadata_events enable row level security;
        alter table argus.dock_stays enable row level security;
        alter table argus.dock_notifications enable row level security;
        alter table argus.plate_dock_links enable row level security;
        alter table argus.plate_reads enable row level security;
        alter table argus.shift_configs enable row level security;
        alter table argus.shift_overrides enable row level security;
        alter table argus.shift_config_log enable row level security;
        alter table argus.stay_decisions enable row level security;

        insert into argus.schema_info (id, version) values (1, 2)
        on conflict (id) do update set version = greatest(argus.schema_info.version, excluded.version), updated_at_utc = now();
        """;
}
