-- =====================================================================
-- União manual de permanências (22/12/2026). Projeto Supabase: Docas. Rodar inteiro como postgres.
-- Pré-requisitos: permanencias-suspeitas.sql e juntar-pedacos-90s.sql já aplicados.
--
-- Para quando a câmera perde por minutos um caminhão que continua na doca (ex.: D05 em 22/12, 04:38 a 05:42, confirmado
-- pelas fotos do Collector) e o tempo recomeça do zero. Só as permanências indicadas são unidas; as demais não mudam.
--   select * from org.list_stays('D05');                   permanências das últimas 24 h e o intervalo antes de cada uma
--   select org.join_stay('D05', '2026-12-22 05:08:21');     une à anterior a permanência que começou nessa hora (Brasília)
--   select org.join_stay('D05', '<entrada>', false);       desfaz
-- As funções só rodam no SQL Editor (sem execução para anon/authenticated). A cor e o tempo mudam no painel e nos
-- indicadores; o coletor e o overlay da câmera continuam com o tempo deles.
-- Mantém a regra dos pedaços (juntar-pedacos-90s.sql). Pode ser rodado de novo: preserva as uniões.
-- Desfazer tudo: uniao-manual-desfazer.sql
-- =====================================================================

begin;
set local lock_timeout = '5s';

-- Intervalo sem detecção em que o caminhão continuou na doca
create table if not exists org.stay_joins (
  collector_id uuid not null,
  camera_id    int  not null,
  dock_code    text not null,
  from_utc     timestamptz not null,
  to_utc       timestamptz not null,
  active       boolean not null default true,
  updated_at   timestamptz not null default now(),
  primary key (collector_id, camera_id, dock_code, to_utc),
  check (to_utc > from_utc)
);
alter table org.stay_joins enable row level security;
revoke all on org.stay_joins from anon, authenticated;
grant select on org.stay_joins to anon, authenticated;
drop policy if exists stay_joins_read on org.stay_joins;
create policy stay_joins_read on org.stay_joins for select to anon, authenticated
  using (collector_id = any ((select org.visible_collectors())::uuid[]));

