# PRD: Painel Doca Inteligente com clientes, sites, login e contagem de pessoas

| | |
|---|---|
| Produto | Painel Lovable "Dockside Yard Radar" (Argus - Doca) |
| Versão | 1.0 (rascunho), dezembro de 2026 |
| Responsável | Ronaldo Moscoso (R&M Tecnologia) |
| Base | `docs/separacao-clientes-sites.sql`, `docs/contagem-pessoas.sql`, `docs/acesso-coletor-restrito.sql` |

## 1. Objetivo

Hoje o painel mostra um único site, aberto sem login. O banco passou a separar os dados por **cliente → site →
coletor** e ganhou a **contagem de pessoas** por cruzamento de linha. Este PRD descreve como o painel deve mudar para:

1. continuar mostrando, sem login, o site marcado como painel aberto, **sem nenhuma mudança visível** para quem usa hoje;
2. permitir **login** de usuários cadastrados, que passam a ver só os sites a que têm acesso;
3. permitir **escolher o site** quando o usuário tem mais de um;
4. exibir a **contagem de pessoas** (entradas, saídas e saldo por local) para usuários logados.

## 2. Contexto

- O painel é só leitura, com uma exceção: ativar e desativar docas.
- **Os indicadores são calculados no banco.** O frontend não calcula mediana, percentil, ocupação, Pareto nem
  contagem. Ele só exibe o que as views e as RPCs devolvem.
- O painel acessa o Supabase **Docas** (`hzewajffirtjmoanyfiy`). O projeto Lovable também tem um banco próprio
  (Lovable Cloud), que **não deve ser usado** para nada deste PRD: nem login, nem dados, nem migrações.
- **Quem vê o quê é decidido no banco**, por RLS. O frontend nunca filtra para esconder dados de outro cliente.
  Ele filtra só para organizar a tela, por exemplo pelo site escolhido.

## 3. Pré-requisitos no banco

| # | Item | Situação |
|---|---|---|
| P1 | `separacao-clientes-sites.sql` aplicado no Supabase Docas | Aplicado |
| P2 | `contagem-pessoas.sql` aplicado, com as linhas de contagem cadastradas | Aplicado; linhas de contagem ainda não cadastradas |
| P3 | Usuários criados em Authentication → Users, com acesso em `org.user_access` | A fazer |
| P4 | `v_my_sites`: saber se o usuário pode editar cada site (ver 8.1) | Aplicado (12/12/2026) |
| P5 | `set_dock_enabled`: gravar a ativação de docas sem expor o esquema `org` (ver 8.2) | Aplicado junto com P4; gravação não testada em produção |

O painel sem login (fase 1) só depende de P1. Login e seletor de site dependem de P3 e P4. A ativação de docas
fora do site público depende de P5. A contagem de pessoas depende de P2.

## 4. Perfis de acesso

| Perfil | Como entra | O que vê | O que edita |
|---|---|---|---|
| Visitante | Sem login (URL do painel) | Só o site `public_panel` | Ativa e desativa docas do site público (`public.dock_settings`), como hoje |
| Usuário de site | Login | Os sites liberados em `org.user_access` (escopo `site` ou `client`) | Docas dos seus sites, se tiver `can_edit` |
| Equipe R&M | Login, escopo `all` | Todos os sites | Docas de todos os sites, se tiver `can_edit` |
| Usuário sem acesso cadastrado | Login | O mesmo que o visitante (regra de `org.sees_public_site`) | Igual ao visitante |

## 5. Escopo

**Dentro**
- Login e saída (Supabase Auth do projeto Docas, e-mail e senha).
- Seletor de cliente e site.
- Painel, Histórico, Linha do tempo e Indicadores funcionando por site.
- Ativar e desativar docas por site.
- Página nova **Pessoas**.
- Mensagens para sessão expirada, ausência de sites e ausência de permissão.

