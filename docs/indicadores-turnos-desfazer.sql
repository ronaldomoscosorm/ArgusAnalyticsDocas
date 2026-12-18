-- Desfaz docs/indicadores-turnos.sql: os indicadores voltam aos três turnos de public.shift_settings, sem turma.
-- Recria os objetos como estavam no Supabase Docas em 18/12/2026. O painel novo (filtro de turma) deixa de funcionar
-- nos indicadores até o script ser aplicado de novo; o painel antigo segue normal.

begin;

drop function if exists public.kpi_docas_site(uuid, date, date, boolean, text);
drop function if exists public.heatmap_docas_site(uuid, date, date, text, boolean, text);
drop function if exists public.pareto_excessos_site(uuid, date, date, text, integer, boolean, text);
drop function if exists public.kpi_docas(date, date, boolean, text);
drop function if exists public.heatmap_docas(date, date, text, boolean, text);
drop function if exists public.pareto_excessos(date, date, text, integer, boolean, text);
-- As assinaturas antigas também saem, para o script poder ser rodado de novo.
drop function if exists public.kpi_docas_site(uuid, date, date, boolean);
drop function if exists public.heatmap_docas_site(uuid, date, date, text, boolean);
drop function if exists public.pareto_excessos_site(uuid, date, date, text, integer, boolean);
drop function if exists public.kpi_docas(date, date, boolean);
drop function if exists public.heatmap_docas(date, date, text, boolean);
drop function if exists public.pareto_excessos(date, date, text, integer, boolean);
drop function if exists public.dock_hourly(date, date, boolean);
drop function if exists public.turno_indicador(uuid, timestamptz);
-- A view perde colunas, então precisa ser recriada; stays_no_periodo devolve o tipo dela e vai junto.
drop function if exists public.stays_no_periodo(date, date, boolean);
drop view if exists public.v_stay_facts;

create view public.v_stay_facts with (security_invoker = on) as
with s as (
  select v.dock_code, v.start_utc, v.end_utc, v.level, v.end_status,
         case when v.end_utc is null then extract(epoch from now() - v.start_utc)
              else v.duration_seconds::numeric end as duration_seconds
  from public.v_dock_stays v
  where v.counts
), l as (
  select s.dock_code, s.start_utc, s.end_utc, s.level, s.end_status, s.duration_seconds,
         coalesce(s.end_utc, now()) as end_eff_utc,
         (s.start_utc at time zone 'America/Sao_Paulo') as start_local
  from s
)
select l.dock_code, l.start_utc, l.end_utc, l.end_eff_utc, l.start_local,
       l.start_local::date as local_date,
       extract(isodow from l.start_local)::integer as weekday,
       extract(hour from l.start_local)::integer as hour_local,
       public.dock_shift(l.start_local) as shift_code,
       l.duration_seconds, l.level, l.end_status,
       case when l.end_utc is not null
             and public.dock_shift(lead(l.start_local) over w) = public.dock_shift(l.start_local)
             and (lead(l.start_utc) over w - l.end_utc) < '12:00:00'::interval
            then greatest(0::numeric, extract(epoch from lead(l.start_utc) over w - l.end_utc))
            else null::numeric end as gap_to_next_seconds
from l
window w as (partition by l.dock_code order by l.start_utc);

create function public.stays_no_periodo(p_de date, p_ate date, p_so_ativas boolean default true)
returns setof public.v_stay_facts
language sql stable
set search_path = 'public'
as $$
  select f.* from v_stay_facts f
  where f.local_date between p_de and p_ate
    and (not p_so_ativas or f.dock_code not in (select s.dock_code from v_dock_status s where s.enabled is false))
$$;

create function public.dock_hourly(p_de date, p_ate date, p_so_ativas boolean default true)
returns table (dock_code text, hour_utc timestamptz, local_date date, weekday int, hour_local int,
               shift_code text, bucket_seconds numeric, occupied_seconds numeric, arrivals bigint)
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

create function public.kpi_docas(p_de date, p_ate date, p_so_ativas boolean default true)
returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint, acima_laranja_pct numeric,
               horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric, intervalo_mediano_min numeric,
               chegadas_por_dia numeric)
language sql stable
set search_path = 'public'
as $$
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

create function public.heatmap_docas(p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true)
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
  where p_doca is null or x.dock_code = p_doca
  group by x.weekday, x.hour_local
  order by x.weekday, x.hour_local
$$;

create function public.pareto_excessos(p_de date, p_ate date, p_dimensao text default 'doca', p_limite_seg int default 2460,
                                       p_so_ativas boolean default true)
returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric, horas_excedentes numeric, pct numeric,
               pct_acumulado numeric, classe text)
language sql stable
set search_path = 'public'
as $$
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

do $do$
begin
  if to_regprocedure('org.visible_collectors()') is null then return; end if;

  create function public.kpi_docas_site(p_site uuid, p_de date, p_ate date, p_so_ativas boolean default true)
  returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
                 mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint, acima_laranja_pct numeric,
                 horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric, intervalo_mediano_min numeric,
                 chegadas_por_dia numeric)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.kpi_docas(p_de, p_ate, p_so_ativas);
    perform set_config('argus.site_id', '', true);
  end $f$;

  create function public.heatmap_docas_site(p_site uuid, p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true)
  returns table (dia_semana int, dia_semana_nome text, hora int, dias int, chegadas bigint, chegadas_por_dia numeric, ocupacao_pct numeric)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.heatmap_docas(p_de, p_ate, p_doca, p_so_ativas);
    perform set_config('argus.site_id', '', true);
  end $f$;

  create function public.pareto_excessos_site(p_site uuid, p_de date, p_ate date, p_dimensao text default 'doca',
                                              p_limite_seg int default 2460, p_so_ativas boolean default true)
  returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric, horas_excedentes numeric, pct numeric,
                 pct_acumulado numeric, classe text)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.pareto_excessos(p_de, p_ate, p_dimensao, p_limite_seg, p_so_ativas);
    perform set_config('argus.site_id', '', true);
  end $f$;

  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant execute on function public.kpi_docas_site(uuid, date, date, boolean),
      public.heatmap_docas_site(uuid, date, date, text, boolean),
      public.pareto_excessos_site(uuid, date, date, text, int, boolean) to anon, authenticated;
  end if;
end $do$;

do $$
begin
  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant select on public.v_stay_facts to anon, authenticated;
    grant execute on function public.stays_no_periodo(date, date, boolean),
      public.dock_hourly(date, date, boolean),
      public.kpi_docas(date, date, boolean),
      public.heatmap_docas(date, date, text, boolean),
      public.pareto_excessos(date, date, text, int, boolean) to anon, authenticated;
  end if;
end $$;

commit;

notify pgrst, 'reload schema';
