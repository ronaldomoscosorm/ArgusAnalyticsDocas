# Fase 2 do painel: login, seletor de site e permissões

Base: `docs/prd-frontend-clientes-sites.md`, RF2 a RF6. Continua a fase 1 (`docs/lovable-fase1-sites.md`).

## Antes de colar (Supabase Docas, feito pelo responsável)

| # | O que fazer | Onde |
|---|---|---|
| 1 | Conferir se `permissoes-docas-site.sql` foi aplicado: `select * from public.v_my_sites;` | SQL Editor |
| 2 | **Desligar o cadastro público** ("Allow new users to sign up"). A chave do painel é pública; com a opção ligada, qualquer pessoa cria conta | Authentication → Sign In / Providers |
| 3 | Cadastrar a URL publicada do painel em **Site URL** e, em **Redirect URLs**, `<URL do painel>/redefinir-senha` (também a da prévia, para testar) | Authentication → URL Configuration |
| 4 | Configurar um SMTP próprio. O envio padrão do Supabase é limitado e só serve para teste. Sem SMTP, "Esqueci a senha" não chega aos clientes, e a senha é trocada pelo responsável | Authentication → Emails → SMTP Settings |
| 5 | Criar os usuários, já confirmados, com senha definida na tela | Authentication → Users → Add user |
| 6 | Dar o acesso de cada um com o SQL abaixo | SQL Editor |

Troque os valores entre `< >`. Não versione o arquivo preenchido.

```sql
-- Um site
insert into org.user_access (user_id, scope, site_id, can_edit)
select u.id, 'site', s.id, false            -- true = pode ativar e desativar docas
from auth.users u
join org.clients c on c.code = '<CLIENTE>'
join org.sites s on s.client_id = c.id and s.code = '<SITE>'
where lower(u.email) = lower('<email>')
on conflict (user_id, scope, client_id, site_id) do update set can_edit = excluded.can_edit
returning user_id, scope, site_id, can_edit;

-- Equipe R&M: todos os sites
insert into org.user_access (user_id, scope, can_edit)
select id, 'all', true from auth.users where lower(email) = lower('<email>')
on conflict (user_id, scope, client_id, site_id) do update set can_edit = excluded.can_edit
returning user_id, scope, can_edit;
```

Cada comando tem de devolver uma linha. Nenhuma linha significa e-mail, cliente ou site escrito errado.

Para testar, crie ao menos três usuários: um de um site só sem `can_edit`, um da equipe R&M e um sem acesso cadastrado.

Cole o texto entre as linhas no chat do projeto **Dockside Yard Radar**.

---

Fase 2 do painel: login, seletor de site, indicadores por site e permissão para ativar docas. **Sem login, o painel
continua exatamente como está hoje**, só com um botão **Entrar** a mais no cabeçalho.

## Regras gerais

- Login e dados são do Supabase **Docas** (`SUPABASE_URL` e `SUPABASE_ANON_KEY` de `src/lib/dockLive.ts`).
  **Não use** o banco nem a autenticação do Lovable Cloud, nem nada de `src/integrations/supabase/`.
  Não crie tabela nem migração e não altere `drizzle/`.
- Nenhuma chave secreta (`service_role`) no código.
- Quem vê o quê é decidido no banco. O frontend filtra só para organizar a tela.
- O frontend continua sem calcular indicadores.
- **Não faça** a página Pessoas (fase 3), cadastro de usuário, cadastro de site nem tela de administração.

## 1. Sessão (`src/lib/docasAuth.ts`, novo)

- Criar um cliente `createClient(SUPABASE_URL, SUPABASE_ANON_KEY)` usado **só para autenticação**, com
  `storageKey: "docas-auth"`, sessão persistida e renovação automática. Criar só no navegador, nunca no servidor.
- `AuthProvider` + `useAuth()`, por fora do `SiteProvider` em `__root.tsx`, com: `status` (`"loading"`, `"visitor"`,
  `"user"`), `userId`, `email`, `signIn`, `signOut`.
- Nenhuma consulta de dados sai enquanto `status` for `"loading"`. Quem tem sessão não pode ver os dados de visitante
  piscarem antes dos seus.
- `rest()` e `rpc()` passam a enviar `Authorization: Bearer <access_token>` **quando há sessão**, sempre junto com
  `apikey`. Sem sessão, os pedidos continuam como hoje, só com `apikey`. Não enviar a chave pública como Bearer.
