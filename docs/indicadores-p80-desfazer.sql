-- =====================================================================
-- Desfaz indicadores-p80.sql: kpi_docas e kpi_docas_site voltam sem a coluna p80_min (como estavam em 26/12/2026).
-- Supabase Docas, rodar inteiro como postgres. O painel novo, que lê p80_min, fica sem esse número.
-- =====================================================================

begin;
set local lock_timeout = '5s';

drop function if exists public.kpi_docas_site(uuid, date, date, boolean, text);
drop function if exists public.kpi_docas(date, date, boolean, text);

create function public.kpi_docas(p_de date, p_ate date, p_so_ativas boolean default true, p_turma text default null)
returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint,
               acima_laranja_pct numeric, horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric,
               intervalo_mediano_min numeric, chegadas_por_dia numeric)
language sql stable
set search_path = 'public'
as $function$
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
$function$;

create function public.kpi_docas_site(p_site uuid, p_de date, p_ate date, p_so_ativas boolean default true, p_turma text default null)
returns table (doca text, turno text, permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric, acima_laranja bigint,
               acima_laranja_pct numeric, horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric,
               intervalo_mediano_min numeric, chegadas_por_dia numeric)
language plpgsql stable
set search_path = 'public'
as $function$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.kpi_docas(p_de, p_ate, p_so_ativas, p_turma);
    perform set_config('argus.site_id', '', true);
  end $function$;

grant execute on function public.kpi_docas(date, date, boolean, text) to anon, authenticated;
grant execute on function public.kpi_docas_site(uuid, date, date, boolean, text) to anon, authenticated;

notify pgrst, 'reload schema';
commit;
