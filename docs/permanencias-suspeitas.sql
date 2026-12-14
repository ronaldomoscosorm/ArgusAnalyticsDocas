-- =====================================================================
-- Permanências suspeitas (falso positivo de caminhão), versão 1
-- Projeto Supabase: Docas. Rodar inteiro no SQL Editor, como postgres.
-- Pré-requisitos: indicadores-eficiencia.sql e separacao-clientes-sites.sql já aplicados.
--
-- Primeiro junta os pedaços da mesma permanência (mesmo coletor, câmera e doca):
--   * Duplicatas: o coletor recalcula só as últimas 12 h e regrava como nova a permanência
--     que começou antes do corte (mesma saída, entrada diferente).
--   * Quedas de detecção: intervalo de até merge_gap_seconds (padrão 60 s) entre duas permanências.
--   A permanência unida vai da primeira entrada à última saída, e a cor é recalculada.
--
-- Depois aplica a regra, por site (tempo mínimo padrão: 10 minutos):
--   * Encerrada abaixo do mínimo: não é caminhão, automaticamente. Fica fora das estatísticas; alguém pode corrigir.
--   * Marcada como caminhão: entra nas estatísticas, qualquer que seja a duração.
--   * Marcada como não caminhão: fica fora, qualquer que seja a duração.
--   * Em andamento abaixo do mínimo: suspeita. Ao atingir o mínimo, passa a contar sozinha.
-- A regra vale para todo o histórico e muda os indicadores já exibidos.
--
-- Quem decide e quem muda o mínimo: usuário logado com can_edit no site. Visitante só lê.
-- Não altera tabelas nem dados do esquema argus. O estado ao vivo (v_dock_status) passa a contar o
-- tempo desde a primeira entrada, mas não esconde suspeitas: um carrinho na doca ainda aparece como ocupação.
-- Pode ser rodado de novo: preserva o mínimo e as decisões. Para desfazer: permanencias-suspeitas-desfazer.sql
--
-- NÃO rode indicadores-eficiencia.sql nem separacao-clientes-sites.sql depois deste arquivo:
-- eles trazem de volta o cálculo sem a junção e sem a regra.
-- =====================================================================

begin;
set local lock_timeout = '5s';

-- ---------------------------------------------------------------------
-- 1. Configuração por site e decisões
-- ---------------------------------------------------------------------
create table if not exists org.stay_rules (
  site_id           uuid primary key references org.sites (id),
  min_truck_seconds int  not null default 600 check (min_truck_seconds between 0 and 14400),
  merge_gap_seconds int  not null default 60  check (merge_gap_seconds between 0 and 600),
  updated_at        timestamptz not null default now(),
  updated_by        uuid
);

-- Mesma chave de argus.dock_stays, sem FK: o coletor apaga e regrava permanências ao reprocessar.
-- decision nulo = decisão desfeita (a data é usada para atualizar o relatório semanal).
create table if not exists org.stay_reviews (
  collector_id uuid not null,
  camera_id    int  not null,
  dock_code    text not null,
  start_utc    timestamptz not null,
  decision     text check (decision in ('truck', 'not_truck')),
  reviewed_at  timestamptz not null default now(),
  reviewed_by  uuid,
  primary key (collector_id, camera_id, dock_code, start_utc)
);

alter table org.stay_rules   enable row level security;
alter table org.stay_reviews enable row level security;
revoke all on org.stay_rules, org.stay_reviews from anon, authenticated;
-- Quem decidiu não é exposto na API
grant select (site_id, min_truck_seconds, merge_gap_seconds, updated_at) on org.stay_rules to anon, authenticated;
grant select (collector_id, camera_id, dock_code, start_utc, decision, reviewed_at) on org.stay_reviews to anon, authenticated;

drop policy if exists stay_rules_read on org.stay_rules;
create policy stay_rules_read on org.stay_rules for select to anon, authenticated
  using (site_id = any ((select org.visible_sites())::uuid[]));
drop policy if exists stay_reviews_read on org.stay_reviews;
create policy stay_reviews_read on org.stay_reviews for select to anon, authenticated
  using (collector_id = any ((select org.visible_collectors())::uuid[]));

