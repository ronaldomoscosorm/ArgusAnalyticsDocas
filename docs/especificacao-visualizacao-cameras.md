# Especificação: imagens das câmeras no painel, sob demanda

| | |
|---|---|
| Produto | Painel Lovable "Dockside Yard Radar" + Coletor |
| Versão | 1.0 (rascunho), 13/12/2026. **Nada implementado** |
| Responsável | Ronaldo Moscoso (R&M Tecnologia) |
| Depende de | Fase 2 do painel (`lovable-fase2-login.md`): sem login não há imagem |
| Base | `separacao-clientes-sites.sql`, `acesso-coletor-restrito.sql`, `permissoes-docas-site.sql` |

## 1. Objetivo

O painel roda fora da rede das câmeras. O coletor, que as enxerga, passa a enviar **fotos atualizadas a cada 2 s**,
**só enquanto um usuário autorizado está assistindo**.

**Fora do escopo:** vídeo fluido, áudio, gravação, histórico de imagens, movimento da câmera (PTZ), alertas com foto e
acesso sem login.

## 2. Como funciona

```text
Câmera ◄─ HTTPS ─ Coletor ─ conexão de saída (a mesma da réplica) ─► Supabase Docas ◄─ HTTPS ─ Painel
```

1. O usuário abre uma câmera. O painel registra uma **visualização** que vence em 15 s.
2. O coletor pergunta ao banco, a cada 2 s, quais câmeras têm visualização válida.
3. Para cada uma, busca um JPEG na câmera e **substitui** a imagem anterior no banco.
4. O painel busca a imagem a cada 2 s. Cada busca renova a visualização.
5. O painel fecha ou para de buscar: em até 15 s o coletor para, e a imagem é apagada.

Nenhuma porta é aberta no cliente. O endereço e a senha das câmeras não são usados nem recebidos pelo painel nesse fluxo.

### Por que guardar a imagem no Postgres e não no Storage

| | Postgres (escolhido) | Supabase Storage |
|---|---|---|
| Credencial nova no coletor | Nenhuma | Chave ou função para assinar cada envio |
| Firewall do cliente | O mesmo destino da réplica | Mais um destino (HTTPS) |
| Permissão | Conferida a cada imagem | Link temporário continua valendo após perder o acesso |
| Rastro da imagem | Uma linha sobrescrita, fora do WAL | Arquivo a apagar |

A tabela é `unlogged`: o conteúdo não vai para o WAL, e se perde numa queda do banco, o que aqui é desejável. O custo é
a reescrita constante, contida pelos limites da seção 6. Para vídeo fluido este caminho **não serve**: seria outro projeto.

## 3. Acesso e privacidade

Imagens de pessoas e de placas são dados pessoais (LGPD).

- **Só usuário autenticado e com permissão própria para câmeras.** Ver as docas de um site não dá direito às imagens.
- A permissão é a coluna nova `org.user_access.can_view_cameras`, **falsa por padrão**, inclusive para quem já tem acesso.
- **Não reutilizar `org.visible_sites()`**: para visitante e para usuário sem acesso cadastrado, ela devolve o site do painel
  aberto, e as imagens dele ficariam públicas.
- **Duas chaves, desligadas por padrão:** no coletor, a função e cada câmera; no banco, a permissão do usuário. O coletor não
  envia imagem de câmera não liberada, mesmo que o banco peça.
- **Registro de acesso:** quem viu, qual câmera, início e fim. Nunca a imagem. Guardado por 180 dias.
- **Sem gravação** no banco, no coletor e no painel. Nada impede o usuário de capturar a própria tela.
- Cabe ao cliente avaliar a base legal e a sinalização do local antes de liberar cada câmera.

## 4. Banco (Supabase Docas)

Script novo `docs/imagens-cameras.sql`, com `-desfazer.sql`. Não altera tabelas, views nem políticas das docas; só
acrescenta a coluna em `org.user_access`. Esquema novo `live`, não exposto na API, com RLS ligado e sem acesso para
`anon` e `authenticated`: o painel só chega a ele pelas funções abaixo.

| Tabela | Conteúdo |
|---|---|
| `live.collectors` | `collector_id` (PK), `last_poll_at` |
| `live.cameras` | `collector_id` + `camera_id` (PK), `name`, `enabled`. Espelho do que foi liberado no coletor |
| `live.views` | `id`, `collector_id`, `camera_id`, `user_id`, `started_at`, `last_seen_at`, `expires_at`, `ended_at`. É também o registro de acesso |
| `live.frames` (`unlogged`) | `collector_id` + `camera_id` (PK), `seq`, `stored_at`, `status`, `image bytea` |

**`org.can_view_cameras(p_site uuid)`**: verdadeira só com `auth.uid()` preenchido e linha em `org.user_access` que cubra o
site (`all`, `client` ou `site`) com `can_view_cameras = true`.

### Funções do painel (`public`, só para `authenticated`)

