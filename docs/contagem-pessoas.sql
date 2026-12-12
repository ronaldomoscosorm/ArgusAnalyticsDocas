-- =====================================================================
-- Contagem de pessoas por cruzamento de linha, versão 1
-- Rodar no SQL Editor depois de separacao-clientes-sites.sql.
--
-- Independente das docas: só LÊ argus.metadata_events e grava no esquema people.
-- Nenhum objeto das docas depende daqui. Para desfazer: contagem-pessoas-desfazer.sql
--
-- A câmera envia o total acumulado desde o último zero. Cada linha em crossings guarda
-- a diferença para o total anterior; quantity > 1 = passagens recuperadas de uma falha de
-- coleta, com horário aproximado entre counted_since_utc e crossed_at_utc.
-- =====================================================================

begin;
set local lock_timeout = '5s';

create schema if not exists people;

create table if not exists people.counting_lines (
  id               uuid primary key default gen_random_uuid(),
  collector_id     uuid not null references org.collector_sites (collector_id),
  camera_id        int  not null,
  analytics_device int  not null default 1,
  scenario_key     text not null check (scenario_key <> 'ANY'),
  location_code    text not null check (location_code = upper(location_code) and length(location_code) between 1 and 50),
  direction        text not null check (direction in ('IN', 'OUT')),
  object_class     text default 'human',          -- null = todas as classes
  enabled          boolean not null default true,
  valid_from_utc   timestamptz not null default now(),
  valid_to_utc     timestamptz check (valid_to_utc > valid_from_utc),
  -- Estado do processamento
  last_event_id    bigint not null default 0,
  last_total       bigint,
  last_reset_utc   timestamptz,
  last_count_utc   timestamptz,
  last_run_utc     timestamptz,
  last_error       text
);
-- Uma regra da câmera não pode ser contada duas vezes ao mesmo tempo
create unique index if not exists ux_counting_lines_open
  on people.counting_lines (collector_id, camera_id, analytics_device, scenario_key, coalesce(object_class, '')) where valid_to_utc is null;

create table if not exists people.crossings (
  line_id           uuid not null references people.counting_lines (id) on delete cascade,
  event_id          bigint not null,
  collector_id      uuid not null,
  crossed_at_utc    timestamptz not null,
  counted_since_utc timestamptz not null,
  quantity          int not null check (quantity > 0),
  counter_total     bigint not null,
  counter_reset_utc timestamptz,
  primary key (line_id, event_id)
);
create index if not exists ix_crossings_time on people.crossings (line_id, crossed_at_utc);

create or replace function people.item(p_items jsonb, p_name text)
returns text language sql immutable set search_path = '' as $$
  select i->>'value' from jsonb_array_elements(p_items) i where i->>'name' = p_name limit 1
$$;

-- Lê só os eventos novos, em lotes, por no máximo p_segundos. Erro em uma linha não para as outras.
create or replace function people.process_crossings(p_lote int default 2000, p_segundos int default 10)
returns bigint language plpgsql set search_path = '' as $$
declare
  l people.counting_lines; e record;
  v_fim timestamptz := clock_timestamp() + make_interval(secs => p_segundos);
  v_ate bigint; v_total bigint; v_reset timestamptz; v_delta bigint; v_desde timestamptz;
  v_novas bigint; v_geral bigint := 0;
begin
  if not pg_try_advisory_xact_lock(hashtext('people.process_crossings')) then return 0; end if;

  for l in select * from people.counting_lines where enabled order by last_run_utc nulls first loop
    exit when clock_timestamp() > v_fim;
    v_novas := 0;
    begin
      loop
        select max(b.id) into v_ate from (
          select m.id from argus.metadata_events m
          where m.collector_id = l.collector_id and m.id > l.last_event_id order by m.id limit p_lote) b;
        exit when v_ate is null;

        for e in
          select m.id, m.items, coalesce(m.camera_time_utc, m.received_at_utc) as at_utc
          from argus.metadata_events m
          where m.collector_id = l.collector_id and m.id > l.last_event_id and m.id <= v_ate
            and m.camera_id = l.camera_id and m.scenario_key = l.scenario_key
            and coalesce(m.analytics_device, 1) = l.analytics_device
            and m.analytics_event_type = '' and m.operation <> 'Initialized'
          order by m.id
        loop
          continue when e.at_utc < l.valid_from_utc or e.at_utc >= coalesce(l.valid_to_utc, 'infinity')
                     or people.item(e.items, 'scenarioType') is distinct from 'CrosslineCounting';

          -- Sem nenhum total por classe, a regra conta uma classe só e vale o total geral
          v_total := case
            when l.object_class is null
              or not exists (select 1 from jsonb_array_elements(e.items) i where i->>'name' ~ '^total[A-Z]')
              then people.item(e.items, 'total')
            else people.item(e.items, 'total' || upper(left(l.object_class, 1)) || substr(l.object_class, 2)) end::bigint;
          continue when v_total is null;
          v_reset := people.item(e.items, 'resetTime')::timestamptz;

          if l.last_total is null then
            -- Só um contador zerado depois do início da validade pertence inteiro à linha
            if v_reset >= l.valid_from_utc then
              v_delta := v_total; v_desde := v_reset;
            else
              v_delta := case when l.object_class is null or people.item(e.items, 'reason') is not distinct from l.object_class
                              then least(v_total, 1) else 0 end;
              v_desde := e.at_utc;
            end if;
          elsif (case when v_reset is not null and l.last_reset_utc is not null then v_reset > l.last_reset_utc
                     else v_total < l.last_total end) then
            v_delta := v_total; v_desde := coalesce(v_reset, l.last_count_utc);
          elsif v_reset < l.last_reset_utc or v_total <= l.last_total then
            continue;
          else
            v_delta := v_total - l.last_total; v_desde := l.last_count_utc;
          end if;

          l.last_total := v_total; l.last_reset_utc := v_reset; l.last_count_utc := e.at_utc;
          if v_delta > 0 then
            insert into people.crossings (line_id, event_id, collector_id, crossed_at_utc, counted_since_utc, quantity, counter_total, counter_reset_utc)
            values (l.id, e.id, l.collector_id, e.at_utc, case when v_delta = 1 then e.at_utc else least(v_desde, e.at_utc) end, v_delta, v_total, v_reset)
            on conflict do nothing;
            v_novas := v_novas + 1;
          end if;
        end loop;

        l.last_event_id := v_ate;
        exit when clock_timestamp() > v_fim;
      end loop;

      update people.counting_lines c
      set last_event_id = l.last_event_id, last_total = l.last_total, last_reset_utc = l.last_reset_utc,
          last_count_utc = l.last_count_utc, last_run_utc = clock_timestamp(), last_error = null
      where c.id = l.id;
      v_geral := v_geral + v_novas;
    exception when others then
      update people.counting_lines c set last_run_utc = clock_timestamp(), last_error = left(sqlerrm, 500) where c.id = l.id;
    end;
  end loop;
  return v_geral;