-- Igual à de juntar-pedacos-90s.sql, mais a união manual (joined)
create or replace view org.v_stays_merged with (security_invoker = true) as
with base as (
  select s.collector_id, s.camera_id, s.dock_code, s.start_utc, s.end_utc, s.duration_seconds, s.level, s.end_status, s.start_uncertain,
         s.drops_merged, s.longest_drop_seconds, s.gap_tolerance_seconds, s.minimum_duration_seconds, s.updated_at_utc,
         coalesce(r.min_truck_seconds, 600) as min_seconds,
         coalesce(r.merge_gap_seconds, 60) as gap_seconds,
         coalesce(r.fragment_gap_seconds, 90) as fragment_gap_seconds,
         max(s.end_utc) over (partition by s.collector_id, s.camera_id, s.dock_code order by s.start_utc
                              rows between unbounded preceding and 1 preceding) as prev_end,
         -- união manual: o caminhão continuou na doca no intervalo indicado
         exists (select 1 from org.stay_joins j
                 where j.active and j.collector_id = s.collector_id and j.camera_id = s.camera_id and j.dock_code = s.dock_code
                   and s.start_utc > j.from_utc and s.start_utc <= j.to_utc) as joined
  from argus.dock_stays s
  left join org.collector_sites cs on cs.collector_id = s.collector_id
  left join org.stay_rules r on r.site_id = cs.site_id
  where s.collector_id = any ((select org.visible_collectors())::uuid[])
), marked as (
  select b.*,
         sum(case when b.prev_end is null or (not b.joined and b.start_utc > b.prev_end + make_interval(secs => b.gap_seconds)) then 1 else 0 end)
           over (partition by b.collector_id, b.camera_id, b.dock_code order by b.start_utc) as grp
  from base b
), grouped as (
  select m.collector_id, m.camera_id, m.dock_code, m.grp,
         min(m.start_utc) as start_utc,
         max(m.end_utc) as end_utc,
         (array_agg(m.end_status order by m.end_utc desc, m.updated_at_utc desc, m.start_utc))[1] as end_status,
         (array_agg(m.start_uncertain order by m.start_utc))[1] as start_uncertain,
         (coalesce(sum(m.drops_merged) filter (where m.prev_end is null or m.start_utc >= m.prev_end), 0)
          + count(*) filter (where m.start_utc >= m.prev_end and (m.joined or m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds))))::integer as drops_merged,
         greatest(max(m.longest_drop_seconds),
                  max(extract(epoch from m.start_utc - m.prev_end)) filter (where m.joined or m.start_utc <= m.prev_end + make_interval(secs => m.gap_seconds))::double precision)
           as longest_drop_seconds,
         max(m.gap_tolerance_seconds) as gap_tolerance_seconds,
         max(m.minimum_duration_seconds) as minimum_duration_seconds,
         max(m.updated_at_utc) as updated_at_utc,
         max(m.min_seconds) as min_seconds,
         max(m.fragment_gap_seconds) as fragment_gap_seconds
  from marked m
  group by m.collector_id, m.camera_id, m.dock_code, m.grp
), chained as (
  select g.*,
         lag(g.end_utc) over w as prev_end,
         lag(extract(epoch from g.end_utc - g.start_utc)) over w as prev_seconds
  from grouped g
  window w as (partition by g.collector_id, g.camera_id, g.dock_code order by g.start_utc)
), marked2 as (
  select c.*,
         (c.prev_end is not null and c.start_utc <= c.prev_end + make_interval(secs => c.fragment_gap_seconds)
          and c.prev_seconds < c.min_seconds) as joins_previous
  from chained c
), regrouped0 as (
  select m.*, sum(case when m.joins_previous then 0 else 1 end)
           over (partition by m.collector_id, m.camera_id, m.dock_code order by m.start_utc) as grp2
  from marked2 m
), regrouped as (
  -- Só junta quando o conjunto tem uma parte de caminhão (min_truck_seconds ou mais): pedaços só curtos continuam separados.
  select r.*,
         case when max(extract(epoch from r.end_utc - r.start_utc)) over (partition by r.collector_id, r.camera_id, r.dock_code, r.grp2) >= r.min_seconds
              then 'j' || r.grp2 else 'g' || r.grp end as grp_final
  from regrouped0 r
), final as (
  select r.collector_id, r.camera_id, r.dock_code,
         min(r.start_utc) as start_utc,
         max(r.end_utc) as end_utc,
         (array_agg(r.end_status order by r.end_utc desc, r.updated_at_utc desc))[1] as end_status,
         (array_agg(r.start_uncertain order by r.start_utc))[1] as start_uncertain,
         (sum(r.drops_merged) + count(*) filter (where r.joins_previous and r.grp_final like 'j%'))::integer as drops_merged,
         greatest(max(r.longest_drop_seconds),
                  max(extract(epoch from r.start_utc - r.prev_end)) filter (where r.joins_previous and r.grp_final like 'j%')::double precision) as longest_drop_seconds,
         max(r.gap_tolerance_seconds) as gap_tolerance_seconds,
         max(r.minimum_duration_seconds) as minimum_duration_seconds,
         max(r.updated_at_utc) as updated_at_utc,
         max(r.min_seconds) as min_seconds
  from regrouped r
  group by r.collector_id, r.camera_id, r.dock_code, r.grp_final
)
select f.collector_id, f.camera_id, f.dock_code, f.start_utc, f.end_utc, f.end_status, f.start_uncertain, f.drops_merged, f.longest_drop_seconds,
       f.gap_tolerance_seconds, f.minimum_duration_seconds, f.updated_at_utc, f.min_seconds, d.duration_seconds,
       case
         when d.duration_seconds >= 4260 then 'Roxo'
         when d.duration_seconds >= 3360 then 'Vermelho'
         when d.duration_seconds >= 2460 then 'Laranja'
         when d.duration_seconds >= 30 then 'Amarelo'
       end as level
from final f
cross join lateral (select extract(epoch from f.end_utc - f.start_utc)::double precision as duration_seconds) d;

create or replace function org.list_stays(p_dock text)
returns table (entrada timestamp, saida timestamp, situacao text, minutos numeric, intervalo_antes_s int)
language sql stable set search_path = '' as $$
  select date_trunc('second', x.start_utc at time zone 'America/Sao_Paulo'),
         date_trunc('second', x.end_utc at time zone 'America/Sao_Paulo'),
         x.end_status, round((x.duration_seconds / 60)::numeric, 1), round(extract(epoch from x.start_utc - x.prev_end))::int
  from (select m.*, lag(m.end_utc) over (partition by m.collector_id, m.camera_id order by m.start_utc) as prev_end
        from org.v_stays_merged m where m.dock_code = upper(trim(p_dock))) x
  where x.end_utc > now() - interval '24 hours'
  order by x.start_utc desc
$$;

