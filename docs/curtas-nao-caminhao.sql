-- =====================================================================
-- Permanência encerrada abaixo do tempo mínimo vira "não é caminhão" automaticamente
-- Projeto Supabase: Docas. Rodar inteiro no SQL Editor, como postgres.
-- Pré-requisito: permanencias-suspeitas.sql já aplicado (o arquivo atual já traz esta mudança).
--
-- Sem decisão de uma pessoa, a regra do tempo passa a ser:
--   * atingiu o mínimo: normal (caminhão)
--   * em andamento abaixo do mínimo: suspect
--   * encerrada abaixo do mínimo: not_truck
-- A coluna nova reviewed diz se a classificação foi decidida por uma pessoa.
-- Não grava decisões: se o mínimo mudar, tudo é reclassificado. Os indicadores não mudam.
-- Pode ser rodado de novo.
-- =====================================================================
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
       case when rv.decision is not null then rv.decision
            when round(s.duration_seconds) >= s.min_seconds then 'normal'
            when s.end_status = 'Open' then 'suspect'
            else 'not_truck' end as analysis,
       case when rv.decision is not null then rv.decision = 'truck'
            else round(s.duration_seconds) >= s.min_seconds end as counts,
       rv.decision is not null as reviewed
from org.v_stays_merged s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id
-- A decisão pode ter sido dada a qualquer pedaço, antes de ele ser unido: vale a última
left join lateral (select x.decision from org.stay_reviews x
                   where x.collector_id = s.collector_id and x.camera_id = s.camera_id and x.dock_code = s.dock_code
                     and x.start_utc between s.start_utc and s.end_utc
                   order by x.reviewed_at desc limit 1) rv on true;

notify pgrst, 'reload schema';
commit;

-- Conferência: suspect só enquanto a permanência está em andamento
select analysis, reviewed, counts, end_status, count(*) as permanencias
from public.v_dock_stays group by 1, 2, 3, 4 order by 1, 2, 4;