-- ---------------------------------------------------------------------
-- 2. Permanências unidas. Fora do esquema public: não aparece na API.
--    A situação vem do pedaço com a última saída; em empate, do atualizado por último
--    (a permanência com mais de 12 h deixa para trás uma linha Open desatualizada).
-- ---------------------------------------------------------------------
create or replace view org.v_stays_merged with (security_invoker = true) as
with base as (
  select s.*, coalesce(r.min_truck_seconds, 600) as min_seconds, coalesce(r.merge_gap_seconds, 60) as gap_seconds,
         max(s.end_utc) over (partition by s.collector_id, s.camera_id, s.dock_code
                              order by s.start_utc rows between unbounded preceding and 1 preceding) as prev_end
  from argus.dock_stays s
  left join org.collector_sites cs on cs.collector_id = s.collector_id
  left join org.stay_rules r on r.site_id = cs.site_id
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
), marked as (
  select b.*, sum(case when b.prev_end is null or b.start_utc > b.prev_end + make_interval(secs => b.gap_seconds) then 1 else 0 end)
                over (partition by b.collector_id, b.camera_id, b.dock_code order by b.start_utc) as grp
  from base b
), grouped as (
  select m.collector_id, m.camera_id, m.dock_code,
         min(m.start_utc) as start_utc,
         max(m.end_utc)   as end_utc,
         (array_agg(m.end_status order by m.end_utc desc, m.updated_at_utc desc, m.start_utc))[1] as end_status,
         (array_agg(m.start_uncertain order by m.start_utc))[1] as start_uncertain,
         -- duplicata (entrada antes da saída anterior) não soma quedas; cada intervalo unido conta como uma
         (coalesce(sum(m.drops_merged) filter (where m.prev_end is null or m.start_utc >= m.prev_end), 0)
           + count(*) filter (where m.start_utc >= m.prev_end and m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds)))::int as drops_merged,
         greatest(max(m.longest_drop_seconds),
                  max(extract(epoch from m.start_utc - m.prev_end)) filter (where m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds)))::double precision as longest_drop_seconds,
         max(m.gap_tolerance_seconds)    as gap_tolerance_seconds,
         max(m.minimum_duration_seconds) as minimum_duration_seconds,
         max(m.updated_at_utc) as updated_at_utc,
         max(m.min_seconds)    as min_seconds
  from marked m
  group by m.collector_id, m.camera_id, m.dock_code, m.grp
)
select g.*, d.duration_seconds,
       case when d.duration_seconds >= 4260 then 'Roxo'
            when d.duration_seconds >= 3360 then 'Vermelho'
            when d.duration_seconds >= 2460 then 'Laranja'
            when d.duration_seconds >= 30   then 'Amarelo' end as level
from grouped g
cross join lateral (select extract(epoch from g.end_utc - g.start_utc)::double precision as duration_seconds) d;
revoke all on org.v_stays_merged from anon, authenticated;
grant select on org.v_stays_merged to anon, authenticated;

-- ---------------------------------------------------------------------
-- 3. v_dock_stays: mesmas colunas, mais a classificação no fim
--    analysis: normal | suspect | truck | not_truck
--    counts:   entra nas estatísticas
--    reviewed: a classificação foi decidida por uma pessoa (falso = regra do tempo)
-- ---------------------------------------------------------------------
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

