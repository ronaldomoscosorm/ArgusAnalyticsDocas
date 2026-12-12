-- Desfaz permissoes-docas-site.sql: remove a view v_my_sites e a função set_dock_enabled.
-- Não apaga nenhuma configuração gravada: org.dock_settings e public.dock_settings ficam como estão.
-- Depois de desfazer, o painel só consegue ativar e desativar docas do site do painel aberto.
begin;
set local lock_timeout = '5s';

drop function if exists public.set_dock_enabled(uuid, text, boolean);
drop view if exists public.v_my_sites;

notify pgrst, 'reload schema';
commit;
