# Painel de Docas: especificação do frontend (Lovable)

Frontend React que lê do Supabase (projeto **Docas**) os dados gravados pelo **Coletor de Metadados AXIS** e permite ativar e desativar docas.

O frontend não calcula ocupação nem cor. Ele só exibe o que as views entregam e grava a ativação das docas.

> **Pré-requisito:** o script `docs/lovable-supabase-anon.sql` já rodou no SQL Editor do projeto Docas. Ele cria as views e a tabela `dock_settings`, libera leitura sem login e roda `notify pgrst, 'reload schema'`.

---

## 1. Conexão

| Item | Valor |
|---|---|
| URL | `https://hzewajffirtjmoanyfiy.supabase.co` |
| Chave | **anon / publishable key** (Supabase → Project Settings → API) |
| Login | Não exigido: o painel abre direto |
| Esquema | `public` (apenas as views `v_*` e a tabela `dock_settings`) |

- Nunca use a `service_role` key nem a senha do banco no frontend.
- Não acesse o esquema `argus` diretamente: ele não é exposto pela API.
- Regenere os tipos do Supabase. As views aparecem em `Database['public']['Views']` e a tabela em `Database['public']['Tables']`.

```ts
import { createClient } from "@supabase/supabase-js";
import type { Database } from "@/integrations/supabase/types";

export const supabase = createClient<Database>(
  "https://hzewajffirtjmoanyfiy.supabase.co",
  import.meta.env.VITE_SUPABASE_ANON_KEY,
);
```

---

## 2. Dados

Todas as datas chegam em **UTC** (`timestamptz`). Exiba sempre em **America/Sao_Paulo**, no formato `dd/MM/yyyy HH:mm:ss`.

### 2.1 `v_dock_status`: situação atual (somente leitura)

Uma linha por doca com vínculo vigente no coletor, ativa ou não.

| Coluna | Tipo | Significado |
|---|---|---|
| `dock_code` | text | Código da doca, em maiúsculas (`D01`) |
| `enabled` | boolean | `false` = desativada no painel |
| `status` | text | `Ocupada` \| `Livre` \| `Sem dados` \| `Desativada` |
| `current_level` | text \| null | `Verde` \| `Amarelo` \| `Laranja` \| `Vermelho` \| `Roxo`; `null` quando desativada |
| `start_utc` | timestamptz \| null | Entrada da permanência atual ou da última; `null` se a doca nunca teve ocupação |
| `end_utc` | timestamptz \| null | Saída; `null` enquanto ocupada |
| `duration_seconds` | int \| null | Duração; quando ocupada, é calculada no momento da consulta |
| `camera_id`, `camera_name` | int, text | Câmera da última permanência |
| `last_computed_level` | text \| null | Nível gravado pelo coletor no último ciclo |
| `end_status` | text \| null | `Open` \| `Closed` \| `Interrupted` |
| `drops_merged` | int \| null | Quedas de detecção (até 30 s) absorvidas na permanência |
| `longest_drop_seconds` | float \| null | Maior queda absorvida |
| `updated_at_utc` | timestamptz \| null | Último recálculo pelo coletor |
| `collector_id` | uuid | Coletor de origem |

Como `status` é definido:
- `Desativada`: `dock_settings.enabled = false`; vale antes de qualquer outra regra.
- `Sem dados`: o coletor está sem sincronizar há mais de 2 min, ou os dados da câmera pararam de chegar.
- `Ocupada`: há uma permanência aberta.
- `Livre`: a última permanência foi encerrada, ou a doca nunca teve ocupação.

### 2.2 `dock_settings`: ativação das docas (a única tabela gravável)

| Coluna | Tipo | Observação |
|---|---|---|
| `dock_code` | text (PK) | O banco converte para maiúsculas e remove espaços |
| `enabled` | boolean | Padrão `true` |
| `updated_at_utc` | timestamptz | Preenchido pelo banco a cada gravação |

- Sem registro, a doca é **ativa**.
- O frontend pode incluir e alterar registros, mas **não excluir**: o banco recusa.
- Desativar afeta só o painel. O coletor continua gravando eventos e permanências da doca normalmente.

```ts
await supabase
  .from("dock_settings")
  .upsert({ dock_code: dockCode, enabled }, { onConflict: "dock_code" });
```

