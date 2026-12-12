-- =====================================================================
-- Indicadores de eficiência das docas, versão 1
-- Projeto Supabase: Docas (hzewajffirtjmoanyfiy). Rodar inteiro no SQL Editor.
--
-- Usa só as views que o painel já lê: public.v_dock_stays e public.v_dock_status.
-- Não altera nada do coletor nem das tabelas do esquema argus.
-- Pode ser rodado de novo: tudo usa "create or replace" ou "if not exists".
--
-- O que entrega:
--   1. kpi_docas(de, ate)         mediana, P90, ocupação %, tempo livre %, intervalo entre caminhões
--                                 por doca e por turno, com as linhas de total
--   2. heatmap_docas(de, ate)     chegadas e ocupação por dia da semana x hora
--   3. pareto_excessos(de, ate)   Pareto das permanências acima do Laranja (2460 s)
--   4. weekly_reports             relatório semanal gerado toda segunda às 06:00 (Brasília)
--
-- Datas sempre no calendário de Brasília (America/Sao_Paulo), "ate" inclusive.
-- =====================================================================

begin;

-- ---------------------------------------------------------------------
-- Turnos. Editável: os horários são locais e o fim é exclusivo.
-- Um turno que passa da meia-noite (22 -> 6) é aceito.
-- ---------------------------------------------------------------------
create table if not exists public.shift_settings (
  shift_code  text primary key,
  start_hour  int  not null check (start_hour between 0 and 23),
  end_hour    int  not null check (end_hour between 0 and 23),
  sort_order  int  not null default 0
);
insert into public.shift_settings (shift_code, start_hour, end_hour, sort_order)
values ('A', 6, 14, 1), ('B', 14, 22, 2), ('C', 22, 6, 3)
on conflict (shift_code) do nothing;

alter table public.shift_settings enable row level security;
drop policy if exists shift_settings_read on public.shift_settings;
create policy shift_settings_read on public.shift_settings for select to anon, authenticated using (true);

create or replace function public.dock_shift(p_local timestamp)
returns text language sql stable set search_path = public as $$
  select coalesce((
    select s.shift_code from shift_settings s
    where case when s.start_hour < s.end_hour
               then extract(hour from p_local) >= s.start_hour and extract(hour from p_local) < s.end_hour
               else extract(hour from p_local) >= s.start_hour or  extract(hour from p_local) < s.end_hour end
    order by s.sort_order limit 1), '—')
$$;

-- ---------------------------------------------------------------------
-- Fatos por permanência: horário local, turno, duração efetiva e
-- intervalo até o próximo caminhão da mesma doca no mesmo turno.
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

-- Permanências do período, sem as docas desativadas (se pedido).
create or replace function public.stays_no_periodo(p_de date, p_ate date, p_so_ativas boolean default true)
returns setof public.v_stay_facts language sql stable set search_path = public as $$
  select f.* from v_stay_facts f
  where f.local_date between p_de and p_ate
    and (not p_so_ativas or f.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false))
$$;

-- ---------------------------------------------------------------------
-- Ocupação hora a hora por doca. Cada doca só conta a partir da sua
-- primeira permanência registrada. Período máximo: 93 dias.
-- ---------------------------------------------------------------------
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
    select f.dock_code, min(f.start_utc) as first_start from f group by f.dock_code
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
               coalesce(sum(greatest(0, extract(epoch from least(f.end_eff_utc, b.h1) - greatest(f.start_utc, b.h0)))), 0))::numeric,
         count(f.start_utc) filter (where f.start_utc >= b.h0 and f.start_utc < b.h1)
  from b
  left join f on f.dock_code = b.dock_code and f.start_utc < b.h1 and f.end_eff_utc > b.h0
  group by b.dock_code, b.first_start, b.h0, b.h1
$$;

