-- Turnos e turmas (coletor 1.0.25+)
--
-- A configuração é feita na tela "Turnos e turmas" do Argus Collector e fica guardada aqui, no Supabase:
--   argus.shift_configs     uma versão por data de início de validade (JSON; ver ShiftCalculator no coletor)
--   argus.shift_overrides   ajuste de um dia: a turma que de fato trabalhou (troca ou folga)
--   argus.shift_config_log  histórico das alterações
--
-- Este script cria as tabelas (se o coletor ainda não criou), libera a leitura para o painel e cria:
--   public.turno_turma(coletor, instante)   turno, data do turno e turmas de um instante
--   public.v_stays_turno                    v_dock_stays com turno e turma
--   public.pesquisa_permanencias(...)       pesquisa por data, hora, turno, turma e doca
--   public.resumo_turnos(...)               totais por turno e turma
--   public.turnos_configurados(site)        configuração em vigor hoje, para a legenda do painel
--
-- Convenções: horários de Brasília; a permanência pertence ao turno e à turma do momento da ENTRADA; o turno que atravessa a
-- meia-noite vale pela data em que começou; p_ate é inclusivo; período máximo de 93 dias.
-- Pode ser rodado mais de uma vez. Para desfazer: turnos-turmas-desfazer.sql.
-- Com acesso restrito do coletor, rode depois docs/acesso-coletor-restrito.sql de novo, para liberar as tabelas ao coletor.

begin;

create schema if not exists argus;

create table if not exists argus.shift_configs (
  collector_id uuid not null,
  valid_from date not null,
  config jsonb not null,
  updated_at_utc timestamptz not null default now(),
  primary key (collector_id, valid_from));

create table if not exists argus.shift_overrides (
  collector_id uuid not null,
  shift_date date not null,
  shift_code text not null,
  teams text[] not null,
  note text,
  updated_at_utc timestamptz not null default now(),
  primary key (collector_id, shift_date, shift_code));

create table if not exists argus.shift_config_log (
  collector_id uuid not null,
  id bigint generated always as identity,
  changed_at_utc timestamptz not null default now(),
  action text not null,
  detail jsonb not null,
  primary key (collector_id, id));

alter table argus.shift_configs enable row level security;
alter table argus.shift_overrides enable row level security;
alter table argus.shift_config_log enable row level security;

-- Painel: só leitura, e só dos coletores que o usuário enxerga. O histórico não é exposto.
do $$
begin
  if to_regprocedure('org.visible_collectors()') is not null then
    drop policy if exists lovable_read on argus.shift_configs;
    create policy lovable_read on argus.shift_configs for select to anon, authenticated
      using (collector_id = any ((select org.visible_collectors())::uuid[]));
    drop policy if exists lovable_read on argus.shift_overrides;
    create policy lovable_read on argus.shift_overrides for select to anon, authenticated
      using (collector_id = any ((select org.visible_collectors())::uuid[]));
    grant select on argus.shift_configs, argus.shift_overrides to anon, authenticated;
  end if;
end $$;

-- <turno_turma>
create or replace function public.turno_turma(p_collector uuid, p_ts timestamptz)
returns table (shift_date date, shift_code text, shift_name text, teams text[])
language sql stable
set search_path = ''
as $$
  with l as (
    select (p_ts at time zone 'America/Sao_Paulo') as ts
  ), cfg as (
    select c.config
    from argus.shift_configs c, l
    where c.collector_id = p_collector and c.valid_from <= l.ts::date
    order by c.valid_from desc
    limit 1
  ), pick as (
    -- O turno em curso é o de maior início até a hora; antes do primeiro início do dia, é o último turno, começado na véspera.
    select s.j,
           case when (s.j->>'start')::time <= l.ts::time then l.ts::date else l.ts::date - 1 end as d
    from cfg, l, lateral jsonb_array_elements(cfg.config->'shifts') as s(j)
    order by ((s.j->>'start')::time <= l.ts::time) desc, (s.j->>'start')::time desc
    limit 1
  )
  select p.d,
         p.j->>'code',
         p.j->>'name',
         coalesce(
           (select o.teams from argus.shift_overrides o
            where o.collector_id = p_collector and o.shift_date = p.d and o.shift_code = p.j->>'code'),
           case p.j->>'mode'
             when 'together' then array(select jsonb_array_elements_text(p.j->'teams'))
             when 'alternate' then
               case
                 when jsonb_array_length(p.j->'teams') = 0 then '{}'::text[]
                 when jsonb_array_length(p.j->'teams') = 1 or nullif(p.j->>'referenceDate', '') is null then array[p.j->'teams'->>0]
                 else array[p.j->'teams'->>(
                   mod(mod(floor((p.d - (p.j->>'referenceDate')::date)::numeric
                                 / greatest(coalesce((p.j->>'daysPerTeam')::int, 1), 1))::int,
                           jsonb_array_length(p.j->'teams')) + jsonb_array_length(p.j->'teams'),
                       jsonb_array_length(p.j->'teams')))]
               end
             else '{}'::text[]
           end)
  from pick p
