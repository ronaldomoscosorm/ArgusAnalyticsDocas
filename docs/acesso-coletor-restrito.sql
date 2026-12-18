-- =====================================================================
-- Acesso restrito para coletores, versão 1
-- Rodar no SQL Editor depois de separacao-clientes-sites.sql.
--
-- Cada coletor restrito usa um usuário próprio do banco, que só grava e lê os dados
-- dele no esquema argus. Exige o coletor 1.0.12 ou superior.
-- Não altera o coletor que já usa a conexão de administrador: o dono das tabelas
-- não passa pelas políticas criadas aqui. Pode ser rodado de novo.
--
-- O usuário é ligado a um site e, na primeira conexão, ao coletor que o usou.
-- Para desfazer: acesso-coletor-restrito-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

-- Estrutura usada pelos coletores a partir da 1.0.10 (o coletor restrito não cria tabelas)
create table if not exists argus.docks (
    collector_id uuid not null,
    dock_code text not null,
    enabled boolean not null,
    updated_at_utc timestamptz,
    primary key (collector_id, dock_code));
alter table argus.docks enable row level security;

do $$
begin
  if not exists (select 1 from pg_roles where rolname = 'argus_collector') then
    create role argus_collector nologin;
  end if;
end $$;

create table if not exists org.collector_logins (
  role_name    text primary key,
  site_id      uuid not null references org.sites (id),
  collector_id uuid unique,
  claimed_at   timestamptz,
  created_at   timestamptz not null default now()
);
alter table org.collector_logins enable row level security;
revoke all on org.collector_logins from anon, authenticated;

-- Coletor ligado ao usuário desta conexão
create or replace function org.login_collector()
returns uuid language sql stable security definer set search_path = '' as $$
  select l.collector_id from org.collector_logins l where l.role_name = session_user
$$;

-- Chamada pelo coletor ao conectar. Devolve a versão da estrutura disponível.
create or replace function argus.claim_collector(p_collector uuid)
returns int language plpgsql security definer set search_path = '' as $$
declare l org.collector_logins;
begin
  select * into l from org.collector_logins where role_name = session_user for update;
  if not found then
    raise exception 'Este usuário do banco não está cadastrado para nenhum site.';
  end if;
  if l.collector_id is null then
    if p_collector is null
       or exists (select 1 from argus.collectors c where c.id = p_collector)
       or exists (select 1 from org.collector_sites s where s.collector_id = p_collector and s.site_id <> l.site_id)
       or exists (select 1 from org.collector_logins o where o.collector_id = p_collector) then
      raise exception 'Este coletor já está cadastrado no Supabase com outro acesso.';
    end if;
    update org.collector_logins set collector_id = p_collector, claimed_at = now() where role_name = session_user;
    insert into org.collector_sites (collector_id, site_id) values (p_collector, l.site_id) on conflict do nothing;
  elsif l.collector_id is distinct from p_collector then
    raise exception 'Este acesso pertence a outro coletor. Se o coletor foi reinstalado, libere o acesso no Supabase.';
  end if;
  return 2;
end $$;

revoke execute on function org.login_collector(), argus.claim_collector(uuid) from public, anon, authenticated;
grant execute on function org.login_collector(), argus.claim_collector(uuid) to argus_collector;
grant usage on schema argus to argus_collector;

grant select, insert, update on argus.collectors, argus.capture_sessions, argus.dock_notifications to argus_collector;
grant select, insert on argus.metadata_events to argus_collector;
grant select, insert, update, delete on argus.cameras, argus.dock_mappings, argus.docks, argus.dock_stays to argus_collector;
-- Placas (coletor 1.0.22+): só se as tabelas já existem (placas-lpv.sql as cria).
do $$ begin
  if to_regclass('argus.plate_reads') is not null then grant select, insert, update on argus.plate_reads to argus_collector; end if;
  if to_regclass('argus.plate_dock_links') is not null then grant select, insert, update, delete on argus.plate_dock_links to argus_collector; end if;
end $$;
-- Turnos e turmas (coletor 1.0.25+): só se as tabelas já existem (turnos-turmas.sql as cria).
do $$ begin
  if to_regclass('argus.shift_configs') is not null then grant select, insert, update, delete on argus.shift_configs to argus_collector; end if;
  if to_regclass('argus.shift_overrides') is not null then grant select, insert, update, delete on argus.shift_overrides to argus_collector; end if;
  if to_regclass('argus.shift_config_log') is not null then grant select, insert on argus.shift_config_log to argus_collector; end if;
end $$;

do $$
declare t text; c text;
begin
  foreach t in array array['collectors','cameras','dock_mappings','docks','capture_sessions','metadata_events','dock_stays','dock_notifications',
                           'plate_reads','plate_dock_links','shift_configs','shift_overrides','shift_config_log'] loop
    continue when to_regclass('argus.' || t) is null;
    c := case t when 'collectors' then 'id' else 'collector_id' end;
    execute format('drop policy if exists collector_own on argus.%I', t);
    execute format('create policy collector_own on argus.%I for all to argus_collector using (%I = (select org.login_collector())) with check (%I = (select org.login_collector()))', t, c, c);
  end loop;
end $$;

commit;

-- Situação dos acessos
select l.role_name, c.code || ' / ' || s.code as site, l.collector_id, l.claimed_at, r.rolcanlogin as liberado
from org.collector_logins l
join org.sites s on s.id = l.site_id join org.clients c on c.id = s.client_id
left join pg_roles r on r.rolname = l.role_name;

-- Manutenção (ajuste e rode separadamente):
--   Bloquear:                  alter role <usuario> nologin;
--   Coletor reinstalado:       update org.collector_logins set collector_id = null, claimed_at = null where role_name = '<usuario>';