-- Situação ao vivo: igual à de separacao-clientes-sites.sql, a partir das permanências unidas
create or replace view public.v_dock_status with (security_invoker = true) as
with last_stay as (
  select distinct on (s.collector_id, upper(s.dock_code)) s.*
  from org.v_stays_merged s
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

-- ---------------------------------------------------------------------
-- 4. Indicadores: só as permanências que contam.
--    O intervalo entre caminhões passa a ignorar as suspeitas.
-- ---------------------------------------------------------------------
create or replace view public.v_stay_facts with (security_invoker = on) as
with s as (
  select v.dock_code,
         v.start_utc::timestamptz as start_utc,
         v.end_utc::timestamptz   as end_utc,
         v.level,
         v.end_status,
         case when v.end_utc is null
              then extract(epoch from now() - v.start_utc::timestamptz)
              else v.duration_seconds end::numeric as duration_seconds
  from public.v_dock_stays v
  where v.counts
), l as (
  select s.*,
         coalesce(s.end_utc, now())                        as end_eff_utc,
         (s.start_utc at time zone 'America/Sao_Paulo')    as start_local
  from s
)
select l.dock_code, l.start_utc, l.end_utc, l.end_eff_utc, l.start_local,
       l.start_local::date                                 as local_date,
       extract(isodow from l.start_local)::int             as weekday,
       extract(hour from l.start_local)::int               as hour_local,
       public.dock_shift(l.start_local)                    as shift_code,
       l.duration_seconds, l.level, l.end_status,
       case when l.end_utc is not null
             and public.dock_shift(lead(l.start_local) over w) = public.dock_shift(l.start_local)
             and lead(l.start_utc) over w - l.end_utc < interval '12 hours'
            then greatest(0, extract(epoch from lead(l.start_utc) over w - l.end_utc))
       end::numeric                                         as gap_to_next_seconds
from l
window w as (partition by l.dock_code order by l.start_utc);

-- Duas mudanças em relação a indicadores-eficiencia.sql:
--   * O início da observação continua sendo a primeira detecção da doca, mesmo suspeita,
--     para a regra não encurtar o tempo observado.
--   * Correção: hora sem nenhuma permanência contava como hora inteira ocupada, porque
--     least/greatest ignoram nulos. Agora conta como livre, e a ocupação cai.
create or replace function public.dock_hourly(p_de date, p_ate date, p_so_ativas boolean default true)
returns table (dock_code text, hour_utc timestamptz, local_date date, weekday int, hour_local int,
               shift_code text, bucket_seconds numeric, occupied_seconds numeric, arrivals bigint)
language sql stable set search_path = public as $$
  with lim as (
    select (p_de::timestamp at time zone 'America/Sao_Paulo') as t0,
           least(((p_ate + 1)::timestamp at time zone 'America/Sao_Paulo'), now()) as t1
  ), f as materialized (
    select v.dock_code, v.start_utc, v.end_eff_utc from v_stay_facts v
    where not p_so_ativas or v.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false)
  ), d as (
    select v.dock_code, min(v.start_utc) as first_start from v_dock_stays v
    where not p_so_ativas or v.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false)
    group by v.dock_code
  ), b as (
    select d.dock_code, d.first_start, g as h0, least(g + interval '1 hour', lim.t1) as h1
    from d cross join lim
    cross join lateral generate_series(date_trunc('hour', greatest(lim.t0, d.first_start)),
                                       lim.t1 - interval '1 second', interval '1 hour') g
    where p_ate >= p_de and p_ate - p_de <= 92
  )
  select b.dock_code, b.h0,
         (b.h0 at time zone 'America/Sao_Paulo')::date,
         extract(isodow from b.h0 at time zone 'America/Sao_Paulo')::int,
         extract(hour   from b.h0 at time zone 'America/Sao_Paulo')::int,
         public.dock_shift(b.h0 at time zone 'America/Sao_Paulo'),
         extract(epoch from b.h1 - greatest(b.h0, b.first_start))::numeric,
         least(extract(epoch from b.h1 - greatest(b.h0, b.first_start)),
               coalesce(sum(greatest(0, extract(epoch from least(f.end_eff_utc, b.h1) - greatest(f.start_utc, b.h0))))
                          filter (where f.start_utc is not null), 0))::numeric,
         count(f.start_utc) filter (where f.start_utc >= b.h0 and f.start_utc < b.h1)
  from b
  left join f on f.dock_code = b.dock_code and f.start_utc < b.h1 and f.end_eff_utc > b.h0
  group by b.dock_code, b.first_start, b.h0, b.h1
$$;

-- ---------------------------------------------------------------------
-- 5. Objetos para o painel
--    can_review exige login, inclusive no site do painel aberto.
-- ---------------------------------------------------------------------
create or replace view public.v_stay_rules with (security_invoker = true) as
select s.id as site_id,
       coalesce(r.min_truck_seconds, 600) / 60 as min_truck_minutes,
       org.can_edit_site(s.id) as can_review
from org.sites s left join org.stay_rules r on r.site_id = s.id;
revoke all on public.v_stay_rules from anon, authenticated;
grant select on public.v_stay_rules to anon, authenticated;

