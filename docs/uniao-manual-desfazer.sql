-- Desfaz uniao-manual.sql: as permanências unidas voltam a aparecer separadas.
-- A view volta à de juntar-pedacos-90s.sql (regra dos pedaços de 60 a 90 s continua valendo).
begin;
set local lock_timeout = '5s';

-- Igual à de juntar-pedacos-90s.sql
create or replace view org.v_stays_merged with (security_invoker = true) as
with base as (
  select s.collector_id, s.camera_id, s.dock_code, s.start_utc, s.end_utc, s.duration_seconds, s.level, s.end_status, s.start_uncertain,
         s.drops_merged, s.longest_drop_seconds, s.gap_tolerance_seconds, s.minimum_duration_seconds, s.updated_at_utc,
         coalesce(r.min_truck_seconds, 600) as min_seconds,
         coalesce(r.merge_gap_seconds, 60) as gap_seconds,
         coalesce(r.fragment_gap_seconds, 90) as fragment_gap_seconds,
         max(s.end_utc) over (partition by s.collector_id, s.camera_id, s.dock_code order by s.start_utc
                              rows between unbounded preceding and 1 preceding) as prev_end
  from argus.dock_stays s
  left join org.collector_sites cs on cs.collector_id = s.collector_id
  left join org.stay_rules r on r.site_id = cs.site_id
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
), marked as (
  select b.*,
         sum(case when b.prev_end is null or b.start_utc > b.prev_end + make_interval(secs => b.gap_seconds) then 1 else 0 end)
           over (partition by b.collector_id, b.camera_id, b.dock_code order by b.start_utc) as grp
  from base b
), grouped as (
  select m.collector_id, m.camera_id, m.dock_code, m.grp,
         min(m.start_utc) as start_utc,
         max(m.end_utc) as end_utc,
         (array_agg(m.end_status order by m.end_utc desc, m.updated_at_utc desc, m.start_utc))[1] as end_status,
         (array_agg(m.start_uncertain order by m.start_utc))[1] as start_uncertain,
         (coalesce(sum(m.drops_merged) filter (where m.prev_end is null or m.start_utc >= m.prev_end), 0)
          + count(*) filter (where m.start_utc >= m.prev_end and m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds)))::integer as drops_merged,
         greatest(max(m.longest_drop_seconds),
                  max(extract(epoch from m.start_utc - m.prev_end)) filter (where m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds))::double precision)
           as longest_drop_seconds,
         max(m.gap_tolerance_seconds) as gap_tolerance_seconds,
         max(m.minimum_duration_seconds) as minimum_duration_seconds,
         max(m.updated_at_utc) as updated_at_utc,
         max(m.min_seconds) as min_seconds,
         max(m.fragment_gap_seconds) as fragment_gap_seconds
  from marked m
  group by m.collector_id, m.camera_id, m.dock_code, m.grp
), chained as (
  select g.*,
         lag(g.end_utc) over w as prev_end,
         lag(extract(epoch from g.end_utc - g.start_utc)) over w as prev_seconds
  from grouped g
  window w as (partition by g.collector_id, g.camera_id, g.dock_code order by g.start_utc)
), marked2 as (
  select c.*,
         (c.prev_end is not null and c.start_utc <= c.prev_end + make_interval(secs => c.fragment_gap_seconds)
          and c.prev_seconds < c.min_seconds) as joins_previous
  from chained c
), regrouped0 as (
  select m.*, sum(case when m.joins_previous then 0 else 1 end)
           over (partition by m.collector_id, m.camera_id, m.dock_code order by m.start_utc) as grp2
  from marked2 m
), regrouped as (
  -- Só junta quando o conjunto tem uma parte de caminhão (min_truck_seconds ou mais): pedaços só curtos continuam separados.
  select r.*,
         case when max(extract(epoch from r.end_utc - r.start_utc)) over (partition by r.collector_id, r.camera_id, r.dock_code, r.grp2) >= r.min_seconds
              then 'j' || r.grp2 else 'g' || r.grp end as grp_final
  from regrouped0 r
), final as (
  select r.collector_id, r.camera_id, r.dock_code,
         min(r.start_utc) as start_utc,
         max(r.end_utc) as end_utc,
         (array_agg(r.end_status order by r.end_utc desc, r.updated_at_utc desc))[1] as end_status,
         (array_agg(r.start_uncertain order by r.start_utc))[1] as start_uncertain,
         (sum(r.drops_merged) + count(*) filter (where r.joins_previous and r.grp_final like 'j%'))::integer as drops_merged,
         greatest(max(r.longest_drop_seconds),
                  max(extract(epoch from r.start_utc - r.prev_end)) filter (where r.joins_previous and r.grp_final like 'j%')::double precision) as longest_drop_seconds,
         max(r.gap_tolerance_seconds) as gap_tolerance_seconds,
         max(r.minimum_duration_seconds) as minimum_duration_seconds,
         max(r.updated_at_utc) as updated_at_utc,
         max(r.min_seconds) as min_seconds
  from regrouped r
  group by r.collector_id, r.camera_id, r.dock_code, r.grp_final
)
select f.collector_id, f.camera_id, f.dock_code, f.start_utc, f.end_utc, f.end_status, f.start_uncertain, f.drops_merged, f.longest_drop_seconds,
       f.gap_tolerance_seconds, f.minimum_duration_seconds, f.updated_at_utc, f.min_seconds, d.duration_seconds,
       case
         when d.duration_seconds >= 4260 then 'Roxo'
         when d.duration_seconds >= 3360 then 'Vermelho'
         when d.duration_seconds >= 2460 then 'Laranja'
         when d.duration_seconds >= 30 then 'Amarelo'
       end as level
from final f
cross join lateral (select extract(epoch from f.end_utc - f.start_utc)::double precision as duration_seconds) d;

create or replace function public.atualizar_relatorios_revisados()
returns int language plpgsql security definer set search_path = public as $$
declare v_semana date; v_total int := 0;
begin
  for v_semana in
    select w.week_start from public.weekly_reports w
    where exists (select 1 from org.stay_reviews r
                  join org.collector_sites cs on cs.collector_id = r.collector_id
                  join org.sites s on s.id = cs.site_id and s.public_panel
                  where r.reviewed_at > w.generated_at
                    -- a semana seguinte compara com esta
                    and (r.start_utc at time zone 'America/Sao_Paulo')::date between w.week_start - 7 and w.week_end)
       or (w.week_start >= (now() at time zone 'America/Sao_Paulo')::date - 35
           and exists (select 1 from org.stay_rules r join org.sites s on s.id = r.site_id and s.public_panel
                       where r.updated_at > w.generated_at))
    order by w.week_start
  loop
    perform public.gerar_relatorio_semanal(v_semana);
    v_total := v_total + 1;
  end loop;
  return v_total;
end $$;


drop function if exists org.join_stay(text, timestamp, boolean);
drop function if exists org.list_stays(text);
drop table if exists org.stay_joins;

commit;