### 2.3 `v_dock_stays`: histórico de permanências (somente leitura)

| Coluna | Tipo | Significado |
|---|---|---|
| `dock_code` | text | Doca |
| `start_utc` / `end_utc` | timestamptz | Entrada e saída (em uma permanência aberta, `end_utc` = último dado recebido) |
| `duration_seconds` | int | Duração |
| `level` | text \| null | Maior nível atingido |
| `end_status` | text | `Open` (em andamento) \| `Closed` (doca liberada) \| `Interrupted` (dados pararam de chegar) |
| `start_uncertain` | boolean | Entrada pode ter sido antes do início da coleta |
| `drops_merged`, `longest_drop_seconds` | int, float | Quedas de detecção absorvidas |
| `gap_tolerance_seconds`, `minimum_duration_seconds` | int | Parâmetros do cálculo (30 e 60) |
| `camera_id`, `camera_name`, `collector_id`, `updated_at_utc` | | Origem e recálculo |

### 2.4 `v_occupancy_counts`: contagens por cenário (somente leitura)

Uma linha por mudança de contagem enviada pela câmera, cerca de 100 mil por dia. **Sempre filtre por período e pagine.**

| Coluna | Tipo | Significado |
|---|---|---|
| `camera_time_utc` | timestamptz | Horário do evento na câmera |
| `dock_code` | text \| null | Doca do vínculo vigente no horário; `null` = cenário sem vínculo |
| `scenario_key` | text | Cenário (`1`..`n`) |
| `scenario_name` | text | Nome na câmera (ex.: `Amarelo Fixo`) |
| `truck` / `total` | int | 0 ou 1 |
| `event_id`, `camera_id`, `collector_id` | | Identificação |

### 2.5 `v_camera_thresholds`: disparos das regras de tempo da câmera (somente leitura)

`camera_time_utc`, `dock_code`, `scenario_key`, `active` (boolean). Use **só como referência**: a câmera reinicia o relógio a cada queda de detecção de 1 s, então esses disparos não definem a cor da doca.

### 2.6 `v_dock_alerts`: alertas por nível (somente leitura)

`alert_id`, `dock_code`, `stay_start_utc`, `level` (`Amarelo`..`Roxo` ou `Livre` = liberação), `reached_level`, `triggered_at_utc`, `duration_seconds`, `status` (`Pending` \| `Sent` \| `Failed` \| `NoRecipients`). O envio de e-mail está desligado por enquanto, então a lista pode vir vazia.

### 2.7 `v_collectors`: saúde dos coletores (somente leitura)

`collector_id`, `machine_name`, `app_version`, `last_sync_utc`, `online` (boolean; `false` se não sincroniza há mais de 2 min).

---

## 3. Regras de negócio

- A cor da doca vem **sempre** de `current_level` (painel) ou `level` (histórico). Nunca calcule a cor a partir de `v_camera_thresholds`.
- Faixas pelo tempo total da permanência, só para legenda e contagem no cliente:

  | Nível | A partir de | Cor |
  |---|---|---|
  | Verde | doca livre | `#16a34a` |
  | Amarelo | 30 s | `#facc15` |
  | Laranja | 2460 s (41 min) | `#f97316` |
  | Vermelho | 3360 s (56 min) | `#dc2626` |
  | Roxo | 4260 s (71 min) | `#7e22ce` |
  | Sem dados | — | cinza `#9ca3af` |
  | Desativada | — | cinza claro `#e5e7eb`, card esmaecido |

- Quedas de detecção de até 30 s não encerram a permanência, e uma ocupação só é registrada depois de 60 s. Esse cálculo é do coletor; o frontend não refaz.
- Não deduza a doca pelo número do cenário. Use `dock_code`.
- `ScenarioANY` não aparece nas views, e o frontend não deve tratá-lo como doca.
- Textos da interface em português do Brasil.

---

## 4. Telas

### 4.1 Painel de docas (tela inicial)

- Um card por linha de `v_dock_status`. Ordem: docas ativas por `dock_code`, depois as desativadas.
- Conteúdo do card:
  - código da doca em destaque;
  - faixa ou fundo na cor de `current_level`;
  - `status`;
  - hora de entrada (`start_utc`);
  - tempo decorrido em `hh:mm:ss`.