- **Resposta 401 com sessão:** renovar a sessão uma vez e repetir o pedido. Se falhar, encerrar a sessão local e ir
  para `/entrar` com o aviso "Sua sessão expirou. Entre de novo.". Nunca repetir o pedido como visitante.
  Vários pedidos com 401 ao mesmo tempo fazem uma única renovação.
- Falha de rede não encerra a sessão.

## 2. Telas de acesso

**`/entrar`**: e-mail, senha, botão **Entrar** e link **Esqueci a senha**. Usa o `AppBrand` e o visual atual. Sem link de cadastro.

- Credencial inválida: "E-mail ou senha incorretos."
- Outra falha: "Não foi possível entrar. Tente de novo."
- Depois de entrar, voltar à página de origem (parâmetro `voltar`), com a busca e o `#` dela. Aceitar só caminho
  interno: começa com `/` e não com `//` nem `/\`. Fora disso, ir para `/`.
- Quem já tem sessão e abre `/entrar` vai direto para o painel.

**Esqueci a senha**: pede o e-mail e chama `resetPasswordForEmail` com `redirectTo` = `<origem>/redefinir-senha`.
A resposta é sempre "Se o e-mail estiver cadastrado, você receberá um link para criar uma nova senha.", sem revelar se ele existe.

**`/redefinir-senha`**: nova senha e confirmação, com `updateUser`. Link inválido ou vencido: "Este link não vale mais.
Peça outro." O link do Supabase traz dados no `#` da URL; o código que troca o `#` pelo nome do layout do painel não pode rodar nesta rota.

**Cabeçalho** das quatro telas, num componente único:
- visitante: botão **Entrar**;
- com sessão: site (seção 3), e-mail e botão **Sair**. Ao sair, volta ao modo visitante em `/`, sem `site` na URL.

## 3. Site escolhido (`src/lib/site.ts`)

Carregar, quando a sessão estiver definida e de novo a cada troca de usuário:

- `v_sites?select=site_id,site_code,site_name,timezone,client_code,client_name&order=client_name,site_name`;
- `v_my_sites?select=site_id,public_panel,can_edit`.

Acrescentar ao contexto: `sites`, `publicPanel`, `canEdit`, `selectSite(site_id)`, `error` e `retry()`.

**Escolha**, nesta ordem: `?site=<site_id>` da URL, último site usado por este usuário neste navegador, site com
`public_panel`, primeiro da lista. Só vale site que esteja em `v_sites`; um `site_id` desconhecido é ignorado sem erro.

- **Visitante:** usa o único site que recebe. Ignora `?site=`, não grava preferência e não mostra o nome do site.
- **Um site:** mostra só o nome, sem seletor.
- **Mais de um:** seletor no cabeçalho, agrupado por cliente, com busca acima de 10 sites.
- **Nenhum site:** "Seu usuário ainda não tem acesso a nenhum site. Fale com a R&M Tecnologia.", sem consultar docas.
- O `site` fica na URL ao navegar entre as telas, junto com o `#` do layout.

**Troca de site ou de usuário:** remontar as páginas com uma `key` formada por usuário + site. Docas, indicadores,
filtros, relatório aberto e doca selecionada do site anterior somem na hora. Resposta atrasada do site anterior é descartada.

## 4. Correções no contexto da fase 1 (obrigatórias)

1. **Falha na atualização de 30 s:** hoje, se `v_site_collectors` falhar uma vez, o contexto volta ao modo de
   compatibilidade e as consultas saem sem filtro. Com vários sites, isso misturaria os dados deles. Manter o último
   site e os últimos coletores e tentar de novo no próximo ciclo.
2. **Modo de compatibilidade só para visitante.** Com sessão, se `v_sites`, `v_my_sites` ou a primeira leitura de
   `v_site_collectors` falhar, mostrar "Não foi possível carregar seus sites." com o botão **Tentar de novo**, e
   não consultar docas.
3. **Site sem coletor:** hoje `collectorFilter()` devolve `""` quando a lista está vazia, e a consulta traria as docas
   de todos os sites do usuário. Com um site escolhido e nenhum coletor, **não consultar**: tratar como site sem docas.