**Fora**
- Cadastro de clientes, sites, coletores, usuários e linhas de contagem. Continua por SQL.
- Cadastro público (sign-up). Só entra quem foi criado no Supabase.
- Relatório semanal para sites não públicos. Hoje o banco só o gera para o site público.
- Os analíticos do coletor (tela Analíticos da interface local). Eles não são replicados para o Supabase.
- Acesso restrito dos coletores: muda só a conexão do coletor e não tem tela no painel.

## 6. Requisitos funcionais

### RF1. Painel sem login (compatibilidade)

1. Sem sessão, o painel abre exatamente como hoje, com as mesmas telas e números.
2. O `separacao-clientes-sites.sql` confere isso antes de aplicar: as views das docas vistas como `anon` têm de ficar idênticas.
3. Um botão **Entrar** no canto do cabeçalho abre o login.

### RF2. Login

1. Tela com e-mail e senha usando o Supabase Auth do **projeto Docas**. Os pedidos passam a levar o token do usuário
   (`Authorization: Bearer <token>`) junto com a chave pública.
2. Erros em português:
   - "E-mail ou senha incorretos.";
   - "Sua sessão expirou. Entre de novo.".
3. Link "Esqueci a senha", usando o fluxo de redefinição do Supabase.
4. Com sessão ativa, o cabeçalho mostra o e-mail e o botão **Sair**. Ao sair, o painel volta para o modo visitante.
5. A sessão é renovada automaticamente. Se a renovação falhar, o usuário volta para o login, sem perder a página em que estava.

### RF3. Seletor de cliente e site

Fonte: `v_sites` (`site_id`, `site_code`, `site_name`, `timezone`, `client_id`, `client_code`, `client_name`).
A view já vem filtrada pelo banco.

1. **Nenhum site:** mostrar "Seu usuário ainda não tem acesso a nenhum site. Fale com a R&M Tecnologia."
2. **Um site:** escolher automaticamente e mostrar só o nome, sem seletor.
3. **Mais de um site:** seletor no cabeçalho, agrupado por cliente (`Cliente / Site`), com busca quando houver mais de 10 sites.
4. O site escolhido fica na URL (`?site=<site_id>`, porque o código do site pode se repetir entre clientes) e é lembrado no navegador para a próxima visita.
5. Trocar de site recarrega todas as consultas da página.

### RF4. Docas por site (Painel, Histórico, Linha do tempo)

O mesmo código de doca (D01) pode existir em vários sites.

1. **Chave da doca:** passa a ser `collector_id + dock_code`, e não mais só `dock_code`. As views `v_dock_status` e
   `v_dock_stays` já trazem `collector_id`.
2. **Coletores do site:** vêm de `v_site_collectors` (`site_id`, `collector_id`, `machine_name`, `last_sync_utc`, `online`).
3. **Filtro das consultas:** `v_dock_status`, `v_dock_stays` e `v_dock_alerts` passam a filtrar por
   `collector_id=in.(...)` com os coletores do site escolhido.
4. **Visitante:** a filtragem é opcional, porque o banco já entrega só o site público.
5. **Coletor fora do ar:** cartão "Coletor sem comunicação desde HH:MM" no topo da página, com base em `online` e
   `last_sync_utc` de `v_site_collectors`.
6. **Horários:** usam o fuso do site (`timezone` de `v_sites`), e não um fuso fixo.

### RF5. Indicadores por site

1. **Visitante:** continua usando `kpi_docas`, `heatmap_docas` e `pareto_excessos`, como hoje.
2. **Logado:** usa as versões por site, com os mesmos parâmetros e as mesmas colunas de retorno, mais `p_site`:
   - `kpi_docas_site(p_site, p_de, p_ate)`;
   - `heatmap_docas_site(p_site, p_de, p_ate, p_doca)`;
   - `pareto_excessos_site(p_site, p_de, p_ate, p_dimensao)`.

   Sem elas, os números de dois sites se misturariam nas docas de mesmo código.
