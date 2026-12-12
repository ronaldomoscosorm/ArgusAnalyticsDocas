-- =====================================================================
-- Separação por cliente e site, versão 1
-- Projeto Supabase: Docas. Rodar inteiro no SQL Editor, como postgres.
-- Pré-requisitos: lovable-supabase-anon.sql e indicadores-eficiencia.sql já aplicados.
--
-- Regra: cliente -> site -> coletor. Cada coletor pertence a um único site.
--   * Painel sem login (anon): vê só o site marcado como public_panel.
--   * Usuário com acesso cadastrado: vê só os sites dele.
--   * Coletor sem site: não aparece para ninguém (ver consulta no fim do arquivo).
--
-- Proteção da produção: o painel de docas é comparado antes e depois, como anon.
-- Qualquer diferença, ou espera por bloqueio acima de 5 s, desfaz tudo.
-- Não altera tabelas nem dados do esquema argus; troca só as políticas de leitura.
-- Pode ser rodado de novo. Para desfazer: separacao-clientes-sites-desfazer.sql
--
-- NÃO rode lovable-supabase.md nem lovable-supabase-anon.sql depois deste arquivo:
-- eles recriam a política que libera todos os clientes.
-- =====================================================================

begin isolation level repeatable read;
set local lock_timeout = '5s';

-- Retrato do painel atual, visto sem login
set local role anon;
select set_config('argus.antes', jsonb_build_object(
  'v_dock_status', (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_status t),
  'v_dock_stays',  (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_stays t),
  'v_dock_alerts', (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_alerts t),
  'kpi_docas',     (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '')
                    from public.kpi_docas(current_date - 7, current_date) t))::text, true);
reset role;

-- ---------------------------------------------------------------------
-- 1. Cadastro
-- ---------------------------------------------------------------------
create schema if not exists org;

create table if not exists org.clients (
  id         uuid primary key default gen_random_uuid(),
  code       text not null unique check (code = upper(code) and length(code) between 1 and 50),
  name       text not null,
  created_at timestamptz not null default now()
);

create table if not exists org.sites (
  id           uuid primary key default gen_random_uuid(),
  client_id    uuid not null references org.clients (id),
  code         text not null check (code = upper(code) and length(code) between 1 and 50),
  name         text not null,
  timezone     text not null default 'America/Sao_Paulo',
  public_panel boolean not null default false,
  created_at   timestamptz not null default now(),
  unique (client_id, code)
);
-- No máximo um site aberto sem login
create unique index if not exists ux_sites_public_panel on org.sites (public_panel) where public_panel;

create table if not exists org.collector_sites (
  collector_id uuid primary key,
  site_id      uuid not null references org.sites (id),
  assigned_at  timestamptz not null default now()
);
create index if not exists ix_collector_sites_site on org.collector_sites (site_id);

-- all = todos os clientes (equipe R&M); client = todos os sites do cliente; site = um site
create table if not exists org.user_access (
  id        uuid primary key default gen_random_uuid(),
  user_id   uuid not null references auth.users (id) on delete cascade,
  scope     text not null check (scope in ('all', 'client', 'site')),
  client_id uuid references org.clients (id),
  site_id   uuid references org.sites (id),
  can_edit  boolean not null default false,
  check ((scope = 'all'    and client_id is null     and site_id is null)
      or (scope = 'client' and client_id is not null and site_id is null)
      or (scope = 'site'   and client_id is null     and site_id is not null)),
  unique nulls not distinct (user_id, scope, client_id, site_id)
);

-- Ativação de docas dos demais sites; o site do painel aberto continua em public.dock_settings
create table if not exists org.dock_settings (
  site_id        uuid not null references org.sites (id),
  dock_code      text not null check (dock_code = upper(dock_code) and length(dock_code) between 1 and 50),
  enabled        boolean not null default true,
  updated_at_utc timestamptz not null default now(),
  primary key (site_id, dock_code)
);

-- ---------------------------------------------------------------------
-- 2. Quem vê o quê. argus.site_id só restringe, nunca amplia o acesso.
-- ---------------------------------------------------------------------
create or replace function org.sees_public_site()
returns boolean language sql stable security definer set search_path = '' as $$
  select auth.uid() is null or not exists (select 1 from org.user_access a where a.user_id = auth.uid())
$$;

create or replace function org.visible_sites()
returns uuid[] language sql stable security definer set search_path = '' as $$
  select coalesce(array_agg(s.id), '{}')
  from org.sites s
  where (case when org.sees_public_site() then s.public_panel
              else exists (select 1 from org.user_access a
                           where a.user_id = auth.uid()
                             and (a.scope = 'all' or a.client_id = s.client_id or a.site_id = s.id)) end)
    and (nullif(current_setting('argus.site_id', true), '') is null
         or s.id = nullif(current_setting('argus.site_id', true), '')::uuid)
$$;

create or replace function org.visible_collectors()
returns uuid[] language sql stable security definer set search_path = '' as $$
  select coalesce(array_agg(c.collector_id), '{}')
  from org.collector_sites c where c.site_id = any (org.visible_sites())
$$;

