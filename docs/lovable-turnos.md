# Pesquisa por turno e turma: texto para o Lovable

Antes de colar no Lovable:

1. Rode `docs/turnos-turmas.sql` no SQL Editor do projeto Supabase **Docas**. Ele cria as funções que esta tela chama.
2. Grave a configuração na tela **Turnos e turmas** do Argus Collector. Sem configuração, turno e turma vêm vazios.

Cole o texto entre as linhas no chat do projeto **Dockside Yard Radar**.

---

Crie uma página nova **Turnos** na rota `/turnos`. Adicione o link "Turnos" ao menu de todas as páginas. Use o mesmo visual,
o mesmo seletor de site e a mesma forma de chamar RPC da página **Indicadores** (`rpc<T>(nome, corpo)`).

## Regras gerais

- A página só exibe o que o Supabase devolve. **Não calcule** turno, turma, mediana nem totais no frontend.
- A configuração de turnos e turmas **não é editada aqui**: ela é feita no Argus Collector. Esta página só consulta.
- Datas no formato `yyyy-MM-dd`, do calendário de Brasília; `p_ate` é inclusivo; o período máximo é de 93 dias.
  A data é a **data do turno**: uma entrada às 02:30 do dia 18 pertence ao turno da noite do dia 17.
- Envie sempre `p_site` com o site escolhido, como na página Indicadores.
- Sem dados: "Sem permanências no período." Erro: "Não foi possível carregar a pesquisa."

## Filtros (topo)

- **Período**: "Hoje", "Ontem", "Últimos 7 dias" (padrão) e "Personalizado" (dois campos de data).
- **Hora da entrada**: dois campos de hora opcionais ("de" e "até"). A faixa pode atravessar a meia-noite (de 22:00 até 05:00).
- **Turno** e **Turma**: listas montadas com os valores distintos que `resumo_turnos` devolveu para o período
  (colunas `turno`/`turno_nome` e `turma`), mais a opção "Todos" / "Todas".
- **Doca**: as docas do site, mais "Todas".

## Bloco 1: totais por turno e turma

Chame `resumo_turnos` com `{ p_de, p_ate, p_site, p_doca }` (`p_doca` nulo para todas).

Cada linha: `turno`, `turno_nome`, `turma`, `permanencias`, `concluidas`, `mediana_min`, `media_min`, `maior_min`,
`acima_laranja`, `acima_vermelho`, `acima_roxo`.

- A linha com `turno = "Todos"` é o total geral: mostre em quatro cartões (permanências, mediana, maior, acima do laranja).
- As linhas com `turma = "Todas"` são o total de cada turno; as demais são de cada turma. Mostre numa tabela, com as turmas
  recuadas abaixo do turno.
- Quando as turmas trabalham juntas, a mesma permanência conta para cada uma: a soma das turmas pode passar do total do turno.
  Mostre essa observação abaixo da tabela.

## Bloco 2: permanências

Chame `pesquisa_permanencias` com `{ p_de, p_ate, p_site, p_doca, p_turno, p_turma, p_hora_de, p_hora_ate }`
(os filtros não escolhidos vão como `null`; horas no formato `HH:mm`).

Cada linha: `doca`, `camera`, `entrada`, `saida`, `duracao_seg`, `nivel`, `situacao` (`Open`, `Closed`, `Interrupted`),
`data_turno`, `turno`, `turno_nome`, `turmas` (array).

Tabela com as colunas Doca, Entrada, Saída, Duração, Cor (use o mesmo `badge` de nível das outras páginas), Turno
(`turno_nome` e a `data_turno`) e Turma (`turmas` unidas por " e "; vazio aparece como "—"). `entrada` e `saida` já vêm no
horário de Brasília, sem fuso: mostre como `dd/MM HH:mm`, sem converter. `Open` aparece como "em andamento".

Botão **Exportar CSV** com as linhas exibidas.

---

## Depois de colar

- Confira com uma data em que houve troca de turno: a permanência que entrou às 17:40 e saiu às 18:50 deve aparecer no turno do dia.
- Confira a madrugada: entradas entre 00:00 e 05:59 devem aparecer com a data do turno do dia anterior.
