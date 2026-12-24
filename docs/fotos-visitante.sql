-- =====================================================================
-- Fotos dos caminhões também para quem abre o painel sem login. Supabase Docas, rodar inteiro como postgres.
-- Pré-requisitos: separacao-clientes-sites.sql e fotos-permanencias.sql já aplicados.
--
-- ATENÇÃO (LGPD): depois deste script, qualquer pessoa com o endereço do painel vê as fotos do site do painel aberto, com
-- placas e pessoas. Os outros sites continuam só para quem tem acesso cadastrado. Só leitura: não dá ao visitante nenhuma
-- permissão para alterar. A tabela argus.stay_photos continua fechada. Pode ser rodado de novo.
-- Rodar fotos-permanencias.sql outra vez volta a exigir login. Desfazer: fotos-visitante-desfazer.sql
-- =====================================================================
begin;
set local lock_timeout = '5s';

-- Mesma regra do restante do painel: visitante vê o site do painel aberto; com login, os sites do cadastro.
create or replace function org.can_see_photos(p_collector uuid)
returns boolean language sql stable security definer set search_path = '' as $$
  select coalesce(p_collector = any (org.visible_collectors()), false)
$$;
revoke execute on function org.can_see_photos(uuid) from public, anon, authenticated;
grant execute on function public.fotos_permanencia(uuid, int, text, timestamptz, timestamptz) to anon;

notify pgrst, 'reload schema';
commit;

-- Conferência: espera-se visitante_acessa = true e tabela_aberta = false
select has_function_privilege('anon', 'public.fotos_permanencia(uuid,int,text,timestamptz,timestamptz)', 'execute') as visitante_acessa,
       has_table_privilege('anon', 'argus.stay_photos', 'select') as tabela_aberta;