create or replace function org.can_edit_site(p_site uuid)
returns boolean language sql stable security definer set search_path = '' as $$
  select exists (select 1 from org.user_access a join org.sites s on s.id = p_site
                 where a.user_id = auth.uid() and a.can_edit
                   and (a.scope = 'all' or a.client_id = s.client_id or a.site_id = s.id))
$$;

-- ---------------------------------------------------------------------
-- 3. Site atual da produção: recebe os coletores que já têm docas.
--    Nomes provisórios; troque no cadastro (não versione nome de cliente).
-- ---------------------------------------------------------------------
do $$
declare v_client uuid; v_site uuid;
begin
  if not exists (select 1 from org.sites where public_panel) then
    insert into org.clients (code, name) values ('CLIENTE-DOCAS', 'Cliente das docas') returning id into v_client;
    insert into org.sites (client_id, code, name, public_panel)
    values (v_client, 'SITE-DOCAS', 'Site das docas', true) returning id into v_site;
    insert into org.collector_sites (collector_id, site_id)
    select c.id, v_site from argus.collectors c
    where exists (select 1 from argus.dock_mappings m where m.collector_id = c.id)
       or exists (select 1 from argus.dock_stays s where s.collector_id = c.id)
    on conflict do nothing;
  end if;
end $$;

-- ---------------------------------------------------------------------
-- 4. Leitura por site
-- ---------------------------------------------------------------------
do $$
declare t text;
begin
  foreach t in array array['collectors','cameras','dock_mappings','metadata_events','dock_stays','dock_notifications'] loop
    execute format('drop policy if exists lovable_read on argus.%I', t);
    execute format('create policy lovable_read on argus.%I for select to anon, authenticated using (%I = any ((select org.visible_collectors())::uuid[]))',
                   t, case t when 'collectors' then 'id' else 'collector_id' end);
  end loop;
end $$;

alter table org.clients         enable row level security;
alter table org.sites           enable row level security;
alter table org.collector_sites enable row level security;
alter table org.user_access     enable row level security;
alter table org.dock_settings   enable row level security;

revoke all on all tables in schema org from anon, authenticated;
grant usage on schema org to anon, authenticated;
grant select on org.clients, org.sites, org.collector_sites, org.dock_settings to anon, authenticated;
grant insert, update on org.dock_settings to authenticated;

drop policy if exists sites_read on org.sites;
create policy sites_read on org.sites for select to anon, authenticated using (id = any ((select org.visible_sites())::uuid[]));
drop policy if exists clients_read on org.clients;
create policy clients_read on org.clients for select to anon, authenticated
  using (id in (select s.client_id from org.sites s));
drop policy if exists collector_sites_read on org.collector_sites;
create policy collector_sites_read on org.collector_sites for select to anon, authenticated
  using (site_id = any ((select org.visible_sites())::uuid[]));
drop policy if exists dock_settings_read on org.dock_settings;
create policy dock_settings_read on org.dock_settings for select to anon, authenticated
  using (site_id = any ((select org.visible_sites())::uuid[]));
drop policy if exists dock_settings_insert on org.dock_settings;
create policy dock_settings_insert on org.dock_settings for insert to authenticated with check (org.can_edit_site(site_id));
drop policy if exists dock_settings_update on org.dock_settings;
create policy dock_settings_update on org.dock_settings for update to authenticated
  using (org.can_edit_site(site_id)) with check (org.can_edit_site(site_id));

-- O relatório semanal é do site do painel aberto: lê quem enxerga esse site
drop policy if exists weekly_reports_read on public.weekly_reports;
create policy weekly_reports_read on public.weekly_reports for select to anon, authenticated 
  using (exists (select 1 from org.sites s where s.public_panel));

-- ---------------------------------------------------------------------
-- 5. Views das docas: mesmas colunas. O filtro repetido aqui vale também
--    para o relatório semanal, que roda como dono das tabelas (sem RLS).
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
       s.updated_at_utc
from argus.dock_stays s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id
where s.collector_id = any ((select org.visible_collectors())::uuid[]);

