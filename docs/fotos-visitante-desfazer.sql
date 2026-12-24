-- Desfaz fotos-visitante.sql: as fotos voltam a exigir login e acesso cadastrado ao site. Nenhuma foto é apagada.
begin;
set local lock_timeout = '5s';
create or replace function org.can_see_photos(p_collector uuid)
returns boolean language sql stable security definer set search_path = '' as $$
  select auth.uid() is not null and exists (
    select 1 from org.collector_sites c
    join org.sites s on s.id = c.site_id
    join org.user_access a on a.user_id = auth.uid()
                          and (a.scope = 'all' or a.client_id = s.client_id or a.site_id = s.id)
    where c.collector_id = p_collector)
$$;
revoke execute on function org.can_see_photos(uuid) from public, anon, authenticated;
revoke execute on function public.fotos_permanencia(uuid, int, text, timestamptz, timestamptz) from anon;
notify pgrst, 'reload schema';
commit;

-- Conferência: espera-se visitante_acessa = false
select has_function_privilege('anon', 'public.fotos_permanencia(uuid,int,text,timestamptz,timestamptz)', 'execute') as visitante_acessa;
