-- =====================================================================
-- Permissão e gravação da ativação de docas por site, versão 1
-- Projeto Supabase: Docas. Rodar no SQL Editor, como postgres,
-- depois de separacao-clientes-sites.sql. Base: docs/prd-frontend-clientes-sites.md (8.1 e 8.2).
--
-- Cria dois objetos para o painel:
--   public.v_my_sites                 sites que o usuário vê, se é o site do painel aberto e se pode editar as docas
--   public.set_dock_enabled(...)      ativa ou desativa uma doca do site, sem expor o esquema org na API
--
-- Não altera tabelas, views nem políticas existentes. O painel atual não muda.
-- Pode ser rodado de novo. Para desfazer: permissoes-docas-site-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

-- ---------------------------------------------------------------------
-- 1. Sites visíveis e permissão de edição
--    Lê org.sites com as políticas de quem consulta (security_invoker):
--    visitante vê só o site do painel aberto; usuário logado, os sites dele.
--    Site do painel aberto: editável por quem o vê, como já é hoje em public.dock_settings.
-- ---------------------------------------------------------------------
create or replace view public.v_my_sites with (security_invoker = true) as
select s.id as site_id,
       s.public_panel,
       case when s.public_panel then true else org.can_edit_site(s.id) end as can_edit
from org.sites s;

revoke all on public.v_my_sites from anon, authenticated;
grant select on public.v_my_sites to anon, authenticated;

-- ---------------------------------------------------------------------
-- 2. Ativar ou desativar uma doca
--    Roda com as permissões de quem chama (security invoker): as políticas
--    de org.sites, org.dock_settings e public.dock_settings continuam valendo.
--    Erros devolvidos ao painel (API REST):
--      22023 -> 400  dados incompletos
--      P0002 -> 404  site não encontrado ou não visível para o usuário
--      42501 -> 403  sem permissão de edição
-- ---------------------------------------------------------------------
create or replace function public.set_dock_enabled(p_site uuid, p_dock text, p_enabled boolean)
returns void language plpgsql security invoker set search_path = '' as $$
declare
  v_dock   text := upper(trim(p_dock));
  v_public boolean;
begin
  if p_site is null or coalesce(v_dock, '') = '' or p_enabled is null then
    raise exception 'Informe o site, a doca e se ela fica ativa.' using errcode = '22023';
  end if;

  select s.public_panel into v_public from org.sites s where s.id = p_site;
  if not found then
    raise exception 'Site não encontrado.' using errcode = 'P0002';
  end if;

  if v_public then
    -- Mesmo lugar em que o painel grava hoje
    insert into public.dock_settings (dock_code, enabled) values (v_dock, p_enabled)
    on conflict (dock_code) do update set enabled = excluded.enabled;
  else
    if not org.can_edit_site(p_site) then
      raise exception 'Você não tem permissão para alterar as docas deste site.' using errcode = '42501';
    end if;
    insert into org.dock_settings (site_id, dock_code, enabled, updated_at_utc)
    values (p_site, v_dock, p_enabled, now())
    on conflict (site_id, dock_code) do update set enabled = excluded.enabled, updated_at_utc = now();
  end if;
end $$;

revoke execute on function public.set_dock_enabled(uuid, text, boolean) from public;
grant execute on function public.set_dock_enabled(uuid, text, boolean) to anon, authenticated;

notify pgrst, 'reload schema';
commit;

-- ---------------------------------------------------------------------
-- Conferência (rode separadamente)
-- ---------------------------------------------------------------------
-- Como visitante: deve listar só o site do painel aberto, com can_edit = true.
--   set role anon; select * from public.v_my_sites; reset role;
--
-- Uso pela API REST:
--   GET  /rest/v1/v_my_sites?select=site_id,public_panel,can_edit
--   POST /rest/v1/rpc/set_dock_enabled   {"p_site":"<site_id>","p_dock":"D01","p_enabled":false}
