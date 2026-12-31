-- =====================================================================
-- Recálculo uniforme das permanências de uma doca a partir dos eventos brutos (31/12/2026). Supabase Docas.
-- Só leitura: não cria nem altera nada. Usado na análise de eficiência da D05 de 11 a 31/12/2026.
--
-- Por quê: a medição mudou no caminho (tolerância de 30 para 60 s em 17/12, firmware da câmera em 22/12, conferência por foto,
-- Claude e correções manuais a partir de 23/12). Para comparar dias, todas as permanências são recalculadas com a mesma regra:
--   tolerância de queda 60 s, silêncio máximo 120 s, relance isolado < 3 s (vaga vazia 15 s antes e depois e um dos lados acima
--   da tolerância), duração mínima 60 s. Caminhão = 10 min ou mais (org.stay_rules.min_truck_seconds).
-- Fica fora: conferência por foto, Claude, separações e junções manuais e o limite do cenário (coletor 1.0.42).
-- Validação: de 17 a 21/12 (mesma regra na série oficial, sem correções por foto) bate exatamente com public.v_dock_stays.
--
-- Parâmetros: troque o collector_id, a câmera, o cenário e o início (vínculo da doca em argus.dock_mappings).
-- =====================================================================

with s as (
  select coalesce(camera_time_utc, received_at_utc) t,
         case when coalesce(analytics_event_type, '') = '' then
           (select (i->>'value')::int from jsonb_array_elements(items::jsonb) i
             where i->>'name' = 'total' and i->>'value' ~ '^[0-9]+$' limit 1) end c
  from argus.metadata_events
  where collector_id = '1a4d59bb-de81-44cc-99f6-07236ec01520' and camera_id = 1 and scenario_key = '1'
    and operation <> 'Initialized' and coalesce(analytics_event_type, '') <> 'Passthrough'
    and received_at_utc >= '2026-12-11 19:40Z'
),
s2 as (select t, c, lag(t) over (order by t) pt from s),
-- trechos com dados: silêncio acima de 120 s abre um trecho novo
seg as (select t, c, sum(case when pt is null or t - pt > interval '120 s' then 1 else 0 end) over (order by t) sg from s2),
segb as (select sg, min(t) s0, max(t) s1 from seg group by sg),
cnt as (select t, sg, c > 0 occ, lag(c > 0) over (partition by sg order by t) pocc from seg where c is not null),
tr as (select t, sg, occ from cnt where (occ and not coalesce(pocc, false)) or (not occ and pocc)),
-- presenças: da contagem acima de zero até a volta a zero (ou o fim do trecho)
runs as (
  select r.sg, r.t st, coalesce(r.nxt, b.s1) en, r.nxt is null open_end
  from (select t, sg, occ, lead(t) over (partition by sg order by t) nxt from tr) r join segb b using (sg)
  where r.occ
),
nb as (
  select r.*, extract(epoch from r.st - coalesce(lag(r.en) over (partition by r.sg order by r.st), b.s0)) gb,
         extract(epoch from coalesce(lead(r.st) over (partition by r.sg order by r.st), b.s1) - r.en) ga
  from runs r join segb b using (sg)
),
-- relances isolados não contam
kept as (select * from nb where not (extract(epoch from en - st) < 3 and not open_end and gb >= 15 and ga >= 15 and (gb > 60 or ga > 60))),
-- quedas até a tolerância (60 s) são juntadas
isl as (
  select k.*, sum(case when lag_en is null or extract(epoch from st - lag_en) > 60 then 1 else 0 end) over (partition by sg order by st) isl
  from (select k.*, lag(en) over (partition by sg order by st) lag_en from kept k) k
),
stays as (select min(st) start_utc, max(en) end_utc, bool_or(open_end) interrompida, count(*) - 1 quedas from isl group by sg, isl)
select start_utc at time zone 'America/Sao_Paulo' entrada, end_utc at time zone 'America/Sao_Paulo' saida,
       round(extract(epoch from end_utc - start_utc)) duracao_s, interrompida, quedas,
       extract(epoch from end_utc - start_utc) >= 600 caminhao
from stays
where extract(epoch from end_utc - start_utc) >= 60
order by start_utc;