-- ---------------------------------------------------------------------
-- 1. Indicadores por doca e turno (com totais "Todas" / "Todos").
--    Duração (mediana, P90, média, maior) só das permanências concluídas.
--    POST /rest/v1/rpc/kpi_docas  {"p_de":"2026-12-01","p_ate":"2026-12-07"}
-- ---------------------------------------------------------------------
create or replace function public.kpi_docas(p_de date, p_ate date, p_so_ativas boolean default true)
returns table (doca text, turno text,
               permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric,
               acima_laranja bigint, acima_laranja_pct numeric,
               horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric,
               intervalo_mediano_min numeric, chegadas_por_dia numeric)
language sql stable set search_path = public as $$
  with st as (select * from stays_no_periodo(p_de, p_ate, p_so_ativas)),
  a as (
    select coalesce(st.dock_code, 'Todas') as doca, coalesce(st.shift_code, 'Todos') as turno,
           count(*) as permanencias,
           count(*) filter (where st.end_status = 'Closed') as concluidas,
           count(*) filter (where st.end_status = 'Open')   as em_andamento,
           count(*) filter (where st.end_status = 'Interrupted') as interrompidas,
           round((percentile_cont(0.5) within group (order by st.duration_seconds) filter (where st.end_status = 'Closed'))::numeric / 60, 1) as mediana_min,
           round((percentile_cont(0.9) within group (order by st.duration_seconds) filter (where st.end_status = 'Closed'))::numeric / 60, 1) as p90_min,
           round(avg(st.duration_seconds) filter (where st.end_status = 'Closed') / 60, 1) as media_min,
           round(max(st.duration_seconds) filter (where st.end_status = 'Closed') / 60, 1) as maior_min,
           count(*) filter (where st.end_status <> 'Interrupted' and st.duration_seconds >= 2460) as acima_laranja,
           round((percentile_cont(0.5) within group (order by st.gap_to_next_seconds))::numeric / 60, 1) as intervalo_mediano_min,
           count(distinct st.local_date) as dias_com_chegada
    from st
    group by grouping sets ((st.dock_code, st.shift_code), (st.dock_code), (st.shift_code), ())
  ),
  h as (
    select coalesce(x.dock_code, 'Todas') as doca, coalesce(x.shift_code, 'Todos') as turno,
           sum(x.bucket_seconds) as obs, sum(x.occupied_seconds) as occ,
           count(distinct x.local_date) as dias
    from dock_hourly(p_de, p_ate, p_so_ativas) x
    group by grouping sets ((x.dock_code, x.shift_code), (x.dock_code), (x.shift_code), ())
  )
  select coalesce(a.doca, h.doca), coalesce(a.turno, h.turno),
         coalesce(a.permanencias, 0), coalesce(a.concluidas, 0), coalesce(a.em_andamento, 0), coalesce(a.interrompidas, 0),
         a.mediana_min, a.p90_min, a.media_min, a.maior_min,
         coalesce(a.acima_laranja, 0),
         round(100.0 * coalesce(a.acima_laranja, 0) / nullif(a.permanencias - a.interrompidas, 0), 1),
         round(coalesce(h.obs, 0) / 3600, 1), round(coalesce(h.occ, 0) / 3600, 1),
         round(100 * h.occ / nullif(h.obs, 0), 1),
         round(100 - 100 * h.occ / nullif(h.obs, 0), 1),
         a.intervalo_mediano_min,
         round(coalesce(a.permanencias, 0)::numeric / nullif(h.dias, 0), 1)
  from a full join h on h.doca = a.doca and h.turno = a.turno
  order by (coalesce(a.doca, h.doca) = 'Todas'), coalesce(a.doca, h.doca),
           (coalesce(a.turno, h.turno) = 'Todos'), coalesce(a.turno, h.turno)
$$;

-- ---------------------------------------------------------------------
-- 2. Mapa de calor: dia da semana x hora (Brasília).
--    chegadas_por_dia = média de chegadas naquele dia da semana e hora.
--    POST /rest/v1/rpc/heatmap_docas  {"p_de":"...","p_ate":"...","p_doca":null}
-- ---------------------------------------------------------------------
create or replace function public.heatmap_docas(p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true)
returns table (dia_semana int, dia_semana_nome text, hora int, dias int,
               chegadas bigint, chegadas_por_dia numeric, ocupacao_pct numeric)