| Função | Faz | Devolve |
|---|---|---|
| `list_live_cameras(p_site uuid)` | Câmeras liberadas do site | `collector_id`, `camera_id`, `name`, `online` |
| `open_camera_view(p_collector uuid, p_camera int)` | Confere permissão e limites, cria a visualização | `view_id` |
| `get_camera_frame(p_view uuid, p_after bigint)` | Confere permissão, renova por 15 s e lê a imagem | `status`, `seq`, `age_seconds`, `image` (base64; nula se `seq` não mudou) |
| `close_camera_view(p_view uuid)` | Encerra a visualização | vazio |

- `status`: `waiting` (pedida, ainda sem imagem), `ok`, `camera_error`, `collector_offline` (sem consulta do coletor há mais de 10 s).
- Imagem com mais de 15 s não é devolvida: o painel nunca mostra imagem velha como se fosse atual.
- `p_view` só funciona para o usuário que a abriu. A permissão é conferida **em toda chamada**: ao perdê-la, a próxima falha.
- Visualização encerrada ou vencida não é renovada: o painel abre outra.
- Duração máxima de uma visualização: 10 min. Depois, é preciso confirmar na tela (nova visualização).
- Erros: `42501` → 403 (sem permissão); `PT404` → 404 (câmera ou visualização inexistente, ou câmera não liberada);
  `PT429` → 429 (limite atingido). Não usar `P0002`: a API do Supabase (PostgREST) o devolve como 500.

### Funções do coletor (`live`)

| Função | Faz |
|---|---|
| `poll(p_collector uuid, p_cameras jsonb)` | Grava `last_poll_at`, espelha as câmeras liberadas e devolve as que têm visualização válida |
| `put_frame(p_collector uuid, p_camera int, p_status text, p_image bytea)` | Substitui a imagem e incrementa `seq`. Recusa câmera sem visualização válida e imagem acima de 300 KB |

Com o acesso restrito, `poll` e `put_frame` exigem `org.login_collector() = p_collector`: um coletor não escreve no lugar de outro.
O script precisa funcionar com ou sem `acesso-coletor-restrito.sql` aplicado, que hoje não está confirmado.

### Limpeza

Job do pg_cron a cada minuto: apaga imagens sem visualização válida, encerra as vencidas e exclui registros de acesso com
mais de 180 dias. `poll` também apaga na hora as imagens do próprio coletor sem visualização válida.

## 5. Coletor (versão 1.0.18)

- **`CameraViewWorker`**, serviço de fundo próprio, com conexão própria ao banco (no máximo 2). Usa a connection string e
  o certificado já cadastrados em **Supabase**; sem eles, ou com a réplica desligada, não faz nada.
- **Busca da imagem:** `GET /axis-cgi/jpg/image.cgi?resolution=640x360&compression=40`, com o `VapixConnection` atual
  (mesma validação de certificado e mesma credencial).
- Confere se a resposta é um JPEG de até 300 KB. A imagem fica só na memória.
- Várias pessoas na mesma câmera geram **uma** busca, não uma por pessoa.
- Uma busca por vez em cada câmera; se atrasar, pula o ciclo em vez de acumular. Tempo limite: 5 s.
- Falha em uma câmera: envia `camera_error` e espaça as tentativas até 30 s. Não afeta as outras.
- **Não pode afetar a coleta, as docas, a réplica nem o overlay.** Toda exceção fica contida no serviço; sem rede, as
  tentativas se espaçam até 60 s e o erro é registrado uma vez, não a cada ciclo.
- **Log:** início e fim por câmera. Nunca a imagem, a senha ou a connection string.

**Tela Supabase → "Imagens no painel":** liga e desliga a função, escolhe as câmeras, mostra quais estão sendo vistas agora
e o último erro. Botão **Testar** busca uma imagem e informa tamanho e tempo, sem enviá-la.

**Banco local:** uma migração, só com acréscimos (função ligada e câmera liberada).

**`appsettings.json`**, seção `CameraView` (sem ela, valem os padrões): `IntervalSeconds` 2, `Resolution` `640x360`,
`Compression` 40, `MaxCameras` 4, `MaxImageKb` 300.

## 6. Limites e consumo

| Limite | Valor inicial |
|---|---|
| Câmeras simultâneas por coletor | 4 |
| Visualizações simultâneas por usuário | 4 |
| Visualizações simultâneas por câmera | 10 |
| Intervalo entre imagens | 2 s |

Estimativa com imagens de 60 KB. **O tamanho real varia com a cena e precisa ser medido na câmera.**

| | Cálculo | Resultado |
|---|---|---|
| Envio do cliente, por câmera vista | 60 KB ÷ 2 s | 0,24 Mbps, qualquer que seja o número de pessoas |
| Envio do cliente, no máximo | 4 câmeras | cerca de 1 Mbps |
| Saída do Supabase, por pessoa e câmera | 80 KB (base64) ÷ 2 s | cerca de 145 MB por hora |
| Exemplo mensal | 5 pessoas, 1 câmera, 2 h por dia, 22 dias | cerca de 32 GB |

Antes de liberar, conferir a cota de saída de dados do plano no painel do Supabase. Com a função ligada e ninguém assistindo,
há uma consulta leve a cada 2 s por coletor.