3. **Relatórios semanais:** a seção só aparece quando o site escolhido é o público. Nos demais, mostrar
   "Relatório semanal disponível só para o site do painel aberto."

### RF6. Ativar e desativar docas

1. **Site público:** continua gravando em `public.dock_settings`, como hoje.
2. **Demais sites:** grava pela RPC nova de 8.2.
3. **Permissão:** o botão Ativar/Desativar só aparece quando o usuário pode editar o site (8.1). Sem permissão, a
   situação aparece só como texto.
4. **Recusa do banco:** se o banco recusar a gravação, mostrar "Você não tem permissão para alterar esta doca." e
   recarregar a situação.

### RF7. Página Pessoas (nova, só com login)

Fontes: `v_people_today` e `v_people_hourly`, filtradas por `site_id`.

1. **Menu:** o item **Pessoas** só aparece com login. Para o visitante, o banco não libera essas views.
2. **Cartões por local** (`location_code`), com `v_people_today`:
   - Entradas, Saídas e **Saldo**, este com a nota "entradas menos saídas; não é a lotação exata";
   - "Última passagem às HH:MM", no fuso do site.
3. **Gráfico por hora** do dia escolhido (padrão: hoje), com `v_people_hourly`:
   - barras de entradas e de saídas;
   - filtro por local.
4. **Período:** hoje, ontem, últimos 7 dias, ou personalizado com até 31 dias. Acima de um dia, o gráfico agrupa por dia.
5. **Passagens recuperadas:** quando `horario_aproximado > 0`, mostrar o aviso "N passagens recuperadas de falha de
   coleta: horário aproximado." Essas passagens já estão somadas nas entradas e saídas.
6. **Sem dados:** sem linhas de contagem no site, mostrar "Nenhuma contagem de pessoas configurada neste site."
7. **Atualização:** a cada 60 s, porque o banco processa as passagens a cada minuto.

## 7. Contratos de dados (resumo)

| Objeto | Tipo | Quem lê | Colunas ou parâmetros usados |
|---|---|---|---|
| `v_sites` | view | visitante e logado | `site_id, site_code, site_name, timezone, client_id, client_code, client_name` |
| `v_site_collectors` | view | visitante e logado | `site_id, collector_id, machine_name, last_sync_utc, online` |
| `v_dock_status` | view | visitante e logado | Colunas atuais, mais `collector_id`, `camera_id`, `last_computed_level`, `longest_drop_seconds`, `updated_at_utc` |
| `v_dock_stays` | view | visitante e logado | Colunas atuais, mais `collector_id`, `camera_id`, `camera_name`, `start_uncertain`, `longest_drop_seconds` |
| `kpi_docas_site` / `heatmap_docas_site` / `pareto_excessos_site` | RPC | logado | `p_site` + os parâmetros e retornos das versões sem site |
| `weekly_reports` | tabela | visitante e logado | Só o site público |
| `public.dock_settings` | tabela | visitante e logado | `dock_code, enabled` (site público) |
| `v_people_today` | view | só logado | `site_id, location_code, entradas, saidas, saldo, ultima_passagem_utc` |
| `v_people_hourly` | view | só logado | `site_id, location_code, hour_local, entradas, saidas, horario_aproximado` |

## 8. Dependências de banco

Script: `docs/permissoes-docas-site.sql`. Para desfazer: `docs/permissoes-docas-site-desfazer.sql`.
Testado em Postgres local com os quatro perfis da seção 4. Aplicado no Supabase Docas (`v_my_sites` conferida em 12/12/2026).

### 8.1. Permissão de edição por site: `v_my_sites`

`org.user_access` não pode ser lida pelo painel, por decisão correta de segurança. A view expõe só o resultado:

| Coluna | Significado |
|---|---|
| `site_id` | Site que o usuário vê (o mesmo filtro de `v_sites`) |
| `public_panel` | Verdadeiro para o site do painel aberto |
| `can_edit` | Pode ativar e desativar docas do site. No site do painel aberto é sempre verdadeiro, como já é hoje |

