-- =====================================================================
-- Decisões de junção e de entrada tomadas no Argus Collector (1.0.28+), 22/12/2026. Supabase Docas, rodar inteiro como postgres.
-- Pré-requisitos: juntar-pedacos-90s.sql e uniao-manual.sql já aplicados.
--
-- Na tela Fotos do Collector, o administrador decide se duas permanências são o mesmo caminhão ("Juntar os tempos") ou se o
-- caminhão já estava na doca antes ("Ajustar a entrada"). O Collector grava a decisão em argus.stay_decisions pela conexão da
-- réplica; a view abaixo aplica as decisões ativas. Os dados de argus.dock_stays não mudam: desfazer desativa a decisão.
--   kind = 'join':  a permanência que começou em stay_start_utc continua a anterior (como org.stay_joins).
--   kind = 'start': a permanência que começou em stay_start_utc passa a começar em new_start_utc.
-- A comparação aceita até 2 s de diferença na entrada. O tempo real (sinalizador e overlay) não muda.
-- Pode ser rodado de novo. Desfazer: decisoes-permanencias-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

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
alter table argus.stay_decisions enable row level security;
revoke all on argus.stay_decisions from anon, authenticated;
grant select on argus.stay_decisions to anon, authenticated;
drop policy if exists lovable_read on argus.stay_decisions;
create policy lovable_read on argus.stay_decisions for select to anon, authenticated
  using (collector_id = any ((select org.visible_collectors())::uuid[]));
do $$ begin
  -- Coletor com acesso restrito (acesso-coletor-restrito.sql): grava só as próprias decisões.
  if exists (select 1 from pg_roles where rolname = 'argus_collector') then
    execute 'grant select, insert, update, delete on argus.stay_decisions to argus_collector';
    execute 'drop policy if exists collector_own on argus.stay_decisions';
    execute 'create policy collector_own on argus.stay_decisions for all to argus_collector using (collector_id = (select org.login_collector())) with check (collector_id = (select org.login_collector()))';
  end if;
end $$;

-- Igual à de uniao-manual.sql, mais as decisões do Collector
create or replace view org.v_stays_merged with (security_invoker = true) as
with base as (
  select s.collector_id, s.camera_id, s.dock_code,
         -- entrada ajustada pelo administrador no Collector (argus.stay_decisions, kind = 'start')
         coalesce(adj.new_start_utc, s.start_utc) as start_utc,
         s.end_utc, s.duration_seconds, s.level, s.end_status, s.start_uncertain,
         s.drops_merged, s.longest_drop_seconds, s.gap_tolerance_seconds, s.minimum_duration_seconds, s.updated_at_utc,
         coalesce(r.min_truck_seconds, 600) as min_seconds,
         coalesce(r.merge_gap_seconds, 60) as gap_seconds,
         coalesce(r.fragment_gap_seconds, 90) as fragment_gap_seconds,
         max(s.end_utc) over (partition by s.collector_id, s.camera_id, s.dock_code order by coalesce(adj.new_start_utc, s.start_utc)
                              rows between unbounded preceding and 1 preceding) as prev_end,
         -- união manual: o caminhão continuou na doca no intervalo indicado
         exists (select 1 from org.stay_joins j
                 where j.active and j.collector_id = s.collector_id and j.camera_id = s.camera_id and j.dock_code = s.dock_code
                   and s.start_utc > j.from_utc and s.start_utc <= j.to_utc)
         -- junção decidida no Collector: a permanência que começou nessa hora continua a anterior
         or exists (select 1 from argus.stay_decisions d
                    where d.active and d.kind = 'join' and d.collector_id = s.collector_id and d.camera_id = s.camera_id
                      and upper(d.dock_code) = upper(s.dock_code)
                      and d.stay_start_utc between s.start_utc - interval '2 seconds' and s.start_utc + interval '2 seconds') as joined
  from argus.dock_stays s
  left join lateral (
    select min(d.new_start_utc) as new_start_utc from argus.stay_decisions d
    where d.active and d.kind = 'start' and d.collector_id = s.collector_id and d.camera_id = s.camera_id
      and upper(d.dock_code) = upper(s.dock_code) and d.new_start_utc < s.start_utc
      and d.stay_start_utc between s.start_utc - interval '2 seconds' and s.start_utc + interval '2 seconds') adj on true
  left join org.collector_sites cs on cs.collector_id = s.collector_id
  left join org.stay_rules r on r.site_id = cs.site_id
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
), marked as (
  select b.*,
         sum(case when b.prev_end is null or (not b.joined and b.start_utc > b.prev_end + make_interval(secs => b.gap_seconds)) then 1 else 0 end)
           over (partition by b.collector_id, b.camera_id, b.dock_code order by b.start_utc) as grp
  from base b
), grouped as (
  select m.collector_id, m.camera_id, m.dock_code, m.grp,
         min(m.start_utc) as start_utc,
         max(m.end_utc) as end_utc,
         (array_agg(m.end_status order by m.end_utc desc, m.updated_at_utc desc, m.start_utc))[1] as end_status,
         (array_agg(m.start_uncertain order by m.start_utc))[1] as start_uncertain,
         (coalesce(sum(m.drops_merged) filter (where m.prev_end is null or m.start_utc >= m.prev_end), 0)
          + count(*) filter (where m.start_utc >= m.prev_end and (m.joined or m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds))))::integer as drops_merged,
         greatest(max(m.longest_drop_seconds),
                  max(extract(epoch from m.start_utc - m.prev_end)) filter (where m.joined or m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds))::double precision)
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

commit;
