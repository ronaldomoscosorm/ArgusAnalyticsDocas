-- Remove os acessos restritos. Os dados já enviados são mantidos; o coletor com conexão de administrador não é afetado.
begin;
set local lock_timeout = '5s';
do $$
declare t text; r record;
begin
  foreach t in array array['collectors','cameras','dock_mappings','docks','capture_sessions','metadata_events','dock_stays','dock_notifications'] loop
    execute format('drop policy if exists collector_own on argus.%I', t);
  end loop;
  for r in select l.role_name from org.collector_logins l join pg_roles p on p.rolname = l.role_name loop
    execute format('drop role %I', r.role_name);
  end loop;
end $$;
revoke all on all tables in schema argus from argus_collector;
revoke usage on schema argus from argus_collector;
drop function if exists argus.claim_collector(uuid);
drop function if exists org.login_collector();
drop table if exists org.collector_logins;
drop role if exists argus_collector;
commit;
