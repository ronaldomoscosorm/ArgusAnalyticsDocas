-- =====================================================================
-- Meta de caminhões por hora, por mês e turno, para o relatório "Meta x real por hora" do painel.
-- Supabase Docas, rodar inteiro como postgres. Pode ser rodado de novo: não apaga as metas gravadas.
-- Pré-requisitos: separacao-clientes-sites.sql e turnos-turmas.sql já aplicados.
--
-- A meta vale do mês em que foi gravada em diante, até outra ser gravada. Assim, cada mês passado mantém a sua.
--
-- ATENÇÃO: no site do painel aberto, quem abre o painel sem login também altera a meta (mesma regra de ativar e
-- desativar doca). Nos outros sites, só quem tem permissão de editar. Para exigir login também no painel aberto,
-- rode a linha do fim deste arquivo. Desfazer: metas-hora-desfazer.sql
-- =====================================================================
begin;
set local lock_timeout = '5s';

create table if not exists org.hour_goals (
  site_id    uuid not null references org.sites(id) on delete cascade,
  month      date not null check (extract(day from month) = 1),
  shift_code text not null check (length(shift_code) between 1 and 40),
  goal       integer not null check (goal between 0 and 999),
  updated_at timestamptz not null default now(),
  updated_by uuid,
  primary key (site_id, shift_code, month)
);
alter table org.hour_goals enable row level security;
-- Sem acesso direto: leitura e gravação só pelas duas funções abaixo.
revoke all on org.hour_goals from public, anon, authenticated;

create or replace function public.metas_hora(p_site uuid default null, p_mes date default null)
returns table (turno text, meta integer, desde date)
language sql stable security definer set search_path = '' as $$
  select distinct on (g.shift_code) g.shift_code, g.goal, g.month
  from org.hour_goals g
  where g.site_id = any (org.visible_sites())
    and g.site_id = coalesce(p_site, (select s.id from org.sites s where s.public_panel and s.id = any (org.visible_sites()) limit 1))
    and g.month <= coalesce(p_mes, (now() at time zone 'America/Sao_Paulo')::date)
  order by g.shift_code, g.month desc
$$;

-- p_metas: {"DIA": 12, "NOITE": 10}. Grava todos os turnos juntos ou nenhum.
create or replace function public.salvar_metas_hora(p_site uuid, p_mes date, p_metas jsonb)
returns void
language plpgsql security definer set search_path = '' as $$
declare
  v_month  date := date_trunc('month', p_mes)::date;
  v_site   uuid := coalesce(p_site, (select s.id from org.sites s where s.public_panel limit 1));
  v_public boolean;
  v_shift  text;
  v_goal   text;
begin
  select s.public_panel into v_public from org.sites s where s.id = v_site;
  if not found then
    raise exception 'Site não encontrado.' using errcode = 'P0002';
  end if;
  if not v_public and not org.can_edit_site(v_site) then
    raise exception 'Você não tem permissão para alterar as metas deste site.' using errcode = '42501';
  end if;
  if p_mes is null or p_mes not between date '2026-01-01' and (current_date + interval '2 years')::date
     or p_metas is null or jsonb_typeof(p_metas) <> 'object' or p_metas = '{}'::jsonb then
    raise exception 'Informe o mês e a meta de cada turno.' using errcode = '22023';
  end if;
  for v_shift, v_goal in select e.key, e.value from jsonb_each_text(p_metas) e loop
    if v_goal is null or v_goal !~ '^[0-9]{1,3}$' then
      raise exception 'A meta deve ser um número inteiro de 0 a 999.' using errcode = '22023';
    end if;
    if not exists (select 1 from argus.shift_configs c join org.collector_sites cs on cs.collector_id = c.collector_id,
                   lateral jsonb_array_elements(c.config->'shifts') x where cs.site_id = v_site and x->>'code' = v_shift) then
      raise exception 'Turno não configurado neste site.' using errcode = '22023';
    end if;
    insert into org.hour_goals (site_id, month, shift_code, goal, updated_at, updated_by)
    values (v_site, v_month, v_shift, v_goal::integer, now(), auth.uid())
    on conflict (site_id, shift_code, month) do update
      set goal = excluded.goal, updated_at = excluded.updated_at, updated_by = excluded.updated_by;
  end loop;
end $$;

revoke execute on function public.metas_hora(uuid, date), public.salvar_metas_hora(uuid, date, jsonb) from public;
grant execute on function public.metas_hora(uuid, date), public.salvar_metas_hora(uuid, date, jsonb) to anon, authenticated;

notify pgrst, 'reload schema';
commit;

-- Conferência: espera-se le = true, grava = true e tabela_aberta = false
select has_function_privilege('anon', 'public.metas_hora(uuid,date)', 'execute') as le,
       has_function_privilege('anon', 'public.salvar_metas_hora(uuid,date,jsonb)', 'execute') as grava,
       has_table_privilege('anon', 'org.hour_goals', 'select') as tabela_aberta;

-- Só se quiser exigir login para alterar a meta no painel aberto:
-- revoke execute on function public.salvar_metas_hora(uuid, date, jsonb) from anon;
