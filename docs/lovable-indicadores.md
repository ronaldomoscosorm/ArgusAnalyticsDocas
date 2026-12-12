# Indicadores de eficiência: texto para o Lovable

Antes de colar no Lovable, rode `docs/indicadores-eficiencia.sql` no SQL Editor do projeto Supabase **Docas**.
Ele cria as funções que esta tela chama. Sem ele, a tela mostra o erro 404.

Cole o texto entre as linhas no chat do projeto **Dockside Yard Radar**.

---

Crie uma página nova **Indicadores** na rota `/indicadores`. Adicione o link "Indicadores" ao `navlinks`
de todas as páginas (Painel, Histórico, Linha do tempo e Indicadores). Use o mesmo visual das outras páginas
(classes `page`, `top`, `panel`, `filters`, `tbl`, `badge` e o rodapé "Powered by R&M Tecnologia").

## Regras gerais

- A página só exibe o que o Supabase devolve. **Não calcule** mediana, percentil, ocupação nem Pareto no frontend.
- Em `src/lib/dockLive.ts`, crie uma função `rpc<T>(nome, corpo)` que faz `POST ${SUPABASE_URL}/rest/v1/rpc/${nome}`
  com os cabeçalhos `apikey` e `Content-Type: application/json` e o corpo em JSON. Ela devolve o array de linhas.
  Use a mesma chave pública que já está no arquivo.
- As datas são do calendário de Brasília, no formato `yyyy-MM-dd`, e `p_ate` é inclusivo.
  Reaproveite `todayBR()` de `Historico.tsx`.
- Números no formato brasileiro (vírgula decimal). Minutos acima de 60 aparecem como `1 h 05 min`.
- Sem dados no período: mostre "Sem permanências no período." Em caso de erro: "Não foi possível carregar os indicadores."
- Mostre um aviso discreto no rodapé da página: "Ocupação calculada a partir da primeira permanência registrada de
  cada doca. Períodos com o coletor desligado contam como doca livre."

## Filtros (topo)

- **Período**: botões "Últimos 7 dias" (padrão), "Últimos 30 dias", "Mês atual" e "Personalizado" (dois campos de data).
  O período máximo é de 93 dias. Acima disso, mostre "O período pode ter no máximo 93 dias." e não consulte.
- **Doca**: "Todas" ou uma doca (lista de `v_dock_status`, igual ao Histórico). Esse filtro vale para o mapa de calor
  e para destacar a linha da doca na tabela.

## Seção 1: Indicadores por doca e turno

Chamada: `rpc("kpi_docas", { p_de, p_ate })`. Cada linha tem:

| Campo | Exibir como |
|---|---|
| `doca`, `turno` | Doca, Turno. `"Todas"` e `"Todos"` são as linhas de total |
| `permanencias` | Caminhões |
| `chegadas_por_dia` | Caminhões por dia |
| `mediana_min` | Mediana da permanência |
| `p90_min` | P90 (90% saem em até) |
| `media_min`, `maior_min` | Média, Maior |
| `acima_laranja`, `acima_laranja_pct` | Acima do Laranja (qtd e %) |
| `ocupacao_pct` | Ocupação % |
| `livre_pct` | Tempo livre % |
| `intervalo_mediano_min` | Intervalo entre caminhões (mediana) |
| `em_andamento`, `interrompidas` | Mostrar só no tooltip da linha |

1. **Cartões no topo**, com a linha `doca = "Todas"` e `turno = "Todos"`: Caminhões, Mediana, P90, Ocupação %,
   Tempo livre % e Acima do Laranja %. Cada cartão tem um tooltip curto que explica o indicador.
2. **Tabela por doca**: as linhas com `turno = "Todos"` e a linha "Todas" por último, em negrito.
   - A célula Ocupação % ganha uma barra horizontal proporcional.
   - A célula P90 fica com o fundo da cor do nível que o valor atinge: Amarelo abaixo de 41 min, Laranja de 41 a 55,
     Vermelho de 56 a 70 e Roxo a partir de 71. Use `LEVEL_COLOR`.
3. **Tabela por turno**: as linhas `doca = "Todas"` com `turno` A, B e C, na mesma ordem de colunas.
4. Um botão "Ver doca × turno" abre todas as combinações `doca × turno` numa tabela única.

## Seção 2: Mapa de calor (dia da semana × hora)

