# Integração Lovable × Supabase (réplica do Coletor AXIS)

Guia para um projeto Lovable ler os dados que o **Coletor de Metadados AXIS** grava no Supabase (projeto **Docas**, `https://hzewajffirtjmoanyfiy.supabase.co`).

O coletor é o único que escreve. O Lovable só lê, através de **views no esquema `public`**, com usuário autenticado.

---

> **Atenção:** não rode o SQL deste arquivo de novo depois de `separacao-clientes-sites.sql`: recriaria o acesso a todos os clientes.

## 1. Como os dados estão organizados

O coletor replica no esquema **`argus`** a cada 30 s. Esse esquema não aparece na API REST do Supabase e tem RLS ligado sem políticas, então ninguém de fora lê nada até este guia ser aplicado.

| Tabela `argus.*` | Conteúdo |
|---|---|
| `collectors` | Máquinas com o coletor instalado e o último sincronismo (`last_sync_utc`) |
| `cameras` | Câmeras cadastradas |
| `dock_mappings` | Vínculo cenário da câmera → doca (ex.: cenários 1–5 → `D01`) |
| `capture_sessions` | Coletas e seus contadores |
| `metadata_events` | Eventos ONVIF normalizados; `items` é um jsonb `[{group, ordinal, name, value, element}]` |
| `dock_stays` | Permanências calculadas por doca: fonte oficial de ocupação e cor |
| `dock_notifications` | Alertas por nível (o e-mail está desligado por enquanto) |

Todas as chaves incluem `collector_id` (uuid). Datas são `timestamptz` em UTC; exiba em `America/Sao_Paulo`.

**Regras de negócio que a tela deve respeitar:**
- A cor da doca vem de `dock_stays`, **não** dos eventos `Threshold` da câmera, que reiniciam a cada queda de detecção de 1 s.
- `ScenarioANY` (`scenario_key = 'ANY'`) é um agregado e não representa uma doca.
- Não deduza doca pelo número do cenário. Use sempre `dock_mappings`.
- Uma ocupação só vira permanência depois de 60 s. Quedas de até 30 s não encerram a permanência.
- Faixas de nível pelo tempo total: **Amarelo ≥ 30 s**, **Laranja ≥ 2460 s (41 min)**, **Vermelho ≥ 3360 s (56 min)**, **Roxo ≥ 4260 s (71 min)**.
- `end_status`: `Open` = ocupada agora; `Closed` = doca liberada (vazia por mais de 30 s); `Interrupted` = os dados pararam de chegar.

---

## 2. Script SQL (rodar uma vez no SQL Editor do projeto Docas)

O script é idempotente e pode ser rodado de novo. Ele não altera as tabelas do coletor. Ele:
- dá leitura ao papel `authenticated`;
- cria as views em `public`, com `security_invoker` para respeitar o RLS;
- não expõe e-mails de destinatários, IPs das câmeras nem mensagens de erro.

