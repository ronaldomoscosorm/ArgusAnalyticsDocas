-- NÃO rode de novo depois de separacao-clientes-sites.sql: recriaria o acesso a todos os clientes.
-- Leitura para usuários autenticados
grant usage on schema argus to anon, authenticated;
grant select on argus.collectors, argus.cameras, argus.dock_mappings,
               argus.metadata_events, argus.dock_stays, argus.dock_notifications
      to anon, authenticated;

do $$
declare t text;
begin
  foreach t in array array['collectors','cameras','dock_mappings','metadata_events','dock_stays','dock_notifications'] loop
    execute format('drop policy if exists lovable_read on argus.%I', t);
    execute format('create policy lovable_read on argus.%I for select to anon, authenticated using (true)', t);
  end loop;
end $$;

-- Ativação das docas, gravada pelo painel (sem registro = ativa)
create table if not exists public.dock_settings (
    dock_code text primary key check (dock_code = upper(dock_code) and length(dock_code) between 1 and 50),
    enabled boolean not null default true,
    updated_at_utc timestamptz not null default now());
alter table public.dock_settings enable row level security;

create or replace function public.dock_settings_touch() returns trigger language plpgsql
set search_path = '' as $$
begin
  new.dock_code := upper(trim(new.dock_code));
  new.updated_at_utc := now();
  return new;
end $$;
drop trigger if exists dock_settings_touch on public.dock_settings;
create trigger dock_settings_touch before insert or update on public.dock_settings
  for each row execute function public.dock_settings_touch();

grant select, insert, update on public.dock_settings to anon, authenticated;
drop policy if exists dock_settings_read on public.dock_settings;
drop policy if exists dock_settings_insert on public.dock_settings;
drop policy if exists dock_settings_update on public.dock_settings;
create policy dock_settings_read on public.dock_settings for select to anon, authenticated using (true);
create policy dock_settings_insert on public.dock_settings for insert to anon, authenticated with check (true);
create policy dock_settings_update on public.dock_settings for update to anon, authenticated using (true) with check (true);

-- Saúde dos coletores
create or replace view public.v_collectors with (security_invoker = true) as
select id as collector_id,
       machine_name,
       app_version,
       last_sync_utc,
       last_sync_utc > now() - interval '2 minutes' as online
from argus.collectors;

-- Situação atual de cada doca com vínculo vigente, ativa ou não
drop view if exists public.v_dock_status;
create view public.v_dock_status with (security_invoker = true) as
with last_stay as (
  select distinct on (s.collector_id, upper(s.dock_code)) s.*
  from argus.dock_stays s
  order by s.collector_id, upper(s.dock_code), s.start_utc desc
), calc as (
  select dm.collector_id,
         dm.dock_code,
         en.enabled,
         l.camera_id,
         l.start_utc,
         l.end_utc,
         l.end_status,
         l.level,
         l.drops_merged,
         l.longest_drop_seconds,
         l.updated_at_utc,
         c.name as camera_name,
         co.last_sync_utc > now() - interval '2 minutes' as collector_online,
         case when l.end_status = 'Open'
              then extract(epoch from now() - l.start_utc)
              else l.duration_seconds end as live_seconds
  from (select distinct m.collector_id, upper(m.dock_code) as dock_code
        from argus.dock_mappings m
        where m.valid_from_utc <= now() and (m.valid_to_utc is null or m.valid_to_utc > now())) dm
  cross join lateral (select coalesce((select ds.enabled from public.dock_settings ds where ds.dock_code = dm.dock_code), true) as enabled) en
  join argus.collectors co on co.id = dm.collector_id
  left join last_stay l on l.collector_id = dm.collector_id and upper(l.dock_code) = dm.dock_code
  left join argus.cameras c on c.collector_id = l.collector_id and c.id = l.camera_id
)
select collector_id,
       camera_id,
       camera_name,
       dock_code,
       enabled,
       case when not enabled then 'Desativada'
            when not collector_online or end_status = 'Interrupted' then 'Sem dados'
            when end_status = 'Open' then 'Ocupada'
            else 'Livre' end as status,
       case when not enabled then null
            when end_status = 'Open' and collector_online then
              case when live_seconds >= 4260 then 'Roxo'
                   when live_seconds >= 3360 then 'Vermelho'
                   when live_seconds >= 2460 then 'Laranja'
                   when live_seconds >= 30   then 'Amarelo' end
            else 'Verde' end as current_level,
       start_utc,
       case when end_status = 'Open' then null else end_utc end as end_utc,
       round(live_seconds)::int as duration_seconds,
       level as last_computed_level,
       end_status,
       drops_merged,
       longest_drop_seconds,
       updated_at_utc
from calc;

-- Histórico de permanências
create or replace view public.v_dock_stays with (security_invoker = true) as
select s.collector_id,
       s.camera_id,
       c.name as camera_name,
       s.dock_code,
       s.start_utc,
       s.end_utc,
       round(s.duration_seconds)::int as duration_seconds,
       s.level,
       s.end_status,
       s.start_uncertain,
       s.drops_merged,
       s.longest_drop_seconds,
       s.gap_tolerance_seconds,
       s.minimum_duration_seconds,
       s.updated_at_utc
from argus.dock_stays s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id;

-- Contagens por cenário (0/1 caminhão), já com a doca do vínculo
create or replace view public.v_occupancy_counts with (security_invoker = true) as
select e.collector_id,
       e.camera_id,
       e.id as event_id,
       e.camera_time_utc,
       e.scenario_key,
       m.dock_code,
       (select i->>'value' from jsonb_array_elements(e.items) i where i->>'name' = 'scenario' limit 1) as scenario_name,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'truck' limit 1) as truck,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'total' limit 1) as total
from argus.metadata_events e
left join argus.dock_mappings m
       on m.collector_id = e.collector_id and m.camera_id = e.camera_id and m.scenario_key = e.scenario_key
      and e.camera_time_utc >= m.valid_from_utc
      and (m.valid_to_utc is null or e.camera_time_utc < m.valid_to_utc)
where e.analytics_event_type = '' and e.scenario_key <> 'ANY';

-- Disparos das regras de tempo da câmera (apenas referência)
create or replace view public.v_camera_thresholds with (security_invoker = true) as
select e.collector_id,
       e.camera_id,
       e.id as event_id,
       e.camera_time_utc,
       e.scenario_key,
       m.dock_code,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'active' limit 1) = 1 as active
from argus.metadata_events e
left join argus.dock_mappings m
       on m.collector_id = e.collector_id and m.camera_id = e.camera_id and m.scenario_key = e.scenario_key
      and e.camera_time_utc >= m.valid_from_utc
      and (m.valid_to_utc is null or e.camera_time_utc < m.valid_to_utc)
where e.analytics_event_type = 'Threshold' and e.scenario_key <> 'ANY';

-- Alertas por nível (sem destinatários nem erros)
create or replace view public.v_dock_alerts with (security_invoker = true) as
select collector_id,
       id as alert_id,
       camera_id,
       dock_code,
       stay_start_utc,
       level,
       reached_level,
       triggered_at_utc,
       round(duration_seconds)::int as duration_seconds,
       status
from argus.dock_notifications;

grant select on public.v_collectors, public.v_dock_status, public.v_dock_stays,
               public.v_occupancy_counts, public.v_camera_thresholds, public.v_dock_alerts
      to anon, authenticated;

notify pgrst, 'reload schema';