-- Erros devolvidos na API: 22023 -> 400, P0002 -> 404, 42501 -> 403 (401 sem login)
create or replace function public.set_stay_min_minutes(p_site uuid, p_minutes int)
returns void language plpgsql security definer set search_path = '' as $$
begin
  if p_site is null or p_minutes is null or p_minutes not between 0 and 240 then
    raise exception 'O tempo mínimo deve ficar entre 0 e 240 minutos.' using errcode = '22023';
  end if;
  if not org.can_edit_site(p_site) then
    raise exception 'Você não tem permissão para alterar este site.' using errcode = '42501';
  end if;
  insert into org.stay_rules (site_id, min_truck_seconds, updated_at, updated_by)
  values (p_site, p_minutes * 60, now(), auth.uid())
  on conflict (site_id) do update
    set min_truck_seconds = excluded.min_truck_seconds, updated_at = excluded.updated_at, updated_by = excluded.updated_by;
end $$;

-- p_decision: 'truck' | 'not_truck' | null (desfaz e volta para a regra do tempo)
create or replace function public.review_stay(p_collector uuid, p_camera int, p_dock text, p_start timestamptz, p_decision text)
returns void language plpgsql security definer set search_path = '' as $$
declare v_site uuid;
begin
  if p_collector is null or p_camera is null or p_dock is null or p_start is null
     or p_decision not in ('truck', 'not_truck') then
    raise exception 'Informe a permanência e uma decisão válida.' using errcode = '22023';
  end if;
  select cs.site_id into v_site from org.collector_sites cs where cs.collector_id = p_collector;
  if v_site is null or not org.can_edit_site(v_site) then
    raise exception 'Você não tem permissão para analisar esta permanência.' using errcode = '42501';
  end if;
  if not exists (select 1 from argus.dock_stays s where s.collector_id = p_collector and s.camera_id = p_camera
                                                    and s.dock_code = p_dock and s.start_utc = p_start) then
    raise exception 'Permanência não encontrada.' using errcode = 'P0002';
  end if;
  insert into org.stay_reviews (collector_id, camera_id, dock_code, start_utc, decision, reviewed_at, reviewed_by)
  values (p_collector, p_camera, p_dock, p_start, p_decision, now(), auth.uid())
  on conflict (collector_id, camera_id, dock_code, start_utc) do update
    set decision = excluded.decision, reviewed_at = excluded.reviewed_at, reviewed_by = excluded.reviewed_by;
end $$;

revoke execute on function public.set_stay_min_minutes(uuid, int),
                           public.review_stay(uuid, int, text, timestamptz, text) from public, anon;
grant execute on function public.set_stay_min_minutes(uuid, int),
                          public.review_stay(uuid, int, text, timestamptz, text) to authenticated;

-- ---------------------------------------------------------------------
-- 6. Relatório semanal: é uma foto da semana. Refaz as semanas com decisão
--    nova e, quando o mínimo muda, as semanas dos últimos 35 dias.
-- ---------------------------------------------------------------------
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
revoke execute on function public.atualizar_relatorios_revisados() from public, anon, authenticated;

notify pgrst, 'reload schema';
commit;

-- Agenda: de hora em hora, no minuto 10. Sem novidade, não faz nada.
do $$
begin
  if exists (select 1 from pg_extension where extname = 'pg_cron') then
    perform cron.schedule('argus-relatorio-revisoes', '10 * * * *', 'select public.atualizar_relatorios_revisados()');
  else
    raise notice 'pg_cron inativo: agende public.atualizar_relatorios_revisados() depois.';
  end if;
end $$;

-- Refaz os relatórios dos últimos 35 dias com a regra nova
select public.gerar_relatorio_semanal(w.week_start) from public.weekly_reports w
where w.week_start >= (now() at time zone 'America/Sao_Paulo')::date - 35 order by w.week_start;

-- Conferência: quantas permanências do site do painel ficaram em cada situação
select analysis, counts, count(*) as permanencias, round(avg(duration_seconds) / 60.0, 1) as media_min
from public.v_dock_stays group by analysis, counts order by analysis;

-- Intervalo para juntar pedaços (0 une só as duplicatas):
--   insert into org.stay_rules (site_id, merge_gap_seconds) select id, 90 from org.sites where public_panel
--   on conflict (site_id) do update set merge_gap_seconds = excluded.merge_gap_seconds, updated_at = now();
--
-- Quem pode analisar: usuários de org.user_access com can_edit = true. Para liberar um usuário existente:
--   update org.user_access set can_edit = true where user_id = '<user_id>';