### 8.2. Ativar e desativar docas: `set_dock_enabled(p_site, p_dock, p_enabled)`

Uma única RPC para todos os sites, sem expor o esquema `org` na API REST. Ela roda com as permissões de quem chama,
então as políticas existentes continuam valendo.

- **Site do painel aberto:** grava em `public.dock_settings`, como o painel faz hoje.
- **Demais sites:** grava em `org.dock_settings`, só com `can_edit`.
- **Erros** que o painel deve tratar:

  | Código | HTTP | Quando |
  |---|---|---|
  | `22023` | 400 | Site, doca ou situação não informados |
  | `P0002` | 404 | Site inexistente ou não visível para o usuário |
  | `42501` | 403 | Usuário sem permissão de edição no site |

Com a RPC, o RF6 fica mais simples: o painel chama sempre `set_dock_enabled` e não precisa escolher entre
`public.dock_settings` e `org.dock_settings`.

## 9. Requisitos não funcionais

- **Segurança:**
  - nenhuma chave secreta (`service_role`) no frontend, só a chave pública;
  - o isolamento entre clientes depende só do RLS do banco;
  - um teste automatizado tem de garantir que o usuário de um cliente nunca recebe `collector_id` de outro.
- **Compatibilidade:** o painel sem login tem de continuar idêntico. É o critério de aceite principal da fase 1.
- **Desempenho:** com até 20 sites e 200 docas por usuário, a troca de site recarrega as telas em menos de 3 s.
- **Idioma e formato:** PT-BR, números com vírgula decimal, horários no fuso do site.
- **Erros:** nenhuma tela em branco. Toda falha de consulta mostra uma mensagem e o botão "Tentar de novo".

## 10. Critérios de aceite

1. **Visitante:** vê o mesmo painel de hoje, com as mesmas docas, cores, indicadores e relatório semanal.
2. **Usuário com um site:**
   - entra, vê só esse site e não vê o seletor;
   - a página Pessoas aparece.
3. **Usuário com dois sites que têm D01:**
   - vê as duas docas D01 separadas, cada uma no seu site;
   - os indicadores não somam os dois sites.
4. **Usuário sem `can_edit`:** não vê o botão Ativar/Desativar. Se forçar a chamada, o banco recusa e a tela avisa.
5. **Usuário sem acesso cadastrado:** vê o mesmo que o visitante.
6. **Sessão expirada:** o usuário volta para o login e, depois de entrar, retorna à mesma página.
7. **Página Pessoas:** os totais do dia batem com `v_people_today` do site.
8. **Coletor sem sincronizar há mais de 2 minutos:** aparece o aviso no topo da página do site.

## 11. Fases

| Fase | Entrega | Depende de |
|---|---|---|
| 1 | Chave da doca por `collector_id + dock_code`, uso de `v_site_collectors`, fuso do site. Visitante idêntico | P1 |
| 2 | Login, seletor de site, indicadores por site, ativação de docas por site | P3, P4, P5 |
| 3 | Página Pessoas | P2, fase 2 |

## 12. Riscos e questões em aberto

1. **Projeto errado no Lovable:** o Lovable tende a usar o banco do Lovable Cloud para login. O pedido precisa dizer,
   de forma explícita, que o login e os dados são do projeto Docas.
2. **Reexecução de scripts antigos:** rodar `lovable-supabase-anon.sql` ou `lovable-supabase.md` depois da separação
   devolve o acesso a todos os clientes. Os dois arquivos já têm esse aviso.
3. **Repositório público:** o repositório expõe a URL do Supabase Docas. A segurança depende do RLS. Avaliar torná-lo privado.
4. **Relatório semanal por site:** hoje só existe para o site público. É preciso definir se os demais sites terão o seu.
5. **Coletor reinstalado:** muda o `collector_id`. Até a reatribuição, os dados do coletor somem do painel. Definir
   se o painel mostra um aviso para a equipe R&M.
