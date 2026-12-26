-- Indicadores por dia, para os gráficos históricos da página Indicadores do painel
--
-- Depende de docs/indicadores-turnos.sql (stays_no_periodo e dock_hourly com turmas).
-- Só cria funções novas de leitura: não altera tabela, view nem função existente. Pode ser rodado de novo.
-- Desfazer: indicadores-diarios-desfazer.sql.
--
-- Cada linha é um dia local (Brasília), com as mesmas contas de kpi_docas para um dia só:
--   permanencias: caminhões que entraram na doca no dia; media_min: média das permanências concluídas;
--   ocupacao_pct: parte do tempo observado em que a doca ficou ocupada.
-- Dia sem horas observadas volta com horas_observadas = 0 e ocupacao_pct nula. Período máximo: 93 dias.

begin;

create or replace function public.indicadores_diarios(p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true,
                                                       p_turma text default null)
returns table (dia date, permanencias bigint, concluidas bigint, media_min numeric, horas_observadas numeric, ocupacao_pct numeric)
language sql stable
set search_path = 'public'
as $$
  with a as (
    select s.local_date as dia, count(*) as permanencias,
           count(*) filter (where s.end_status = 'Closed') as concluidas,
           round(avg(s.duration_seconds) filter (where s.end_status = 'Closed') / 60, 1) as media_min
    from stays_no_periodo(p_de, p_ate, p_so_ativas) s
    where (p_doca is null or s.dock_code = p_doca)
      and (p_turma is null or exists (select 1 from unnest(s.teams) x where upper(x) = upper(btrim(p_turma))))
    group by s.local_date
  ), h as (
    select x.local_date as dia, sum(x.bucket_seconds) as obs, sum(x.occupied_seconds) as occ
    from dock_hourly(p_de, p_ate, p_so_ativas) x
    where (p_doca is null or x.dock_code = p_doca)
      and (p_turma is null or exists (select 1 from unnest(x.teams) y where upper(y) = upper(btrim(p_turma))))
    group by x.local_date
  )
  select g::date, coalesce(a.permanencias, 0), coalesce(a.concluidas, 0), a.media_min,
         round(coalesce(h.obs, 0) / 3600, 1), round(100 * h.occ / nullif(h.obs, 0), 1)
  from generate_series(p_de::timestamp, least(p_ate, (now() at time zone 'America/Sao_Paulo')::date)::timestamp, interval '1 day') g
  left join a on a.dia = g::date
  left join h on h.dia = g::date
  where p_ate - p_de <= 92
  order by 1
$$;

-- Versão por site: só existe onde a separação por clientes e sites foi aplicada.
do $do$
begin
  if to_regprocedure('org.visible_collectors()') is null then return; end if;

  create or replace function public.indicadores_diarios_site(p_site uuid, p_de date, p_ate date, p_doca text default null,
                                                              p_so_ativas boolean default true, p_turma text default null)
  returns table (dia date, permanencias bigint, concluidas bigint, media_min numeric, horas_observadas numeric, ocupacao_pct numeric)
  language plpgsql stable set search_path = 'public' as $f$
  begin
    if p_site is null then raise exception 'Informe o site.'; end if;
    perform set_config('argus.site_id', p_site::text, true);
    return query select * from public.indicadores_diarios(p_de, p_ate, p_doca, p_so_ativas, p_turma);
    perform set_config('argus.site_id', '', true);
  end $f$;

  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant execute on function public.indicadores_diarios_site(uuid, date, date, text, boolean, text) to anon, authenticated;
  end if;
end $do$;

do $$
begin
  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant execute on function public.indicadores_diarios(date, date, text, boolean, text) to anon, authenticated;
  end if;
end $$;

commit;

notify pgrst, 'reload schema';

-- Conferência: os últimos 7 dias.
select * from public.indicadores_diarios((now() at time zone 'America/Sao_Paulo')::date - 6, (now() at time zone 'America/Sao_Paulo')::date);