end $$;

-- ---------------------------------------------------------------------
-- Leitura: só usuários com acesso ao site. Sem acesso anônimo.
-- ---------------------------------------------------------------------
alter table people.counting_lines enable row level security;
alter table people.crossings      enable row level security;
revoke all on all tables in schema people from anon, authenticated;
revoke execute on all functions in schema people from public, anon, authenticated;
grant usage on schema people to authenticated;
grant select on people.counting_lines, people.crossings to authenticated;

drop policy if exists counting_lines_read on people.counting_lines;
create policy counting_lines_read on people.counting_lines for select to authenticated
  using (collector_id = any ((select org.visible_collectors())::uuid[]));
drop policy if exists crossings_read on people.crossings;
create policy crossings_read on people.crossings for select to authenticated
  using (collector_id = any ((select org.visible_collectors())::uuid[]));

-- Entradas e saídas por local e hora (hora no fuso do site)
create or replace view public.v_people_hourly with (security_invoker = true) as
select st.id as site_id, l.location_code,
       date_trunc('hour', x.crossed_at_utc at time zone st.timezone) as hour_local,
       coalesce(sum(x.quantity) filter (where l.direction = 'IN'), 0)  as entradas,
       coalesce(sum(x.quantity) filter (where l.direction = 'OUT'), 0) as saidas,
       coalesce(sum(x.quantity) filter (where x.quantity > 1), 0)      as horario_aproximado
from people.crossings x
join people.counting_lines l on l.id = x.line_id
join org.collector_sites cs on cs.collector_id = x.collector_id
join org.sites st on st.id = cs.site_id
group by 1, 2, 3;

-- Dia atual. O saldo é entradas menos saídas, não a lotação exata.
create or replace view public.v_people_today with (security_invoker = true) as
select st.id as site_id, l.location_code,
       coalesce(sum(x.quantity) filter (where l.direction = 'IN'), 0)  as entradas,
       coalesce(sum(x.quantity) filter (where l.direction = 'OUT'), 0) as saidas,
       coalesce(sum(case l.direction when 'IN' then x.quantity else -x.quantity end), 0) as saldo,
       max(x.crossed_at_utc) as ultima_passagem_utc
from people.counting_lines l
join org.collector_sites cs on cs.collector_id = l.collector_id
join org.sites st on st.id = cs.site_id
left join people.crossings x on x.line_id = l.id
     and x.crossed_at_utc >= date_trunc('day', now() at time zone st.timezone) at time zone st.timezone
where l.enabled and l.valid_to_utc is null
group by 1, 2;

revoke all on public.v_people_hourly, public.v_people_today from anon, authenticated;
grant select on public.v_people_hourly, public.v_people_today to authenticated;

notify pgrst, 'reload schema';
commit;

-- Agenda a cada minuto, com limite de 20 s por execução
do $$
begin
  if not exists (select 1 from pg_extension where extname = 'pg_cron') then
    raise notice 'pg_cron inativo: ative em Database > Extensions e rode este bloco de novo.';
    return;
  end if;
  perform cron.schedule('argus-contagem-pessoas', '* * * * *',
                        'set statement_timeout = ''20s''; select people.process_crossings();');
end $$;

-- Cadastro das linhas (ajuste e rode separadamente; o coletor já deve ter site):
--   insert into people.counting_lines (collector_id, camera_id, scenario_key, location_code, direction)
--   values ('<collector_id>', 1, '1', 'PORTARIA', 'IN'),
--          ('<collector_id>', 1, '2', 'PORTARIA', 'OUT');
-- Para contar também eventos já recebidos, informe valid_from_utc no passado.
-- Conferir: select location_code, direction, last_run_utc, last_error from people.counting_lines;