```sql
-- Leitura para usuários autenticados
grant usage on schema argus to authenticated;
grant select on argus.collectors, argus.cameras, argus.dock_mappings,
               argus.metadata_events, argus.dock_stays, argus.dock_notifications
      to authenticated;

do $$
declare t text;
begin
  foreach t in array array['collectors','cameras','dock_mappings','metadata_events','dock_stays','dock_notifications'] loop
    execute format('drop policy if exists lovable_read on argus.%I', t);
    execute format('create policy lovable_read on argus.%I for select to authenticated using (true)', t);
  end loop;
end $$;

-- Ativação das docas, gravada pelo painel (sem registro = ativa)
create table if not exists public.dock_settings (
    dock_code text primary key check (dock_code = upper(dock_code) and length(dock_code) between 1 and 50),
    enabled boolean not null default true,
    updated_at_utc timestamptz not null default now());
alter table public.dock_settings enable row level security;

create or replace function public.dock_settings_touch() returns trigger language plpgsql
set search_path = '' as $$
begin
  new.dock_code := upper(trim(new.dock_code));
  new.updated_at_utc := now();
  return new;
end $$;
drop trigger if exists dock_settings_touch on public.dock_settings;
create trigger dock_settings_touch before insert or update on public.dock_settings
  for each row execute function public.dock_settings_touch();

grant select, insert, update on public.dock_settings to authenticated;
drop policy if exists dock_settings_read on public.dock_settings;
drop policy if exists dock_settings_insert on public.dock_settings;
drop policy if exists dock_settings_update on public.dock_settings;
create policy dock_settings_read on public.dock_settings for select to authenticated using (true);
create policy dock_settings_insert on public.dock_settings for insert to authenticated with check (true);
create policy dock_settings_update on public.dock_settings for update to authenticated using (true) with check (true);

-- Saúde dos coletores
create or replace view public.v_collectors with (security_invoker = true) as
select id as collector_id,
       machine_name,
       app_version,
       last_sync_utc,
       last_sync_utc > now() - interval '2 minutes' as online
from argus.collectors;

-- Situação atual de cada doca com vínculo vigente, ativa ou não
drop view if exists public.v_dock_status;
create view public.v_dock_status with (security_invoker = true) as
with last_stay as (
  select distinct on (s.collector_id, upper(s.dock_code)) s.*
  from argus.dock_stays s
  order by s.collector_id, upper(s.dock_code), s.start_utc desc
), calc as (
  select dm.collector_id,
         dm.dock_code,
         en.enabled,
         l.camera_id,
         l.start_utc,
         l.end_utc,
         l.end_status,
         l.level,
         l.drops_merged,
         l.longest_drop_seconds,
         l.updated_at_utc,
         c.name as camera_name,
         co.last_sync_utc > now() - interval '2 minutes' as collector_online,
         case when l.end_status = 'Open'
              then extract(epoch from now() - l.start_utc)
              else l.duration_seconds end as live_seconds
  from (select distinct m.collector_id, upper(m.dock_code) as dock_code
        from argus.dock_mappings m
        where m.valid_from_utc <= now() and (m.valid_to_utc is null or m.valid_to_utc > now())) dm
  cross join lateral (select coalesce((select ds.enabled from public.dock_settings ds where ds.dock_code = dm.dock_code), true) as enabled) en
  join argus.collectors co on co.id = dm.collector_id
  left join last_stay l on l.collector_id = dm.collector_id and upper(l.dock_code) = dm.dock_code
  left join argus.cameras c on c.collector_id = l.collector_id and c.id = l.camera_id
)
select collector_id,
       camera_id,
       camera_name,
       dock_code,
       enabled,
       case when not enabled then 'Desativada'
            when not collector_online or end_status = 'Interrupted' then 'Sem dados'
            when end_status = 'Open' then 'Ocupada'
            else 'Livre' end as status,
       case when not enabled then null
            when end_status = 'Open' and collector_online then
              case when live_seconds >= 4260 then 'Roxo'
                   when live_seconds >= 3360 then 'Vermelho'
                   when live_seconds >= 2460 then 'Laranja'
                   when live_seconds >= 30   then 'Amarelo' end
            else 'Verde' end as current_level,
       start_utc,
       case when end_status = 'Open' then null else end_utc end as end_utc,
       round(live_seconds)::int as duration_seconds,
       level as last_computed_level,
       end_status,
       drops_merged,
       longest_drop_seconds,
       updated_at_utc
from calc;

-- Histórico de permanências
create or replace view public.v_dock_stays with (security_invoker = true) as
select s.collector_id,
       s.camera_id,
       c.name as camera_name,
       s.dock_code,
       s.start_utc,
       s.end_utc,
       round(s.duration_seconds)::int as duration_seconds,
       s.level,
       s.end_status,
       s.start_uncertain,
       s.drops_merged,
       s.longest_drop_seconds,
       s.gap_tolerance_seconds,
       s.minimum_duration_seconds,
       s.updated_at_utc
from argus.dock_stays s
left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id;

-- Contagens por cenário (0/1 caminhão), já com a doca do vínculo
create or replace view public.v_occupancy_counts with (security_invoker = true) as
select e.collector_id,
       e.camera_id,
       e.id as event_id,
       e.camera_time_utc,
       e.scenario_key,
       m.dock_code,
       (select i->>'value' from jsonb_array_elements(e.items) i where i->>'name' = 'scenario' limit 1) as scenario_name,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'truck' limit 1) as truck,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'total' limit 1) as total
from argus.metadata_events e
left join argus.dock_mappings m
       on m.collector_id = e.collector_id and m.camera_id = e.camera_id and m.scenario_key = e.scenario_key
      and e.camera_time_utc >= m.valid_from_utc
      and (m.valid_to_utc is null or e.camera_time_utc < m.valid_to_utc)
where e.analytics_event_type = '' and e.scenario_key <> 'ANY';

-- Disparos das regras de tempo da câmera (apenas referência)
create or replace view public.v_camera_thresholds with (security_invoker = true) as
select e.collector_id,
       e.camera_id,
       e.id as event_id,
       e.camera_time_utc,
       e.scenario_key,
       m.dock_code,
       (select (i->>'value')::int from jsonb_array_elements(e.items) i where i->>'name' = 'active' limit 1) = 1 as active
from argus.metadata_events e
left join argus.dock_mappings m
       on m.collector_id = e.collector_id and m.camera_id = e.camera_id and m.scenario_key = e.scenario_key
      and e.camera_time_utc >= m.valid_from_utc
      and (m.valid_to_utc is null or e.camera_time_utc < m.valid_to_utc)
where e.analytics_event_type = 'Threshold' and e.scenario_key <> 'ANY';

-- Alertas por nível (sem destinatários nem erros)
create or replace view public.v_dock_alerts with (security_invoker = true) as
select collector_id,
       id as alert_id,
       camera_id,
       dock_code,
       stay_start_utc,
       level,
       reached_level,
       triggered_at_utc,
       round(duration_seconds)::int as duration_seconds,
       status
from argus.dock_notifications;

grant select on public.v_collectors, public.v_dock_status, public.v_dock_stays,
               public.v_occupancy_counts, public.v_camera_thresholds, public.v_dock_alerts
      to authenticated;
revoke all on public.v_collectors, public.v_dock_status, public.v_dock_stays,
              public.v_occupancy_counts, public.v_camera_thresholds, public.v_dock_alerts
      from anon;
```