language sql stable set search_path = public as $$
  select x.weekday,
         (array['Seg','Ter','Qua','Qui','Sex','Sáb','Dom'])[x.weekday],
         x.hour_local,
         count(distinct x.local_date)::int,
         sum(x.arrivals)::bigint,
         round(sum(x.arrivals)::numeric / nullif(count(distinct x.local_date), 0), 2),
         round(100 * sum(x.occupied_seconds) / nullif(sum(x.bucket_seconds), 0), 1)
  from dock_hourly(p_de, p_ate, p_so_ativas) x
  where p_doca is null or x.dock_code = p_doca
  group by x.weekday, x.hour_local
  order by x.weekday, x.hour_local
$$;

-- ---------------------------------------------------------------------
-- 3. Pareto das permanências acima do limite (padrão: Laranja, 2460 s).
--    Ordena pelas horas excedentes (duração - limite). Inclui as em andamento.
--    p_dimensao: 'doca' | 'turno' | 'dia_semana' | 'hora' | 'doca_turno'
--    classe: A até 80% acumulado, B até 95%, C o resto.
--    POST /rest/v1/rpc/pareto_excessos  {"p_de":"...","p_ate":"...","p_dimensao":"doca"}
-- ---------------------------------------------------------------------
create or replace function public.pareto_excessos(p_de date, p_ate date, p_dimensao text default 'doca',
                                                  p_limite_seg int default 2460, p_so_ativas boolean default true)
returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric,
               horas_excedentes numeric, pct numeric, pct_acumulado numeric, classe text)
language sql stable set search_path = public as $$
  with st as (
    select case p_dimensao
             when 'turno'      then 'Turno ' || s.shift_code
             when 'dia_semana' then (array['Seg','Ter','Qua','Qui','Sex','Sáb','Dom'])[s.weekday]
             when 'hora'       then lpad(s.hour_local::text, 2, '0') || 'h'
             when 'doca_turno' then s.dock_code || ' · ' || s.shift_code
             else s.dock_code end as categoria,
           s.duration_seconds
    from stays_no_periodo(p_de, p_ate, p_so_ativas) s
    where s.end_status <> 'Interrupted'
  ), g as (
    select st.categoria,
           count(*) filter (where st.duration_seconds >= p_limite_seg) as ocorrencias,
           count(*) as permanencias,
           sum(greatest(0, st.duration_seconds - p_limite_seg)) / 3600 as horas
    from st group by st.categoria
  ), r as (
    select g.*,
           100 * g.horas / nullif(sum(g.horas) over (), 0) as pct,
           100 * sum(g.horas) over (order by g.horas desc, g.categoria rows unbounded preceding)
               / nullif(sum(g.horas) over (), 0) as acum
    from g where g.ocorrencias > 0
  )
  select r.categoria, r.ocorrencias, r.permanencias,
         round(100.0 * r.ocorrencias / r.permanencias, 1),
         round(r.horas, 2), round(r.pct, 1), round(r.acum, 1),
         case when r.acum - r.pct < 80 then 'A' when r.acum - r.pct < 95 then 'B' else 'C' end
  from r
  order by r.horas desc, r.categoria
$$;

-- ---------------------------------------------------------------------
-- 4. Relatório semanal (segunda a domingo), guardado em weekly_reports.
--    Gerado por agenda (pg_cron) e pode ser gerado à mão:
--      select public.gerar_relatorio_semanal();               -- semana passada
--      select public.gerar_relatorio_semanal('2026-12-01');   -- semana desta data
-- ---------------------------------------------------------------------
create table if not exists public.weekly_reports (
  week_start   date primary key,
  week_end     date not null,
  generated_at timestamptz not null default now(),
  data         jsonb not null
);
alter table public.weekly_reports enable row level security;
drop policy if exists weekly_reports_read on public.weekly_reports;
create policy weekly_reports_read on public.weekly_reports for select to anon, authenticated using (true);