**Site sem docas** (nenhum coletor, ou `v_dock_status` responde com lista vazia), com sessão: no lugar do conteúdo de
Painel, Histórico, Linha do tempo e Indicadores, mostrar "Este site não tem docas monitoradas." Falha de consulta não
é lista vazia e continua mostrando erro. Para o visitante, nada muda.

## 5. Indicadores por site

- **Visitante:** `kpi_docas`, `heatmap_docas` e `pareto_excessos`, como hoje.
- **Com sessão:** as versões abaixo, com as mesmas colunas de retorno:
  - `kpi_docas_site` `{ p_site, p_de, p_ate }`;
  - `heatmap_docas_site` `{ p_site, p_de, p_ate, p_doca }`;
  - `pareto_excessos_site` `{ p_site, p_de, p_ate, p_dimensao }`.
- **Relatórios semanais:** com sessão, consultar `weekly_reports` só se `publicPanel`. Nos demais sites, a seção mostra
  "Relatório semanal disponível só para o site do painel aberto."

## 6. Ativar e desativar docas

- Gravar com a RPC `set_dock_enabled` `{ p_site, p_dock, p_enabled }`, para visitante e usuário. Ela responde
  **204 sem corpo**: não chamar `res.json()` nesse caso.
- No modo de compatibilidade do visitante (sem `site`), continuar com a gravação atual em `dock_settings`.
- **Botão Ativar/Desativar** só com `canEdit`. Sem permissão, mostrar só a situação da doca. Para o visitante, se
  `v_my_sites` falhar, manter o botão como hoje.
- **Docas desativadas:** `fetchDisabledDocks()` lê `public.dock_settings`, que é só do site do painel aberto. Chamar
  apenas quando `publicPanel` ou no modo de compatibilidade. Nos demais sites, usar só o `enabled` de `v_dock_status`.
- **Erros**, seguidos de nova leitura da situação:
  - 403: "Você não tem permissão para alterar esta doca.";
  - 404: "Este site não está mais disponível para o seu usuário.";
  - demais: a mensagem de hoje.

## 7. Testes (Vitest, com `fetch` simulado; nenhum teste acessa o banco real)

- **Visitante:** pedidos sem `Authorization`; RPCs sem `_site`; mesmas telas de hoje mais o botão Entrar.
- **Com sessão:** todo pedido leva o token; nada sai durante `"loading"`.
- **401:** uma única renovação para vários pedidos; se falhar, vai para `/entrar` e nenhum pedido é repetido sem token.
- **`voltar`:** `//site.com`, `/\site.com` e `https://site.com` levam para `/`.
- **Dois sites com D01:** trocar de site muda `collector_id` e `p_site`, e nada do site anterior fica na tela, mesmo
  que a resposta dele chegue depois.
- **Falha no ciclo de 30 s:** o filtro por coletor continua igual.
- **Site sem coletor:** nenhuma consulta a `v_dock_status` ou `v_dock_stays`; aparece "Este site não tem docas monitoradas."
- **Sem `canEdit`:** o botão não aparece. Resposta 403 mostra a mensagem certa.
- **`set_dock_enabled` com 204:** mostra sucesso.
- **Site não público:** não consulta `weekly_reports` nem `dock_settings`.

Nos testes manuais, **não ative nem desative docas**: o banco é de produção.

## 8. Critério de aceite

1. Sem login, Painel, Histórico, Linha do tempo e Indicadores iguais aos de hoje, mais o botão Entrar.
2. Usuário de um site: vê só esse site, sem seletor.
3. Usuário de vários sites: escolhe o site, e os números nunca somam dois sites.
4. Recarregar a página mantém a sessão, a tela e o site.
5. Sair e entrar com outro usuário não mostra nada do anterior.

Ao terminar, atualize as regras do `AGENTS.md` que mudaram (contexto do site, gravação de docas e RPCs dos indicadores).
**Não publique**: a publicação será feita depois da conferência.

---

## Limites conhecidos

- A cena 3D e os cartões do Painel mostram só as docas D01 a D05. Um site com outros códigos, ou com mais de cinco
  docas, aparece completo apenas no Histórico, na Linha do tempo e nos Indicadores.
- Usuário com login, mas sem acesso cadastrado, vê o mesmo que o visitante. É a regra do banco.
- Os indicadores usam o calendário de Brasília em todos os sites.
