-- Indicadores por turno configurado e por turma
--
-- Depende de docs/turnos-turmas.sql (public.turno_turma) e dos indicadores que já existem
-- (indicadores-eficiencia.sql, permanencias-suspeitas.sql e separacao-clientes-sites.sql).
--
-- O que muda:
--   1. O turno dos indicadores passa a ser o configurado no Argus Collector (tela Turnos e turmas).
--      Onde não há configuração válida (antes da data de início, ou coletor sem turnos), continua o turno
--      antigo de public.shift_settings, mostrado como "A (8 h)", "B (8 h)" e "C (8 h)" para não se
--      confundir com as turmas A, B e C. O passado não é reclassificado.
--   2. kpi_docas, heatmap_docas e pareto_excessos (e as versões _site) ganham o parâmetro opcional p_turma:
--      só entram as permanências e as horas dos turnos em que essa turma trabalhou.
--   3. pareto_excessos aceita a dimensão 'turma'.
--   4. v_stay_facts ganha as colunas collector_id, shift_date e teams; dock_hourly ganha teams.
--
-- O painel antigo continua funcionando: as chamadas sem p_turma devolvem o mesmo formato.
-- O relatório semanal (gerar_relatorio_semanal) não muda; passa a sair com os turnos configurados.
--
-- ATENÇÃO: depois deste script, NÃO rode de novo indicadores-eficiencia.sql nem permanencias-suspeitas.sql
-- inteiros: eles recriam v_stay_facts e dock_hourly no formato antigo e falham. Para desfazer, use
-- indicadores-turnos-desfazer.sql. Este script pode ser rodado mais de uma vez.

begin;

-- Turno de um instante para os indicadores: o configurado ou, sem configuração válida, o antigo.
create or replace function public.turno_indicador(p_collector uuid, p_ts timestamptz)
returns text
language sql stable
set search_path = ''
as $$
  select coalesce((select t.shift_code from public.turno_turma(p_collector, p_ts) t),
                  public.dock_shift(p_ts at time zone 'America/Sao_Paulo') || ' (8 h)')
$$;

-- Mesmas 13 colunas de antes, na mesma ordem, e três novas no fim.
create or replace view public.v_stay_facts with (security_invoker = on) as
with s as (
  select v.collector_id, v.dock_code, v.start_utc, v.end_utc, v.level, v.end_status,
         case when v.end_utc is null then extract(epoch from now() - v.start_utc)
              else v.duration_seconds::numeric end as duration_seconds
  from public.v_dock_stays v
  where v.counts
), l as (
  select s.collector_id, s.dock_code, s.start_utc, s.end_utc, s.level, s.end_status, s.duration_seconds,
         coalesce(s.end_utc, now()) as end_eff_utc,
         (s.start_utc at time zone 'America/Sao_Paulo') as start_local,
         coalesce(t.shift_code, public.dock_shift(s.start_utc at time zone 'America/Sao_Paulo') || ' (8 h)') as shift_code,
         coalesce(t.shift_date, (s.start_utc at time zone 'America/Sao_Paulo')::date) as shift_date,
         coalesce(t.teams, '{}'::text[]) as teams
  from s
  left join lateral public.turno_turma(s.collector_id, s.start_utc) t on true
)
select l.dock_code, l.start_utc, l.end_utc, l.end_eff_utc, l.start_local,
       l.start_local::date as local_date,
       extract(isodow from l.start_local)::integer as weekday,
       extract(hour from l.start_local)::integer as hour_local,
       l.shift_code,
       l.duration_seconds, l.level, l.end_status,
       case when l.end_utc is not null
             and lead(l.shift_code) over w = l.shift_code
             and (lead(l.start_utc) over w - l.end_utc) < '12:00:00'::interval
            then greatest(0::numeric, extract(epoch from lead(l.start_utc) over w - l.end_utc))
            else null::numeric end as gap_to_next_seconds,
       l.collector_id, l.shift_date, l.teams
from l
window w as (partition by l.dock_code order by l.start_utc);

-- As funções abaixo mudam de assinatura ou de retorno: saem as antigas e entram as novas, na mesma transação.
drop function if exists public.kpi_docas_site(uuid, date, date, boolean);
drop function if exists public.heatmap_docas_site(uuid, date, date, text, boolean);
drop function if exists public.pareto_excessos_site(uuid, date, date, text, integer, boolean);
drop function if exists public.kpi_docas(date, date, boolean);
drop function if exists public.heatmap_docas(date, date, text, boolean);
drop function if exists public.pareto_excessos(date, date, text, integer, boolean);
drop function if exists public.dock_hourly(date, date, boolean);

