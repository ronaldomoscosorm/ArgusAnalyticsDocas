-- =====================================================================
-- Placas do AXIS License Plate Verifier (coletor 1.0.22+)
-- Projeto Supabase: Docas. Rodar inteiro no SQL Editor, como postgres.
-- Pré-requisito: separacao-clientes-sites.sql aplicado (org.visible_collectors).
--
-- O coletor com usuário administrador cria as tabelas argus.plate_reads e argus.plate_dock_links sozinho.
-- Este script:
--   1. cria as tabelas, se ainda não existirem (coletor com acesso restrito não cria);
--   2. dá ao acesso restrito (argus_collector, se existir) permissão de gravar só os próprios dados;
--   3. libera a leitura por site SÓ PARA USUÁRIO COM LOGIN: placa é dado pessoal (LGPD). O painel sem login não vê placas;
--   4. cria as views public.v_plate_reads e public.v_dock_stay_plates (placa de cada permanência).
-- Não altera v_dock_stays, v_dock_status nem nada que o painel atual usa.
-- Pode ser rodado de novo. Para desfazer: placas-lpv-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

-- ---------------------------------------------------------------------
-- 1. Tabelas (iguais às criadas pelo coletor)
-- ---------------------------------------------------------------------
create table if not exists argus.plate_dock_links (
    collector_id uuid not null,
    id int not null,
    camera_id int not null,
    area text,
    dock_code text not null,
    start_capture boolean not null,
    valid_from_utc timestamptz not null,
    valid_to_utc timestamptz,
    primary key (collector_id, id));

create table if not exists argus.plate_reads (
    collector_id uuid not null,
    id bigint not null,
    camera_id int,
    capture_session_id int,
    time_utc timestamptz not null,
    received_at_utc timestamptz not null,
    topic text,
    plate text not null,
    plate_normalized text not null,
    event_type text,
    country text,
    region text,
    area text,
    direction text,
    list_name text,
    confidence double precision,
    vehicle_id text,
    dock_code text,
    plate_dock_link_id int,
    primary key (collector_id, id));
create index if not exists ix_plate_reads_time on argus.plate_reads (collector_id, time_utc);
create index if not exists ix_plate_reads_dock_time on argus.plate_reads (collector_id, upper(dock_code), time_utc) where dock_code is not null;
create index if not exists ix_plate_reads_plate on argus.plate_reads (plate_normalized);

alter table argus.plate_dock_links enable row level security;
alter table argus.plate_reads enable row level security;
revoke all on argus.plate_dock_links, argus.plate_reads from anon;

-- ---------------------------------------------------------------------
-- 2. Acesso restrito do coletor (acesso-coletor-restrito.sql)
-- ---------------------------------------------------------------------
do $$
declare t text;
begin
  if exists (select 1 from pg_roles where rolname = 'argus_collector') then
    grant select, insert, update on argus.plate_reads to argus_collector;
    grant select, insert, update, delete on argus.plate_dock_links to argus_collector;
    foreach t in array array['plate_reads','plate_dock_links'] loop
      execute format('drop policy if exists collector_own on argus.%I', t);
      execute format('create policy collector_own on argus.%I for all to argus_collector using (collector_id = (select org.login_collector())) with check (collector_id = (select org.login_collector()))', t);
    end loop;
  end if;
end $$;

-- ---------------------------------------------------------------------
-- 3. Leitura por site, só com login
-- ---------------------------------------------------------------------
do $$
declare t text;
begin
  foreach t in array array['plate_reads','plate_dock_links'] loop
    execute format('drop policy if exists lovable_read on argus.%I', t);
    execute format('create policy lovable_read on argus.%I for select to authenticated using (collector_id = any ((select org.visible_collectors())::uuid[]))', t);
  end loop;
end $$;
grant select on argus.plate_reads, argus.plate_dock_links to authenticated;

-- ---------------------------------------------------------------------
-- 4. Views
-- ---------------------------------------------------------------------
create or replace view public.v_plate_reads with (security_invoker = true) as
select r.collector_id,
       r.id,
       r.camera_id,
       c.name as camera_name,
       r.time_utc,
       r.plate,
       r.plate_normalized,
       r.event_type,
       r.country,
       r.region,
       r.area,
       r.direction,
       r.list_name,
       r.confidence,
       r.vehicle_id,
       r.dock_code,
       r.dock_code is not null as linked_to_dock
from argus.plate_reads r
left join argus.cameras c on c.collector_id = r.collector_id and c.id = r.camera_id
where r.collector_id = any ((select org.visible_collectors())::uuid[]);

-- Placa de cada permanência: a mesma regra do coletor (PlateStayMatcher), com janela de 300 s.
-- Início da busca: entrada menos 300 s, nunca antes da saída da permanência anterior da mesma doca.
-- Vale a leitura mais recente até a entrada; sem ela, a primeira depois da entrada, até 300 s e até a saída.
create or replace view public.v_dock_stay_plates with (security_invoker = true) as
with stays as (
  select s.collector_id, s.camera_id, s.dock_code, s.start_utc, s.end_utc, s.end_status,
         greatest(s.start_utc - interval '300 seconds',
                  coalesce(lag(s.end_utc) over (partition by s.collector_id, upper(s.dock_code) order by s.start_utc), '-infinity')) as search_from,
         lag(s.end_utc) over (partition by s.collector_id, upper(s.dock_code) order by s.start_utc) as previous_end
  from argus.dock_stays s
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
)
select st.collector_id, st.camera_id, st.dock_code, st.start_utc, st.end_utc, st.end_status,
       p.plate, p.time_utc as plate_read_at_utc, p.id as plate_read_id,
       coalesce(n.distinct_plates, 0) as distinct_plates
from stays st
left join lateral (
  select x.plate, x.time_utc, x.id from (
    (select r.plate, r.time_utc, r.id, 0 as pref
     from argus.plate_reads r
     where r.collector_id = st.collector_id and upper(r.dock_code) = upper(st.dock_code)
       and r.time_utc >= st.start_utc - interval '300 seconds'
       and (st.previous_end is null or r.time_utc > st.previous_end)
       and r.time_utc <= st.start_utc
     order by r.time_utc desc, r.id desc limit 1)
    union all
    (select r.plate, r.time_utc, r.id, 1 as pref
     from argus.plate_reads r
     where r.collector_id = st.collector_id and upper(r.dock_code) = upper(st.dock_code)
       and r.time_utc > st.start_utc and r.time_utc <= st.start_utc + interval '300 seconds' and r.time_utc <= st.end_utc
     order by r.time_utc, r.id limit 1)
  ) x order by x.pref limit 1
) p on true
left join lateral (
  select count(distinct r.plate_normalized)::int as distinct_plates
  from argus.plate_reads r
  where p.plate is not null
    and r.collector_id = st.collector_id and upper(r.dock_code) = upper(st.dock_code)
    and r.time_utc >= st.start_utc - interval '300 seconds'
    and (st.previous_end is null or r.time_utc > st.previous_end)
    and r.time_utc <= st.end_utc
) n on true;

revoke all on public.v_plate_reads, public.v_dock_stay_plates from anon;
grant select on public.v_plate_reads, public.v_dock_stay_plates to authenticated;

notify pgrst, 'reload schema';
commit;

-- Conferência: leituras por coletor e quantas estão ligadas a docas
select collector_id, count(*) as leituras, count(dock_code) as ligadas_a_docas, max(time_utc) as ultima
from argus.plate_reads group by collector_id;