create or replace view public.v_dock_status with (security_invoker = true) as
with last_stay as (
  select distinct on (s.collector_id, upper(s.dock_code)) s.*
  from argus.dock_stays s
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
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
-- 6. Novos objetos para telas com seleção de cliente e site
-- ---------------------------------------------------------------------
create or replace view public.v_sites with (security_invoker = true) as
select s.id as site_id, s.code as site_code, s.name as site_name, s.timezone,
       c.id as client_id, c.code as client_code, c.name as client_name
from org.sites s join org.clients c on c.id = s.client_id;

-- Liga o collector_id das views ao site
create or replace view public.v_site_collectors with (security_invoker = true) as
select cs.site_id, cs.collector_id, co.machine_name, co.last_sync_utc,
       co.last_sync_utc > now() - interval '2 minutes' as online
from org.collector_sites cs join argus.collectors co on co.id = cs.collector_id;

revoke all on public.v_sites, public.v_site_collectors from anon, authenticated;
grant select on public.v_sites, public.v_site_collectors to anon, authenticated;

-- Os códigos de doca se repetem entre sites (D01): quem vê mais de um site usa estas versões.
create or replace function public.kpi_docas_site(p_site uuid, p_de date, p_ate date, p_so_ativas boolean default true)
returns table (doca text, turno text,
               permanencias bigint, concluidas bigint, em_andamento bigint, interrompidas bigint,
               mediana_min numeric, p90_min numeric, media_min numeric, maior_min numeric,
               acima_laranja bigint, acima_laranja_pct numeric,
               horas_observadas numeric, horas_ocupadas numeric, ocupacao_pct numeric, livre_pct numeric,
               intervalo_mediano_min numeric, chegadas_por_dia numeric)
language plpgsql stable set search_path = public as $$
begin
  if p_site is null then raise exception 'Informe o site.'; end if;
  perform set_config('argus.site_id', p_site::text, true);
  return query select * from public.kpi_docas(p_de, p_ate, p_so_ativas);
  perform set_config('argus.site_id', '', true);
end $$;

create or replace function public.heatmap_docas_site(p_site uuid, p_de date, p_ate date, p_doca text default null, p_so_ativas boolean default true)
returns table (dia_semana int, dia_semana_nome text, hora int, dias int,
               chegadas bigint, chegadas_por_dia numeric, ocupacao_pct numeric)
language plpgsql stable set search_path = public as $$
begin
  if p_site is null then raise exception 'Informe o site.'; end if;
  perform set_config('argus.site_id', p_site::text, true);
  return query select * from public.heatmap_docas(p_de, p_ate, p_doca, p_so_ativas);
  perform set_config('argus.site_id', '', true);
end $$;

create or replace function public.pareto_excessos_site(p_site uuid, p_de date, p_ate date, p_dimensao text default 'doca',
                                                       p_limite_seg int default 2460, p_so_ativas boolean default true)
returns table (categoria text, ocorrencias bigint, permanencias bigint, ocorrencias_pct numeric,
               horas_excedentes numeric, pct numeric, pct_acumulado numeric, classe text)
language plpgsql stable set search_path = public as $$
begin
  if p_site is null then raise exception 'Informe o site.'; end if;
  perform set_config('argus.site_id', p_site::text, true);
  return query select * from public.pareto_excessos(p_de, p_ate, p_dimensao, p_limite_seg, p_so_ativas);
  perform set_config('argus.site_id', '', true);
end $$;

grant execute on function public.kpi_docas_site(uuid, date, date, boolean),
                          public.heatmap_docas_site(uuid, date, date, text, boolean),
                          public.pareto_excessos_site(uuid, date, date, text, int, boolean) to anon, authenticated;

-- ---------------------------------------------------------------------
-- 7. Conferência: o painel sem login tem de continuar idêntico
-- ---------------------------------------------------------------------
set local role anon;
select set_config('argus.depois', jsonb_build_object(
  'v_dock_status', (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_status t),
  'v_dock_stays',  (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_stays t),
  'v_dock_alerts', (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from public.v_dock_alerts t),
  'kpi_docas',     (select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '')
                    from public.kpi_docas(current_date - 7, current_date) t))::text, true);
reset role;

do $$
declare v text;
begin
  select string_agg(a.key, ', ') into v
  from jsonb_each_text(current_setting('argus.antes')::jsonb) a
  join jsonb_each_text(current_setting('argus.depois')::jsonb) d using (key)
  where a.value is distinct from d.value;
  if v is not null then
    raise exception 'O painel de docas mudaria em: %. Nada foi aplicado.', v;
  end if;
end $$;

notify pgrst, 'reload schema';
commit;

-- Resultado: site de cada coletor. "SEM SITE" = dados ocultos até ser atribuído.
select c.id as collector_id, c.machine_name, c.last_sync_utc,
       coalesce(cl.code || ' / ' || s.code, 'SEM SITE') as site, s.public_panel
from argus.collectors c
left join org.collector_sites cs on cs.collector_id = c.id
left join org.sites s on s.id = cs.site_id
left join org.clients cl on cl.id = s.client_id
order by c.last_sync_utc desc;

-- ---------------------------------------------------------------------
-- Cadastro do dia a dia (ajuste e rode separadamente)
-- ---------------------------------------------------------------------
-- Novo cliente e site:
--   with c as (insert into org.clients (code, name) values ('CLIENTE-B', 'Nome do cliente') returning id)
--   insert into org.sites (client_id, code, name) select id, 'SITE-1', 'Nome do site' from c;
--
-- Atribuir um coletor. Necessário também após reinstalar um coletor com banco novo, pois o collector_id muda:
--   insert into org.collector_sites (collector_id, site_id)
--   select '<collector_id>', s.id from org.sites s join org.clients c on c.id = s.client_id
--   where c.code = 'CLIENTE-B' and s.code = 'SITE-1'
--   on conflict (collector_id) do update set site_id = excluded.site_id, assigned_at = now();
--
-- Dar acesso a um usuário já criado em Authentication > Users:
--   insert into org.user_access (user_id, scope, client_id)
--   select '<user_id>', 'client', id from org.clients where code = 'CLIENTE-B';
