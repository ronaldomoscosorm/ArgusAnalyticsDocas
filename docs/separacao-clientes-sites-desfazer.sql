-- Desfaz a separação por cliente e site: o painel volta a ler todos os coletores.
-- Rode antes contagem-pessoas-desfazer.sql, se a contagem de pessoas estiver aplicada.
-- Atenção: se já houver dados de outro cliente no banco, eles ficam visíveis no painel sem login.
-- O cadastro (esquema org) é mantido e pode ser reaproveitado.
begin;
set local lock_timeout = '5s';

do $$
declare t text;
begin
  foreach t in array array['collectors','cameras','dock_mappings','metadata_events','dock_stays','dock_notifications'] loop
    execute format('drop policy if exists lovable_read on argus.%I', t);
    execute format('create policy lovable_read on argus.%I for select to anon, authenticated using (true)', t);
  end loop;
end $$;
drop policy if exists weekly_reports_read on public.weekly_reports;
create policy weekly_reports_read on public.weekly_reports for select to anon, authenticated using (true);

drop function if exists public.kpi_docas_site(uuid, date, date, boolean);
drop function if exists public.heatmap_docas_site(uuid, date, date, text, boolean);
drop function if exists public.pareto_excessos_site(uuid, date, date, text, int, boolean);
drop view if exists public.v_sites, public.v_site_collectors;

create or replace view public.v_dock_stays with (security_invoker = true) as
select s.collector_id, s.camera_id, c.name as camera_name, s.dock_code, s.start_utc, s.end_utc,
       round(s.duration_seconds)::int as duration_seconds, s.level, s.end_status, s.start_uncertain, s.drops_merged,
       s.longest_drop_seconds, s.gap_tolerance_seconds, s.minimum_duration_seconds, s.updated_at_utc
from argus.dock_stays s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id;

create or replace view public.v_dock_status with (security_invoker = true) as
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

notify pgrst, 'reload schema';
commit;