## 7. Painel (Lovable)

- Página nova **Câmeras** (`/cameras`). O menu aparece só com sessão e se `list_live_cameras` devolver alguma câmera.
- Lista das câmeras do site escolhido. O usuário abre até 4; nada abre sozinho.
- Em cada imagem: nome da câmera, "há N s" e botão **Fechar**.
- Na doca selecionada do Painel, botão **Ver câmera** quando o `collector_id` e o `camera_id` de `v_dock_status` estiverem
  na lista. Esse `camera_id` vem da última permanência: doca sem histórico fica sem o botão.
- **Para de buscar** e encerra a visualização ao fechar, sair da página, trocar de site ou sair da conta. Com a aba oculta,
  encerra após 10 s; ao voltar, abre outra.
- Próximo pedido só depois da resposta do anterior. Descartar resposta de câmera ou site anterior.
- Usa `rpc()` com o token da sessão. Não gravar imagem em `localStorage`, cache ou log.

| Situação | Mensagem |
|---|---|
| `waiting` | "Conectando à câmera…" |
| `waiting` por mais de 15 s | "A câmera não respondeu." com **Tentar de novo** |
| `camera_error` | "Câmera sem resposta no local." |
| `collector_offline` | "O coletor deste site está sem comunicação." |
| 403 | "Você não tem permissão para ver esta câmera." |
| 404 | "Esta câmera não está mais disponível." Se a visualização apenas venceu, o painel abre outra sem avisar |
| 429 | "Limite de visualizações atingido. Feche uma câmera e tente de novo." |
| 10 min | "Visualização pausada." com **Continuar** |

## 8. Pré-requisitos

1. Fase 2 do painel publicada, com o cadastro público de usuários **desligado** no Supabase.
2. Saída liberada do servidor do coletor para o Session pooler, porta **5432**: o mesmo destino da réplica.
   **Onde o firewall bloqueia o Supabase, a função não funciona** até a TI do cliente liberar.
3. Coletor ligado ao site em `org.collector_sites`.
4. Usuário da câmera com permissão de ver imagem. O perfil Operador, usado no overlay, atende.

## 9. Testes

**Banco (Postgres local)**
- Visitante, usuário sem acesso, usuário de outro site e usuário do site sem `can_view_cameras`: nenhum lista, abre ou lê imagem.
- Permissão retirada durante a visualização: a chamada seguinte falha.
- `view_id` de outro usuário não funciona. Câmera desligada no coletor some da lista e a visualização é recusada.
- Coletor restrito não escreve nem consulta em nome de outro. Limites devolvem 429, também com pedidos simultâneos.
- Views e RPCs das docas, vistas como visitante, iguais antes e depois do script.

**Coletor (câmera simulada)**
- Sem visualização: nenhuma busca na câmera. Duas pessoas na mesma câmera: uma busca por ciclo.
- Visualização vencida: para em até 15 s e a imagem é apagada.
- Câmera lenta, fora do ar, com senha errada ou com resposta que não é JPEG: as outras continuam.
- Banco fora do ar: coleta, docas, réplica e overlay seguem normais.
- Câmera não liberada: nunca é buscada, mesmo que o banco peça.

**Câmera real**
- Tamanho da imagem de dia e à noite, tempo de resposta e uso de processador da câmera com 1 e 4 visualizações.
- Se o texto do overlay aparece na imagem obtida por `image.cgi`.
- Contagem e docas iguais com e sem visualização.

## 10. Critérios de aceite

1. Primeira imagem em até 6 s; depois, uma nova a cada 2 a 4 s em rede normal.
2. Sem login, o painel fica idêntico ao atual e nenhuma função de imagem responde.
3. Ninguém vê câmera de site a que não tem acesso, nem chamando a API direto.
4. 15 s depois da última pessoa sair, nenhuma busca na câmera e, em até 1 min, nenhuma imagem no banco.
5. Desligar a função no coletor interrompe todas as imagens em até 5 s.

## 11. Etapas

| Etapa | Entrega | Pode ir para produção? |
|---|---|---|
| 1 | Medição na câmera de teste: tamanho, tempo e overlay na imagem | Não altera nada |
| 2 | `imagens-cameras.sql` testado em Postgres local | Sim, sem efeito visível |
| 3 | Coletor 1.0.18, com a função desligada | Sim, após o computador de teste |
| 4 | Página Câmeras no Lovable (texto próprio, como nas fases anteriores) | Só depois da fase 2 |
| 5 | Piloto com um usuário e a câmera de teste; depois, cliente a cliente | |

## 12. Decisões pendentes

| # | Decisão | Proposta |
|---|---|---|
| 1 | Quantas câmeras e pessoas ao mesmo tempo | 4 câmeras por site e até 10 pessoas por câmera |
| 2 | Resolução | 640x360. Para ler placas, provavelmente será preciso mais, com maior consumo |
| 3 | Guardar o registro de acesso por quanto tempo | 180 dias |
| 4 | Quem libera a câmera no coletor | Equipe R&M, com autorização do cliente |