create or replace function public.gerar_relatorio_semanal(p_data date default null)
returns date language plpgsql security definer set search_path = public as $$
declare
  v_ini date := date_trunc('week', coalesce(p_data, (now() at time zone 'America/Sao_Paulo')::date - 7))::date;
  v_fim date := v_ini + 6;
  v_dados jsonb;
begin
  v_dados := jsonb_build_object(
    'periodo', jsonb_build_object('de', v_ini, 'ate', v_fim),
    'kpis', (select coalesce(jsonb_agg(to_jsonb(k)), '[]') from kpi_docas(v_ini, v_fim) k),
    'kpis_semana_anterior', (select coalesce(jsonb_agg(to_jsonb(k)), '[]') from kpi_docas(v_ini - 7, v_fim - 7) k where k.turno = 'Todos'),
    'pareto_doca',  (select coalesce(jsonb_agg(to_jsonb(p)), '[]') from pareto_excessos(v_ini, v_fim, 'doca') p),
    'pareto_turno', (select coalesce(jsonb_agg(to_jsonb(p)), '[]') from pareto_excessos(v_ini, v_fim, 'turno') p),
    'heatmap', (select coalesce(jsonb_agg(to_jsonb(h)), '[]') from heatmap_docas(v_ini, v_fim) h),
    'maiores_permanencias', (
      select coalesce(jsonb_agg(to_jsonb(t)), '[]') from (
        select s.dock_code as doca, s.start_utc as entrada_utc, s.end_utc as saida_utc,
               round(s.duration_seconds / 60, 1) as duracao_min, s.level as nivel, s.shift_code as turno
        from stays_no_periodo(v_ini, v_fim) s
        where s.end_status <> 'Interrupted'
        order by s.duration_seconds desc limit 10) t)
  );
  insert into weekly_reports (week_start, week_end, generated_at, data)
  values (v_ini, v_fim, now(), v_dados)
  on conflict (week_start) do update set week_end = excluded.week_end, generated_at = excluded.generated_at, data = excluded.data;
  return v_ini;
end $$;

-- ---------------------------------------------------------------------
-- Permissões: leitura e RPC para o painel; geração do relatório só pelo banco.
-- ---------------------------------------------------------------------
grant select on public.shift_settings, public.weekly_reports, public.v_stay_facts to anon, authenticated;
grant execute on function public.dock_shift(timestamp),
                          public.stays_no_periodo(date, date, boolean),
                          public.dock_hourly(date, date, boolean),
                          public.kpi_docas(date, date, boolean),
                          public.heatmap_docas(date, date, text, boolean),
                          public.pareto_excessos(date, date, text, int, boolean) to anon, authenticated;
revoke execute on function public.gerar_relatorio_semanal(date) from public, anon, authenticated;

commit;

-- ---------------------------------------------------------------------
-- Agenda: toda segunda às 09:00 UTC (06:00 em Brasília).
-- Se o pg_cron não puder ser ativado aqui, ative em Database > Extensions
-- (ou Integrations > Cron) e rode este bloco de novo.
-- ---------------------------------------------------------------------
do $$
begin
  begin
    create extension if not exists pg_cron with schema pg_catalog;
  exception when others then
    raise notice 'pg_cron indisponível (%). Ative a extensão e rode este bloco de novo.', sqlerrm;
    return;
  end;
  perform cron.schedule('argus-relatorio-semanal', '0 9 * * 1', 'select public.gerar_relatorio_semanal()');
end $$;

-- Gera já as últimas 4 semanas, para o painel ter o que mostrar.
select public.gerar_relatorio_semanal((now() at time zone 'America/Sao_Paulo')::date - 7 * n) from generate_series(1, 4) n;

notify pgrst, 'reload schema';