Para conferir, ainda no SQL Editor:

```sql
select * from public.v_dock_status;
select * from public.v_dock_stays order by start_utc desc limit 10;
```

> Para liberar leitura sem login (painel em TV, por exemplo), troque `to authenticated` por `to anon, authenticated` nas políticas e nos `grant`. Assim qualquer pessoa com a URL do app vê os dados.

---

## 3. Conectar o projeto Lovable

1. No Lovable, abra o projeto → **Integrations → Supabase → Connect**. Escolha a organização **RMTecho** e o projeto **Docas**.
   - Se o projeto usa **Lovable Cloud** (banco próprio do Lovable), ele não troca de banco. Nesse caso, crie o cliente manualmente com a URL e a **anon / publishable key** (Supabase → Project Settings → API).
   - A **service_role key** e a senha do banco **nunca** vão para o Lovable.
2. Em **Authentication → Users** do Supabase, crie os usuários que vão acessar, ou habilite o cadastro por e-mail.
3. Peça ao Lovable para regenerar os tipos do Supabase. As views `v_*` aparecem em `Database['public']['Views']`.

---

## 4. Prompt para colar no Lovable

```text
Conecte o app ao Supabase do projeto Docas e use somente as views abaixo do esquema public (somente leitura, nunca escreva nelas). Exija login com Supabase Auth (e-mail/senha) antes de qualquer tela.

Views:
- v_dock_status: uma linha por doca (dock_code) com enabled, status ('Ocupada' | 'Livre' | 'Sem dados' | 'Desativada'), current_level ('Verde' | 'Amarelo' | 'Laranja' | 'Vermelho' | 'Roxo'), start_utc, duration_seconds, drops_merged.
- v_dock_stays: histórico de permanências (start_utc, end_utc, duration_seconds, level, end_status 'Open' | 'Closed' | 'Interrupted').
- v_occupancy_counts: contagens por cenário (camera_time_utc, scenario_key, scenario_name, dock_code, truck 0/1).
- v_camera_thresholds: disparos das regras de tempo da câmera (camera_time_utc, scenario_key, active). Apenas referência; não usar para definir a cor.
- v_dock_alerts: alertas por nível.
- v_collectors: machine_name, last_sync_utc, online.

Tabela gravável (a única):
- dock_settings (dock_code, enabled, updated_at_utc): ativação das docas. Sem registro, a doca é ativa. Para ativar/desativar, faça upsert com { dock_code, enabled } (onConflict: 'dock_code'); o banco preenche updated_at_utc e põe o código em maiúsculas.

Telas:
1. Painel de docas: um card por dock_code de v_dock_status, com a cor de current_level (Verde #16a34a, Amarelo #facc15, Laranja #f97316, Vermelho #dc2626, Roxo #7e22ce, Sem dados cinza; Desativada em cinza claro, com o card esmaecido e no fim da lista), status, hora de entrada e tempo decorrido (hh:mm:ss, contando no cliente a partir de start_utc quando status = 'Ocupada'). Atualizar a cada 30 s com React Query (refetchInterval: 30000). Mostrar um aviso no topo quando algum coletor de v_collectors estiver com online = false. Cada card tem um botão Ativar/Desativar que grava em dock_settings, pede confirmação antes de desativar e atualiza a lista em seguida.
2. Histórico: tabela de v_dock_stays com filtros de doca e período (padrão: hoje), ordenada por start_utc desc, com duração formatada e total de permanências e tempo médio no período.
3. Linha do tempo: para uma doca e um período de até 24 h, gráfico em degrau de truck (0/1) a partir de v_occupancy_counts, filtrando por dock_code e camera_time_utc, com as permanências de v_dock_stays como faixas coloridas por level.

Regras:
- Datas chegam em UTC; exibir sempre em America/Sao_Paulo, formato dd/MM/yyyy HH:mm:ss.
- Sempre filtrar por período nas views de eventos (v_occupancy_counts, v_camera_thresholds) e paginar (.range); nunca carregar tudo.
- Não deduzir doca pelo número do cenário; usar dock_code das views.
- Textos da interface em português do Brasil.
```

