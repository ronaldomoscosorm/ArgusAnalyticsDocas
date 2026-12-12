# Fase 1 do painel por site: texto para o Lovable

Base: `docs/prd-frontend-clientes-sites.md`, seção 11, fase 1.
Pré-requisito no banco: `separacao-clientes-sites.sql` aplicado no Supabase Docas. Se ainda não estiver aplicado,
a fase 1 continua funcionando como hoje, porque o texto pede esse comportamento quando `v_sites` não existir.

Cole o texto entre as linhas no chat do projeto **Dockside Yard Radar**.

---

Preparar o painel para vários clientes e sites, **sem mudar nada do que o visitante vê hoje**. Ainda não há login,
seletor de site nem página nova: isso fica para a fase 2.

## Regras gerais

- Os dados vêm do Supabase **Docas** (`SUPABASE_URL` em `src/lib/dockLive.ts`), pela mesma função `rest()`. **Não use**
  o banco do Lovable Cloud, não crie tabela nem migração e não altere `drizzle/`.
- O banco já decide quem vê o quê. O visitante recebe só o site do painel aberto. O frontend filtra só para organizar a tela.
- O frontend continua sem calcular indicadores.
- **Compatibilidade obrigatória:** se `v_sites` ou `v_site_collectors` responderem erro (o banco ainda não foi
  atualizado), o painel funciona exatamente como hoje: sem filtro por coletor, com fuso `America/Sao_Paulo` e sem
  aviso de erro na tela.

## 1. Contexto do site (`src/lib/site.ts`, novo)

Ao abrir qualquer página, carregar uma vez e guardar num contexto React (`SiteProvider` + `useSite()`), envolvendo as
rotas em `__root.tsx`:

- `rest("v_sites?select=site_id,site_code,site_name,timezone,client_code,client_name")`. O visitante recebe uma linha.
  Usar a primeira linha. Se vier mais de uma, usar a primeira e registrar um aviso no console: a escolha de site é da fase 2.
- `rest("v_site_collectors?select=site_id,collector_id,machine_name,last_sync_utc,online&site_id=eq.<site_id>")`.

O contexto expõe:

| Campo | Conteúdo |
|---|---|
| `site` | A linha de `v_sites`, ou `null` no modo de compatibilidade |
| `timezone` | `site.timezone`, ou `"America/Sao_Paulo"` |
| `collectorIds` | Lista de `collector_id` do site. Vazia no modo de compatibilidade |
| `collectors` | Linhas de `v_site_collectors`, para o aviso de coletor fora do ar |
| `collectorFilter()` | Devolve `&collector_id=in.(id1,id2)` quando há coletores e `""` no modo de compatibilidade |

Recarregar `v_site_collectors` a cada 30 s, junto com o painel.

## 2. Doca identificada por coletor + código

O mesmo código (D01) pode existir em coletores diferentes. Daqui em diante:

- **Tipos:** adicionar `collector_id: string` a `DockStatusRow` e a `StayRow` em `dockLive.ts`. As views já trazem a coluna.
- **Chave:** criar `dockKey(r) = r.collector_id + ":" + r.dock_code`. Usar essa chave em todo `Map`, `key` de lista e
  agrupamento: `fetchDaySummary`, tabelas do Histórico e opções de doca.
- **Seletores de doca** (Histórico, Linha do tempo, Indicadores):
  - montar a lista a partir de `v_dock_status?select=collector_id,dock_code`;
  - `value` = chave e rótulo = `dock_code`;
  - se o mesmo código aparecer em dois coletores do site, o rótulo vira `D01 · <machine_name>`.
- **Consultas por doca:** usar `collector_id=eq.<id>&dock_code=eq.<código>` em vez de só `dock_code=eq.<código>`:
  - `v_dock_stays` (Histórico e Linha do tempo);
  - `v_occupancy_counts` e `v_camera_thresholds` (Linha do tempo).
- **Painel 3D (`applyLive`):** continua casando a doca da cena pelo código. Considerar só as linhas dos coletores do
  site. Se houver duas linhas com o mesmo código, usar a de `start_utc` mais recente e registrar um aviso no console.

## 3. Filtro pelos coletores do site

Acrescentar `collectorFilter()` a todas as leituras das views de docas:

- `v_dock_status` (painel, listas de docas);
- `v_dock_stays` (painel, Histórico, Linha do tempo, resumos do dia);
- `v_occupancy_counts` e `v_camera_thresholds` (Linha do tempo);
- `v_collectors`.

**Não mudar** nesta fase:
- as RPCs `kpi_docas`, `heatmap_docas` e `pareto_excessos`;
- `weekly_reports`;
- a gravação em `dock_settings`.

## 4. Fuso do site

Trocar todo `"America/Sao_Paulo"` fixo e todo `-03:00` fixo pelo fuso do contexto. Hoje eles estão em:

- `Historico.tsx`: `todayBR`, `dayUtc`;
- `LinhaDoTempo.tsx`: `toLocal`, `fromLocal`, `hhmm`;
- `Indicadores.tsx`: `brTime`;
- `dockLive.ts`: `fetchTodayStats`, `fetchDaySummary`;
- `dockSim.ts`: `br`.

Criar em `src/lib/site.ts` as funções abaixo, que **não** usam deslocamento fixo:
- `todayIn(tz)`: `yyyy-MM-dd` de hoje no fuso;
- `dayStartUtc(day, tz)`: meia-noite do dia no fuso, em UTC ISO, calculada com `Intl.DateTimeFormat` e `timeZoneName: "longOffset"`;
- `toLocalInput(ms, tz)` e `fromLocalInput(v, tz)`: para `<input type="datetime-local">`;
- `fmtDateTime(iso, tz)` e `fmtTime(iso, tz)`: no formato pt-BR de hoje.

Para `America/Sao_Paulo`, o resultado tem de ser idêntico ao atual.

## 5. Aviso de coletor sem comunicação

No topo do Painel, do Histórico, da Linha do tempo e dos Indicadores, para cada coletor do site com `online = false`,
mostrar uma faixa discreta: "Coletor `<machine_name>` sem comunicação desde DD/MM HH:MM. Os dados podem estar desatualizados."

- O horário é `last_sync_utc`, no fuso do site.
- A faixa não aparece no modo de compatibilidade.

## 6. Testes (Vitest)

- `site.test.ts`:
  - `dayStartUtc("2026-12-12", "America/Sao_Paulo")` = `"2026-12-12T03:00:00.000Z"`;
  - num fuso com horário de verão (`America/New_York`, em julho e em dezembro), o resultado acompanha a mudança;
  - `todayIn` e `fmtTime` coincidem com as funções antigas para `America/Sao_Paulo`.
- **Modo de compatibilidade:** com `v_sites` respondendo 404, as consultas saem sem `collector_id=in.(...)` e a tela não mostra erro.
- **Doca repetida:** com duas linhas D01 de coletores diferentes, o Histórico lista as duas, com o nome do coletor no
  rótulo, e as consultas usam o `collector_id` certo.
- **Faixa de coletor:** um coletor com `online = false` mostra a faixa.

## 7. Critério de aceite

Abrir o painel publicado sem login e comparar com a versão atual. Painel, Histórico, Linha do tempo e Indicadores
mostram as mesmas docas, cores, durações, horários e números. A única diferença possível é a faixa de coletor sem
comunicação, quando for o caso.

---