$$;
-- </turno_turma>

create or replace view public.v_stays_turno with (security_invoker = true) as
select s.collector_id, s.camera_id, s.camera_name, s.dock_code, s.start_utc, s.end_utc, s.duration_seconds, s.level, s.end_status, s.counts,
       (s.start_utc at time zone 'America/Sao_Paulo') as start_local,
       (s.end_utc at time zone 'America/Sao_Paulo')   as end_local,
       coalesce(t.shift_date, (s.start_utc at time zone 'America/Sao_Paulo')::date) as shift_date,
       t.shift_code, t.shift_name, coalesce(t.teams, '{}'::text[]) as teams
from public.v_dock_stays s
left join lateral public.turno_turma(s.collector_id, s.start_utc) t on true;

-- Pesquisa por data (do turno), hora da entrada, turno, turma e doca. Sem configuração de turnos, turno e turmas vêm vazios
-- e a data é a do calendário.
create or replace function public.pesquisa_permanencias(
  p_de date, p_ate date, p_site uuid default null, p_doca text default null, p_turno text default null, p_turma text default null,
  p_hora_de time default null, p_hora_ate time default null, p_so_caminhoes boolean default true)
returns table (doca text, camera text, entrada timestamp, saida timestamp, duracao_seg integer, nivel text, situacao text,
               data_turno date, turno text, turno_nome text, turmas text[], collector_id uuid, start_utc timestamptz)
language plpgsql stable
set search_path = 'public'
as $$
begin
  if p_de is null or p_ate is null or p_ate < p_de then raise exception 'Informe o período: p_de e p_ate, com p_ate igual ou posterior a p_de.'; end if;
  if p_ate - p_de > 92 then raise exception 'O período máximo é de 93 dias.'; end if;
  if p_site is not null then perform set_config('argus.site_id', p_site::text, true); end if;
  return query
    select v.dock_code, v.camera_name, v.start_local, v.end_local, v.duration_seconds::integer, v.level, v.end_status,
           v.shift_date, v.shift_code, v.shift_name, v.teams, v.collector_id, v.start_utc
    from public.v_stays_turno v
    where v.start_utc >= ((p_de - 1)::timestamp at time zone 'America/Sao_Paulo')
      and v.start_utc <  ((p_ate + 2)::timestamp at time zone 'America/Sao_Paulo')
      and v.shift_date between p_de and p_ate
      and (not p_so_caminhoes or v.counts)
      and (p_doca is null or upper(v.dock_code) = upper(btrim(p_doca)))
      and (p_turno is null or upper(v.shift_code) = upper(btrim(p_turno)))
      and (p_turma is null or exists (select 1 from unnest(v.teams) x where upper(x) = upper(btrim(p_turma))))
      and (p_hora_de is null or p_hora_ate is null
           or case when p_hora_de <= p_hora_ate then v.start_local::time between p_hora_de and p_hora_ate
                   else v.start_local::time >= p_hora_de or v.start_local::time <= p_hora_ate end)
      and (p_hora_de is null or p_hora_ate is not null or v.start_local::time >= p_hora_de)
      and (p_hora_ate is null or p_hora_de is not null or v.start_local::time <= p_hora_ate)
    order by v.start_utc, v.dock_code;
  if p_site is not null then perform set_config('argus.site_id', '', true); end if;
end $$;

-- Totais por turno e turma. Linhas: cada turma de cada turno, o total de cada turno (turma 'Todas') e o geral (turno 'Todos').
-- Com as turmas trabalhando juntas, a permanência conta para cada uma. Mediana e média consideram só as permanências concluídas.
create or replace function public.resumo_turnos(
  p_de date, p_ate date, p_site uuid default null, p_doca text default null, p_so_caminhoes boolean default true)