---

## 5. Observações

- **Atualização:** o coletor envia a cada 30 s. Permanências abertas são recalculadas nesse ciclo, e a `v_dock_status` calcula a duração e o nível ao vivo. Por isso o painel deve fazer polling de 30 s. Realtime não funciona sobre views.
- **Volume:** cerca de 100 mil eventos por dia em `metadata_events`. As views de eventos usam os índices `(collector_id, camera_id, camera_time_utc)` e `(collector_id, scenario_key, camera_time_utc)`; filtre sempre por `camera_time_utc`.
- **Doca sem permanência:** uma doca vinculada que ainda não teve ocupação aparece em `v_dock_status` como `Livre`, sem horário.
- **Ativar/desativar:** é só do painel. O estado fica em `public.dock_settings`, e a doca desativada aparece como `Desativada`. O coletor continua gravando eventos e permanências dela normalmente e não lê essa tabela. Funciona com o coletor 1.0.9.
- **Docas listadas:** as que têm vínculo vigente em `dock_mappings`. Para uma doca nova aparecer, vincule o cenário no coletor.
- **Sem login:** na variante `anon`, qualquer pessoa com a URL do painel pode ativar e desativar docas.
- **Vários coletores:** se houver mais de uma máquina, filtre ou agrupe por `collector_id`.