Chamada: `rpc("heatmap_docas", { p_de, p_ate, p_doca })`. `p_doca` é `null` para "Todas".
Cada linha tem `dia_semana` (1 = Seg … 7 = Dom), `dia_semana_nome`, `hora` (0 a 23), `dias`, `chegadas`,
`chegadas_por_dia` e `ocupacao_pct`.

- Grade com 7 linhas (Seg a Dom) e 24 colunas (0h a 23h). Combinação ausente: célula cinza-clara, vazia.
- Seletor com duas opções: **Ocupação %** (padrão) ou **Chegadas por dia**.
- Escala de cor sequencial de uma só cor, do claro ao escuro (por exemplo, do azul muito claro ao `#0F2840`).
  Ocupação vai de 0 a 100. Chegadas vai de 0 ao maior valor da grade. Legenda com a escala abaixo da grade.
- Tooltip: "Qua 09h · Ocupação 72,4% · 1,5 chegadas por dia · 4 dias no período".

## Seção 3: Pareto dos excessos (acima do Laranja)

Chamada: `rpc("pareto_excessos", { p_de, p_ate, p_dimensao })`.
`p_dimensao` vem de um seletor: Doca (`doca`, padrão), Turno (`turno`), Dia da semana (`dia_semana`),
Hora de chegada (`hora`) e Doca × turno (`doca_turno`).
Cada linha tem `categoria`, `ocorrencias`, `permanencias`, `ocorrencias_pct`, `horas_excedentes`, `pct`,
`pct_acumulado` e `classe` (A, B ou C). Já vem ordenado.

- **Gráfico de Pareto**: barras com `horas_excedentes` no eixo da esquerda e linha com `pct_acumulado` (0 a 100%)
  no eixo da direita, com uma linha tracejada em 80%. Use o Recharts que já existe no projeto (`ComposedChart`).
  Barras classe A na cor Laranja de `LEVEL_COLOR`, B em cinza-médio, C em cinza-claro.
- Abaixo, tabela com Categoria, Classe, Horas excedentes, % do total, % acumulado e "Ocorrências (x de y, z%)".
- Frase de leitura no topo, montada com os dados: "As categorias de classe A (Turno B, Turno C) concentram 85,6% das
  horas acima do Laranja." Se a lista estiver vazia: "Nenhuma permanência passou do Laranja no período."
- "Horas excedentes" é o tempo que passou de 41 min (2.460 s), somado.

## Seção 4: Relatórios semanais

O banco gera um relatório toda segunda às 06:00 (Brasília), com a semana anterior (segunda a domingo).
Leitura: `rest("weekly_reports?select=week_start,week_end,generated_at&order=week_start.desc&limit=26")` para a lista
e `rest("weekly_reports?select=*&week_start=eq.${semana}")` para abrir um.

- Lista à esquerda: "Semana de 01/12 a 07/12/2026 · gerado em 08/12 06:00". Clicar abre o relatório à direita.
- O campo `data` (JSON) tem:
  - `periodo` `{de, ate}`
  - `kpis`: mesmas linhas de `kpi_docas`
  - `kpis_semana_anterior`: as linhas com `turno = "Todos"` da semana anterior
  - `pareto_doca` e `pareto_turno`: mesmas linhas de `pareto_excessos`
  - `heatmap`: mesmas linhas de `heatmap_docas`
  - `maiores_permanencias`: até 10 itens com `doca`, `entrada_utc`, `saida_utc`, `duracao_min`, `nivel` e `turno`
- O relatório mostra:
  1. Cartões da linha "Todas/Todos", cada um com a variação contra a semana anterior (seta e diferença).
     Para Mediana, P90 e Acima do Laranja, subir é ruim (vermelho). Para Ocupação, só mostre a diferença, sem cor.
  2. Tabela por doca.
  3. Pareto por doca e Pareto por turno (só as tabelas).
  4. Mapa de calor de ocupação, reaproveitando o componente da seção 2.
  5. As 10 maiores permanências, com a cor do nível (`Badge`).
- Botão **Imprimir / salvar PDF** que chama `window.print()`. Crie um CSS `@media print` que esconde filtros,
  navegação e a lista de semanas e deixa o relatório em uma coluna, em fundo branco.
- Se a lista vier vazia: "Nenhum relatório gerado ainda. O primeiro sai na próxima segunda às 06:00."

---