create or replace function org.join_stay(p_dock text, p_start timestamp, p_join boolean default true)
returns text language plpgsql set search_path = '' as $$
declare v record; v_prev timestamptz; v_n int;
begin
  if p_dock is null or p_start is null or p_join is null then
    raise exception 'Informe a doca e a entrada da permanência.';
  end if;

  if not p_join then
    update org.stay_joins j set active = false, updated_at = now()
    where j.active and j.dock_code = upper(trim(p_dock)) and j.collector_id = any (org.visible_collectors())
      and date_trunc('second', j.to_utc at time zone 'America/Sao_Paulo') = date_trunc('second', p_start);
    get diagnostics v_n = row_count;
    if v_n = 0 then raise exception 'Nenhuma união ativa da doca % com essa entrada.', p_dock; end if;
    return 'União desfeita.';
  end if;

  select count(*) into v_n from org.v_stays_merged m
  where m.dock_code = upper(trim(p_dock))
    and date_trunc('second', m.start_utc at time zone 'America/Sao_Paulo') = date_trunc('second', p_start);
  if v_n <> 1 then
    raise exception 'Encontradas % permanências da doca % com essa entrada. Confira em org.list_stays.', v_n, p_dock;
  end if;
  select m.* into v from org.v_stays_merged m
  where m.dock_code = upper(trim(p_dock))
    and date_trunc('second', m.start_utc at time zone 'America/Sao_Paulo') = date_trunc('second', p_start);

  select max(m.end_utc) into v_prev from org.v_stays_merged m
  where m.collector_id = v.collector_id and m.camera_id = v.camera_id and m.dock_code = v.dock_code and m.start_utc < v.start_utc;
  if v_prev is null then
    raise exception 'Não há permanência anterior para unir.';
  end if;
  if v.start_utc - v_prev > interval '1 hour' then
    raise exception 'O intervalo desde a permanência anterior passa de 1 hora.';
  end if;

  insert into org.stay_joins (collector_id, camera_id, dock_code, from_utc, to_utc)
  values (v.collector_id, v.camera_id, v.dock_code, v_prev, v.start_utc)
  on conflict (collector_id, camera_id, dock_code, to_utc) do update
    set from_utc = excluded.from_utc, active = true, updated_at = now();

  select m.start_utc, m.duration_seconds, m.level into v from org.v_stays_merged m
  where m.collector_id = v.collector_id and m.camera_id = v.camera_id and m.dock_code = v.dock_code
    and m.start_utc <= v_prev and m.end_utc >= v.start_utc;
  return format('Unida: entrada %s, %s min, %s.', to_char(v.start_utc at time zone 'America/Sao_Paulo', 'DD/MM HH24:MI:SS'),
                round((v.duration_seconds / 60)::numeric), v.level);
end $$;

revoke execute on function org.list_stays(text), org.join_stay(text, timestamp, boolean) from public, anon, authenticated;

-- Igual à de permanencias-suspeitas.sql, mais as semanas com união feita ou desfeita
create or replace function public.atualizar_relatorios_revisados()
returns int language plpgsql security definer set search_path = public as $$
declare v_semana date; v_total int := 0;
begin
  for v_semana in
    select w.week_start from public.weekly_reports w
    where exists (select 1 from org.stay_reviews r
                  join org.collector_sites cs on cs.collector_id = r.collector_id
                  join org.sites s on s.id = cs.site_id and s.public_panel
                  where r.reviewed_at > w.generated_at
                    -- a semana seguinte compara com esta
                    and (r.start_utc at time zone 'America/Sao_Paulo')::date between w.week_start - 7 and w.week_end)
       or (w.week_start >= (now() at time zone 'America/Sao_Paulo')::date - 35
           and exists (select 1 from org.stay_rules r join org.sites s on s.id = r.site_id and s.public_panel
                       where r.updated_at > w.generated_at))
       or exists (select 1 from org.stay_joins j
                  join org.collector_sites cs on cs.collector_id = j.collector_id
                  join org.sites s on s.id = cs.site_id and s.public_panel
                  where j.updated_at > w.generated_at
                    and (j.from_utc at time zone 'America/Sao_Paulo')::date <= w.week_end
                    and (j.to_utc at time zone 'America/Sao_Paulo')::date >= w.week_start - 7)
    order by w.week_start
  loop
    perform public.gerar_relatorio_semanal(v_semana);
    v_total := v_total + 1;
  end loop;
  return v_total;
end $$;

commit;

-- Próximo passo: ver as permanências e rodar a união separadamente.
-- select * from org.list_stays('D05');
-- select org.join_stay('D05', '<entrada>');