returns table (turno text, turno_nome text, turma text, permanencias bigint, concluidas bigint, mediana_min numeric, media_min numeric,
               maior_min numeric, acima_laranja bigint, acima_vermelho bigint, acima_roxo bigint)
language sql stable
set search_path = 'public'
as $$
  with s as (
    select * from public.pesquisa_permanencias(p_de, p_ate, p_site, p_doca, null, null, null, null, p_so_caminhoes)
  ), g as (
    select coalesce(s.turno, '—') as turno, coalesce(s.turno_nome, 'Sem turno') as turno_nome, 'Todas'::text as turma, 1 as ord,
           s.situacao, s.duracao_seg, s.nivel from s
    union all
    select coalesce(s.turno, '—'), coalesce(s.turno_nome, 'Sem turno'), x.turma, 2, s.situacao, s.duracao_seg, s.nivel
    from s, lateral unnest(s.turmas) as x(turma)
    union all
    select 'Todos', 'Todos os turnos', 'Todas', 0, s.situacao, s.duracao_seg, s.nivel from s
  )
  select g.turno, g.turno_nome, g.turma,
         count(*),
         count(*) filter (where g.situacao = 'Closed'),
         round((percentile_cont(0.5) within group (order by g.duracao_seg) filter (where g.situacao = 'Closed') / 60.0)::numeric, 1),
         round((avg(g.duracao_seg) filter (where g.situacao = 'Closed') / 60.0)::numeric, 1),
         round((max(g.duracao_seg) / 60.0)::numeric, 1),
         count(*) filter (where g.nivel in ('Laranja', 'Vermelho', 'Roxo')),
         count(*) filter (where g.nivel in ('Vermelho', 'Roxo')),
         count(*) filter (where g.nivel = 'Roxo')
  from g
  group by g.ord, g.turno, g.turno_nome, g.turma
  order by min(g.ord) = 0 desc, g.turno, g.ord, g.turma
$$;

-- Configuração em vigor hoje, para a legenda do painel: uma linha por turno, com o horário, as turmas, a regra da escala e a turma de hoje.
create or replace function public.turnos_configurados(p_site uuid default null)
returns table (collector_id uuid, valido_desde date, turno text, turno_nome text, inicio text, fim text, turmas text[], modo text,
               referencia date, dias_por_turma integer, turmas_hoje text[])
language plpgsql stable
set search_path = 'public'
as $$
declare v_hoje date := (now() at time zone 'America/Sao_Paulo')::date;
begin
  if p_site is not null then perform set_config('argus.site_id', p_site::text, true); end if;
  return query
    with atual as (
      select distinct on (c.collector_id) c.collector_id, c.valid_from, c.config
      from argus.shift_configs c
      where c.valid_from <= v_hoje
      order by c.collector_id, c.valid_from desc
    ), t as (
      select a.collector_id, a.valid_from, s.j, (s.j->>'start')::time as st
      from atual a, lateral jsonb_array_elements(a.config->'shifts') as s(j)
    )
    select t.collector_id, t.valid_from, t.j->>'code', t.j->>'name', to_char(t.st, 'HH24:MI'),
           to_char(coalesce(lead(t.st) over w, first_value(t.st) over w), 'HH24:MI'),
           array(select jsonb_array_elements_text(t.j->'teams')), t.j->>'mode',
           nullif(t.j->>'referenceDate', '')::date, greatest(coalesce((t.j->>'daysPerTeam')::int, 1), 1),
           (select x.teams from public.turno_turma(t.collector_id, (v_hoje + t.st) at time zone 'America/Sao_Paulo') x)
    from t
    window w as (partition by t.collector_id order by t.st rows between unbounded preceding and unbounded following)
    order by t.collector_id, t.st;
  if p_site is not null then perform set_config('argus.site_id', '', true); end if;
end $$;

do $$
begin
  if exists (select 1 from pg_roles where rolname = 'anon') and exists (select 1 from pg_roles where rolname = 'authenticated') then
    grant select on public.v_stays_turno to anon, authenticated;
    grant execute on function public.turno_turma(uuid, timestamptz),
      public.pesquisa_permanencias(date, date, uuid, text, text, text, time, time, boolean),
      public.resumo_turnos(date, date, uuid, text, boolean), public.turnos_configurados(uuid) to anon, authenticated;
  end if;
end $$;

commit;

-- Conferência
select 'versões' as item, count(*) from argus.shift_configs
union all select 'ajustes', count(*) from argus.shift_overrides;
select * from public.resumo_turnos(current_date - 7, current_date);
