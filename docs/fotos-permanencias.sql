-- =====================================================================
-- Fotos de entrada e saída dos caminhões (coletor 1.0.31+), 23/12/2026. Supabase Docas, rodar inteiro como postgres.
-- Pré-requisito: separacao-clientes-sites.sql já aplicado.
--
-- O coletor grava até 4 fotos por permanência em argus.stay_photos, pela conexão da réplica. O painel lê só pela função
-- public.fotos_permanencia, que exige login e acesso cadastrado ao site: as fotos mostram placas e pessoas (LGPD).
-- Visitante e usuário sem acesso ao site não veem nada, nem no site do painel aberto. Fotos com mais de 90 dias são apagadas
-- todo dia. Não altera nenhum objeto existente. Pode ser rodado de novo. Desfazer: fotos-permanencias-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

create table if not exists argus.stay_photos (
  collector_id uuid not null,
  camera_id int not null,
  dock_code text not null,
  stay_start_utc timestamptz not null,
  stay_end_utc timestamptz not null,
  -- entry: chegando; parked: já parado; exit: última na vaga; leaving: saindo
  kind text not null check (kind in ('entry', 'parked', 'exit', 'leaving')),
  captured_at_utc timestamptz not null,
  jpeg bytea not null check (octet_length(jpeg) between 1 and 3000000),
  uploaded_at_utc timestamptz not null default now(),
  primary key (collector_id, camera_id, dock_code, stay_start_utc, kind));
-- JPEG já é comprimido: sem nova compressão, a gravação e a leitura ficam mais leves.
alter table argus.stay_photos alter column jpeg set storage external;
create index if not exists ix_stay_photos_captured on argus.stay_photos (captured_at_utc);

alter table argus.stay_photos enable row level security;
revoke all on argus.stay_photos from public, anon, authenticated;
do $$ begin
  -- Coletor com acesso restrito (acesso-coletor-restrito.sql): só as próprias fotos.
  if exists (select 1 from pg_roles where rolname = 'argus_collector') then
    execute 'grant select, insert, update, delete on argus.stay_photos to argus_collector';
    execute 'drop policy if exists collector_own on argus.stay_photos';
    execute 'create policy collector_own on argus.stay_photos for all to argus_collector using (collector_id = (select org.login_collector())) with check (collector_id = (select org.login_collector()))';
  end if;
end $$;

-- Só com acesso cadastrado: org.visible_collectors() não serve, porque mostra o site do painel aberto a quem não tem acesso.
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

-- Fotos da permanência mostrada no painel. Ela pode unir várias do coletor: entrada da primeira e saída da última.
-- Erros na API: 22023 -> 400, 42501 -> 403.
create or replace function public.fotos_permanencia(p_collector uuid, p_camera int, p_dock text, p_start timestamptz, p_end timestamptz)
returns table (kind text, captured_at_utc timestamptz, jpeg_base64 text)
language plpgsql stable security definer set search_path = '' as $$
begin
  if p_collector is null or p_camera is null or p_dock is null or p_start is null or p_end is null or p_end < p_start then
    raise exception 'Informe a permanência.' using errcode = '22023';
  end if;
  if not org.can_see_photos(p_collector) then
    raise exception 'Você não tem permissão para ver as fotos deste site.' using errcode = '42501';
  end if;
  return query
  with f as (
    select p.kind, p.captured_at_utc, p.jpeg, p.stay_start_utc
    from argus.stay_photos p
    where p.collector_id = p_collector and p.camera_id = p_camera and p.dock_code = p_dock
      and p.stay_start_utc < p_end and p.stay_end_utc > p_start),
  chosen as (
    (select distinct on (f.kind) f.* from f where f.kind in ('entry', 'parked')
       and f.stay_start_utc = (select min(x.stay_start_utc) from f x) order by f.kind)
    union all
    (select distinct on (f.kind) f.* from f where f.kind in ('exit', 'leaving')
       and f.stay_start_utc = (select max(x.stay_start_utc) from f x) order by f.kind))
  select c.kind, c.captured_at_utc, translate(encode(c.jpeg, 'base64'), E'\n', '') from chosen c order by c.captured_at_utc;
end $$;
revoke execute on function public.fotos_permanencia(uuid, int, text, timestamptz, timestamptz) from public, anon;
grant execute on function public.fotos_permanencia(uuid, int, text, timestamptz, timestamptz) to authenticated;

-- Prazo de guarda. Para mudar, altere os 90 dias e rode este bloco de novo.
do $$ begin
  if exists (select 1 from pg_extension where extname = 'pg_cron') then
    perform cron.schedule('argus-fotos-prazo', '20 6 * * *',
      $job$delete from argus.stay_photos where captured_at_utc < now() - interval '90 days'$job$);
  else
    raise warning 'pg_cron inativo: as fotos antigas não serão apagadas. Ative em Database > Extensions e rode de novo.';
  end if;
end $$;

notify pgrst, 'reload schema';
commit;

-- Conferência: espera-se 0 fotos, visitante sem acesso (false) e a agenda ativa (1)
select (select count(*) from argus.stay_photos) as fotos,
       has_function_privilege('anon', 'public.fotos_permanencia(uuid,int,text,timestamptz,timestamptz)', 'execute') as visitante_acessa,
       (select count(*) from cron.job where jobname = 'argus-fotos-prazo') as agenda;