create or replace function public.dock_hourly(p_de date, p_ate date, p_so_ativas boolean default true)
returns table (dock_code text, hour_utc timestamptz, local_date date, weekday int, hour_local int,
               shift_code text, bucket_seconds numeric, occupied_seconds numeric, arrivals bigint, teams text[])
language sql stable
set search_path = 'public'
as $$
  with lim as (
    select (p_de::timestamp at time zone 'America/Sao_Paulo') as t0,
           least(((p_ate + 1)::timestamp at time zone 'America/Sao_Paulo'), now()) as t1
  ), f as materialized (
    select v.dock_code, v.start_utc, v.end_eff_utc from v_stay_facts v
    where not p_so_ativas or v.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false)
  ), d as (
    -- O turno de cada hora vem do coletor da doca (o da permanência mais recente, se o código se repetir).
    select v.dock_code, min(v.start_utc) as first_start, (array_agg(v.collector_id order by v.start_utc desc))[1] as collector_id
    from v_dock_stays v
    where not p_so_ativas or v.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false)
    group by v.dock_code
  ), b as (
    select d.dock_code, d.collector_id, d.first_start, g as h0, least(g + interval '1 hour', lim.t1) as h1
    from d cross join lim
    cross join lateral generate_series(date_trunc('hour', greatest(lim.t0, d.first_start)),
                                       lim.t1 - interval '1 second', interval '1 hour') g
    where p_ate >= p_de and p_ate - p_de <= 92
  ), o as (
    select b.dock_code, b.collector_id, b.first_start, b.h0, b.h1,
           least(extract(epoch from b.h1 - greatest(b.h0, b.first_start)),
                 coalesce(sum(greatest(0, extract(epoch from least(f.end_eff_utc, b.h1) - greatest(f.start_utc, b.h0))))
                            filter (where f.start_utc is not null), 0))::numeric as occupied,
           count(f.start_utc) filter (where f.start_utc >= b.h0 and f.start_utc < b.h1) as arrivals
    from b
    left join f on f.dock_code = b.dock_code and f.start_utc < b.h1 and f.end_eff_utc > b.h0
    group by b.dock_code, b.collector_id, b.first_start, b.h0, b.h1
  )
  select o.dock_code, o.h0,
         (o.h0 at time zone 'America/Sao_Paulo')::date,
         extract(isodow from o.h0 at time zone 'America/Sao_Paulo')::int,
         extract(hour   from o.h0 at time zone 'America/Sao_Paulo')::int,
         coalesce(t.shift_code, public.dock_shift(o.h0 at time zone 'America/Sao_Paulo') || ' (8 h)'),
         extract(epoch from o.h1 - greatest(o.h0, o.first_start))::numeric,
         o.occupied, o.arrivals,
         coalesce(t.teams, '{}'::text[])
  from o
  left join lateral public.turno_turma(o.collector_id, o.h0) t on true
$$;

create or replace function public.kpi_docas(p_de date, p_ate date, p_so_ativas boolean default true, p_turma text default null)
returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint, acima_laranja_pct numeric,
               horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric, intervalo_mediano_min numeric,
               chegadas_por_dia numeric)
language sql stable
set search_path = 'public'
as $$
  with st as (
    select * from stays_no_periodo(p_de, p_ate, p_so_ativas) s
    where p_turma is null or exists (select 1 from unnest(s.teams) x where upper(x) = upper(btrim(p_turma)))
  ),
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
    where p_turma is null or exists (select 1 from unnest(x.teams) y where upper(y) = upper(btrim(p_turma)))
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

create or replace function public.heatmap_docas(p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true,
                                                p_turma text default null)
returns table (dia_semana int, dia_semana_nome text, hora int, dias int, chegadas bigint, chegadas_por_dia numeric, ocupacao_pct numeric)
language sql stable
set search_path = 'public'
as $$
  select x.weekday,
         (array['Seg','Ter','Qua','Qui','Sex','Sáb','Dom'])[x.weekday],
         x.hour_local,
         count(distinct x.local_date)::int,
         sum(x.arrivals)::bigint,
         round(sum(x.arrivals)::numeric / nullif(count(distinct x.local_date), 0), 2),
         round(100 * sum(x.occupied_seconds) / nullif(sum(x.bucket_seconds), 0), 1)
  from dock_hourly(p_de, p_ate, p_so_ativas) x
  where (p_doca is null or x.dock_code = p_doca)
    and (p_turma is null or exists (select 1 from unnest(x.teams) y where upper(y) = upper(btrim(p_turma))))
  group by x.weekday, x.hour_local
  order by x.weekday, x.hour_local
