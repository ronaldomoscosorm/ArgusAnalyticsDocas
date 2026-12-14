-- =====================================================================
-- Desfaz permanencias-suspeitas.sql: todas as permanências voltam a contar,
-- inclusive os pedaços e as duplicatas gravadas pelo coletor.
-- Rodar no SQL Editor, como postgres.
--
-- As colunas analysis, counts e reviewed ficam em v_dock_stays com valor fixo, porque o
-- Postgres não remove colunas de uma view em uso. O painel trata isso como "sem regra".
-- As tabelas org.stay_rules e org.stay_reviews são mantidas, para não perder as decisões.
-- =====================================================================

do $$
begin
  if exists (select 1 from pg_extension where extname = 'pg_cron') then
    perform cron.unschedule(jobid) from cron.job where jobname = 'argus-relatorio-revisoes';
  end if;
end $$;

begin;
set local lock_timeout = '5s';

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
       s.updated_at_utc,
       'normal'::text as analysis,
       true as counts,
       false as reviewed
from argus.dock_stays s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id
where s.collector_id = any ((select org.visible_collectors())::uuid[]);

create or replace view public.v_dock_status with (security_invoker = true) as
with last_stay as (
  select distinct on (s.collector_id, upper(s.dock_code)) s.*
  from argus.dock_stays s
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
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
        where m.collector_id = any ((select org.visible_collectors())::uuid[])
          and m.valid_from_utc <= now() and (m.valid_to_utc is null or m.valid_to_utc > now())) dm
  join org.collector_sites cs on cs.collector_id = dm.collector_id
  join org.sites st on st.id = cs.site_id
  cross join lateral (select coalesce(
      case when st.public_panel
           then (select ds.enabled from public.dock_settings ds where ds.dock_code = dm.dock_code)
           else (select ds.enabled from org.dock_settings ds where ds.site_id = st.id and ds.dock_code = dm.dock_code) end, true) as enabled) en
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

drop view if exists org.v_stays_merged;
drop function if exists public.atualizar_relatorios_revisados();
drop function if exists public.review_stay(uuid, int, text, timestamptz, text);
drop function if exists public.set_stay_min_minutes(uuid, int);
drop view if exists public.v_stay_rules;

notify pgrst, 'reload schema';
commit;

select public.gerar_relatorio_semanal(w.week_start) from public.weekly_reports w
where w.week_start >= (now() at time zone 'America/Sao_Paulo')::date - 35 order by w.week_start;

-- Para apagar também a configuração e as decisões:
--   drop table org.stay_reviews, org.stay_rules;