- Quando `status = 'Ocupada'`, o tempo conta no cliente a cada segundo a partir de `start_utc`, e a cor sobe de faixa no cliente se o tempo passar do limite antes do próximo polling.
- `Livre` mostra "Livre desde" com `end_utc` (ou "Sem ocupação registrada" se `start_utc` for `null`).
- `Sem dados` usa cinza, com o texto "Sem dados da câmera".
- `Desativada` usa card esmaecido, sem cor de nível e sem tempo, com o texto "Doca desativada".
- **Botão Ativar/Desativar** em cada card:
  - pede confirmação antes de desativar ("A doca D01 deixará de ser exibida como ativa no painel. Os dados continuam sendo coletados.");
  - grava com o upsert da seção 2.2;
  - em seguida invalida a consulta de `v_dock_status`;
  - em caso de erro, mostra um toast e mantém o estado anterior.
- **Aviso no topo** quando algum item de `v_collectors` tiver `online = false`: "Coletor {machine_name} sem sincronizar desde {last_sync_utc}".
- Legenda das cores no rodapé.

### 4.2 Histórico

- Tabela de `v_dock_stays` com filtros:
  - doca: todas ou uma;
  - período: padrão hoje, limite 31 dias.
- Ordem: `start_utc` decrescente; 50 linhas por página.
- Colunas:
  - doca;
  - entrada;
  - saída ("em andamento" quando `end_status = 'Open'`);
  - duração;
  - nível, como badge colorido;
  - situação: Liberada, Em andamento ou Interrompida;
  - quedas absorvidas.
- Resumo do período: quantidade de permanências, tempo médio, maior permanência e contagem por nível.

### 4.3 Linha do tempo

- Seleção de uma doca e de um período de até 24 h (padrão: últimas 2 h).
- Gráfico em degrau de `truck` (0/1) por `camera_time_utc`, a partir de `v_occupancy_counts`, com uma série por `scenario_key`.
- Faixas de fundo com as permanências de `v_dock_stays`, coloridas por `level`.
- Marcadores opcionais com os disparos de `v_camera_thresholds` em que `active = true`, com o rótulo "regra da câmera".

---

## 5. Consultas

Use React Query com `refetchInterval: 30000` no painel, o mesmo intervalo da réplica. Realtime não funciona sobre views.

```ts
// Painel
const { data } = await supabase.from("v_dock_status").select("*").order("dock_code");

// Coletores
const { data: collectors } = await supabase.from("v_collectors").select("*");

// Histórico (período em UTC; converter a partir do horário de Brasília)
const { data: stays, count } = await supabase
  .from("v_dock_stays")
  .select("*", { count: "exact" })
  .eq("dock_code", dockCode)
  .gte("start_utc", fromUtc)
  .lt("start_utc", toUtc)
  .order("start_utc", { ascending: false })
  .range(page * 50, page * 50 + 49);

// Linha do tempo (sempre com período; a API devolve no máximo 1000 linhas por chamada, então pagine com range até esgotar)
const { data: counts } = await supabase
  .from("v_occupancy_counts")
  .select("camera_time_utc, scenario_key, scenario_name, truck")
  .eq("dock_code", dockCode)
  .gte("camera_time_utc", fromUtc)
  .lt("camera_time_utc", toUtc)
  .order("camera_time_utc")
  .range(offset, offset + 999);

// Ativar / desativar
await supabase.from("dock_settings").upsert({ dock_code: dockCode, enabled }, { onConflict: "dock_code" });
```

---

## 6. Critérios de aceite

- [ ] O painel abre sem login e lista as docas de `v_dock_status`. A D01 aparece com status e cor iguais aos da view.
- [ ] O tempo de uma doca ocupada conta a cada segundo, e os dados se atualizam a cada 30 s.
- [ ] Desativar a D01 pede confirmação, grava em `dock_settings` e, depois do recarregamento, a D01 aparece como `Desativada`, esmaecida e no fim da lista.
- [ ] Ativar de novo a D01 volta a mostrar status e cor reais.
- [ ] Com o coletor parado por mais de 2 min, aparece o aviso no topo e as docas ficam como `Sem dados`.
- [ ] O histórico filtra por doca e período e pagina.
- [ ] Todas as datas aparecem no horário de Brasília.
- [ ] Nenhuma tela usa `v_camera_thresholds` para definir cor.
- [ ] Nenhuma chave além da anon/publishable aparece no código.