$$;

create or replace function public.pareto_excessos(p_de date, p_ate date, p_dimensao text default 'doca', p_limite_seg int default 2460,
                                                  p_so_ativas boolean default true, p_turma text default null)
returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric, horas_excedentes numeric, pct numeric,
               pct_acumulado numeric, classe text)
language sql stable
set search_path = 'public'
as $$
  with st as (
    select case p_dimensao
             when 'turno'      then 'Turno ' || s.shift_code
             when 'turma'      then coalesce('Turma ' || tm.turma, 'Sem turma')
             when 'dia_semana' then (array['Seg','Ter','Qua','Qui','Sex','Sáb','Dom'])[s.weekday]
             when 'hora'       then lpad(s.hour_local::text, 2, '0') || 'h'
             when 'doca_turno' then s.dock_code || ' · ' || s.shift_code
             else s.dock_code end as categoria,
           s.duration_seconds
    from stays_no_periodo(p_de, p_ate, p_so_ativas) s
    -- Na dimensão 'turma', a permanência conta para cada turma do turno; nas demais, uma linha só.
    left join lateral unnest(case when p_dimensao = 'turma' and cardinality(s.teams) > 0 then s.teams else array[null::text] end) as tm(turma) on true
    where s.end_status <> 'Interrupted'
      and (p_turma is null or exists (select 1 from unnest(s.teams) x where upper(x) = upper(btrim(p_turma))))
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

-- Versões por site: só existem onde a separação por clientes e sites foi aplicada.
do $do$
begin
  if to_regprocedure('org.visible_collectors()') is null then return; end if;

  create or replace function public.kpi_docas_site(p_site uuid, p_de date, p_ate date, p_so_ativas boolean default true, p_turma text default null)
  returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
                 mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint, acima_laranja_pct numeric,
                 horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric, intervalo_mediano_min numeric,
                 chegadas_por_dia numeric)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.kpi_docas(p_de, p_ate, p_so_ativas, p_turma);
    perform set_config('argus.site_id', '', true);
  end $f$;

  create or replace function public.heatmap_docas_site(p_site uuid, p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true,
                                                       p_turma text default null)
  returns table (dia_semana int, dia_semana_nome text, hora int, dias int, chegadas bigint, chegadas_por_dia numeric, ocupacao_pct numeric)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.heatmap_docas(p_de, p_ate, p_doca, p_so_ativas, p_turma);
    perform set_config('argus.site_id', '', true);
  end $f$;

  create or replace function public.pareto_excessos_site(p_site uuid, p_de date, p_ate date, p_dimensao text default 'doca',
                                                         p_limite_seg int default 2460, p_so_ativas boolean default true, p_turma text default null)
  returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric, horas_excedentes numeric, pct numeric,
                 pct_acumulado numeric, classe text)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.pareto_excessos(p_de, p_ate, p_dimensao, p_limite_seg, p_so_ativas, p_turma);
    perform set_config('argus.site_id', '', true);
  end $f$;

  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant execute on function public.kpi_docas_site(uuid, date, date, boolean, text),
      public.heatmap_docas_site(uuid, date, date, text, boolean, text),
      public.pareto_excessos_site(uuid, date, date, text, int, boolean, text) to anon, authenticated;
  end if;
end $do$;

do $$
begin
  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant select on public.v_stay_facts to anon, authenticated;
    grant execute on function public.turno_indicador(uuid, timestamptz),
      public.dock_hourly(date, date, boolean),
      public.kpi_docas(date, date, boolean, text),
      public.heatmap_docas(date, date, text, boolean, text),
      public.pareto_excessos(date, date, text, int, boolean, text) to anon, authenticated;
  end if;
end $$;

commit;

notify pgrst, 'reload schema';

-- Conferência: os turnos dos últimos 7 dias e os números de uma turma.
select doca, turno, permanencias, mediana_min, ocupacao_pct from public.kpi_docas(current_date - 7, current_date) where doca = 'Todas';
