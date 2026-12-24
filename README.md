# Coletor de Metadados AXIS (ArgusMetadataCollector)

Coleta metadados de câmeras Axis em tempo real e armazena para consulta e exportação.

## Stack

- .NET 8 — serviço Windows (`net8.0-windows`) + biblioteca Core (`net8.0`) + API ASP.NET Core embutida no serviço
- React 18 + Vite + TypeScript + Tailwind + shadcn/ui (padrão R&M), servida pelo próprio serviço
- SQLite em modo WAL via EF Core 8 (migrações em `Core/Data/Migrations`)
- Serilog (Console + File rolling + EventLog)

## Estrutura

```
ArgusAnalytics/
├── ArgusAnalytics.slnx
├── samples/                                  # XMLs do AXIS Metadata Monitor
├── src/
│   ├── ArgusMetadataCollector/               # host do Windows Service (API + captura + retenção) e linha de comando
│   ├── ArgusMetadataCollector.Api/           # controllers, DTOs, middlewares, Swagger
│   ├── argus-collector-web/                  # interface React (Vite + TS + Tailwind + shadcn/ui)
│   └── ArgusMetadataCollector.Core/          # entidades, banco, parser ONVIF, RTSP, sessões, retenção, consulta
└── tests/
    └── ArgusMetadataCollector.Tests/         # xUnit: parser, importação, RTSP simulado, sessões, retenção, API
```

## Estado atual

| Item | Situação |
|---|---|
| Banco, entidades e migrações | Feito |
| Parser ONVIF (eventos, namespaces, itens repetidos, DTD bloqueado) | Feito |
| Importação de XML do Metadata Monitor e JSON de configuração | Feito (API e linha de comando) |
| Cliente RTSP próprio: Digest, SDP, RTP intercalado sobre TCP, remontagem por marker, keepalive, TEARDOWN | Feito; **validado só com servidor simulado** |
| Sessões: duração / até horário / contínua, prazo absoluto, reconexão progressiva (máx. 30 s), segmentos, incidentes, fila limitada, recuperação após reinício | Feito |
| Credenciais cifradas (DPAPI) e linha de comando de administração | Feito |
| Retenção por horário de recebimento, prévia e confirmação ao reduzir o prazo, tamanho do banco e espaço livre | Feito |
| API local (câmeras, sessões, acompanhamento, incidentes, consulta de eventos, original, importação, diagnóstico) | Feito |
| Interface web: acompanhamento, nova coleta (com revisão da política), câmeras, eventos, original, importação, diagnóstico | Feito |
| Exportação JSONL, CSV e ZIP do XML original, em fluxo, com resumo antes do download | Feito |
| Teste HTTPS/VAPIX: rede, certificado, autenticação Digest/Basic e API; certificado confiável ou validação ignorada por câmera | Feito |
| Descoberta de eventos (GetEventInstances), filtros conferidos com os tópicos declarados | Feito |
| Mapeamento cenário → doca com vigência; doca nos eventos e exportações | Feito |
| Analíticos de qualquer regra e câmera: contagem (CrosslineCounting, com entradas/saídas), ocupação, estado e ocorrências, por hora ou dia | Feito; contagem conferida com coleta real |
| Permanência por doca calculada pela contagem (tolerância, duração mínima, faixas), tela e CSV | Feito |
| Réplica no Supabase (Postgres, esquema `argus`): câmeras, docas, sessões, eventos, permanências e alertas | Feito; testado com Postgres local, **Supabase real não validado** |
| Alertas por e-mail (Azure Communication Services) a cada troca de faixa e liberação da doca, destinatários por doca | Feito; **envio real não validado** |
| Overlay: contagem de pessoas, alarme e tempo das docas e textos livres no vídeo das câmeras, com resumo do site em uma delas, sem depender do Supabase | Feito; testado com câmera simulada, **câmera real não validada** |
| Sinalizadores das docas (ex.: Axis D4200-VE): a cor do aparelho acompanha a faixa da permanência | Feito; testado com aparelho simulado, **aparelho real não validado** |
| Placas do AXIS License Plate Verifier pelo stream ONVIF: leituras avulsas ou ligadas às docas, placa na permanência, início da coleta pela placa, réplica | Feito; testado com eventos simulados, **nomes dos campos do LPV não conferidos numa câmera real** |
| Qualidade da detecção: checagens automáticas por doca (quedas, veículos vizinhos contados, possíveis cortes, falta de dados), tela e API | Feito; testado com eventos simulados, **não conferido com dados reais** |
| Turnos e turmas: tela no coletor, configuração guardada no Supabase, pesquisa por data, hora, turno e turma (`docs/turnos-turmas.sql`) | Feito; testado em Postgres local. **SQL ainda não aplicado no Supabase; tela não vista com dados reais; indicadores antigos seguem com 3 turnos** |
| Sinal de gravação: entrada virtual da câmera ligada enquanto a doca tem permanência, para o AXIS Camera Station gravar (tela Gravação) | Feito; testado com câmera simulada, **não testado numa câmera real nem com o Camera Station** |
| Frames de cena (`tt:Frame`) | Detectados e contados; extração de objetos pendente |

## Build e testes

```bash
dotnet build ArgusAnalytics.slnx
dotnet test ArgusAnalytics.slnx
```

O host do serviço e os testes rodam em .NET 8; os testes usam `RollForward=Major` para rodar também em máquinas só com runtime mais novo.

Nova migração:

```bash
dotnet tool restore
cd src/ArgusMetadataCollector.Core
dotnet ef migrations add <Nome> -o Data/Migrations
```

## Configuração (`src/ArgusMetadataCollector/appsettings.json`)

- **`Storage:DatabasePath`** — arquivo SQLite (relativo ao executável). Padrão `data/collector.db`. As migrações são aplicadas na inicialização.
- **`Parser:MaxDocumentBytes`** — tamanho máximo de documento XML (padrão 32 MB).
- **`Kestrel:Endpoints:Http:Url`** — endereço da API. Padrão `http://127.0.0.1:5080` (somente a própria máquina).
- **`Authentication:*`** — `Enabled` (padrão `false`) exige JWT Bearer; `JwtSecret` (≥ 32 caracteres) deve vir de variável de ambiente (`ArgusMetadataCollector_Authentication__JwtSecret`), nunca do arquivo. Habilite antes de expor a API na rede.
- **`Retention:*`** — `Enabled` (padrão `true`), `IntervalMinutes` (60) e `BatchSize` (500 mensagens por transação).
- **`Photos:Ai*`** — consulta ao Claude nas fotos em dúvida: `AiModel` (`claude-opus-5-6`), `AiTimeoutSeconds` (20) e `AiMaxCallsPerDay` (200). A chave da API é cadastrada na tela **Fotos** e fica cifrada no banco local; nunca no `appsettings.json`.
- **`DockStays:*`** — permanência por doca: `GapToleranceSeconds` (60), `MinimumDurationSeconds` (60), `MaxSilenceSeconds` (120), `IsolatedClusterSeconds` (15: relances seguidos com a vaga vazia), `ProofReachSeconds` (30: validade da foto que confirma o caminhão), `CountItemName` (`total`) e `Levels` (faixas por duração; padrão Amarelo 30 s, Laranja 2460 s, Vermelho 3360 s, Roxo 4260 s).
  - **Registros isolados** (`IsolatedMaxSeconds` 3, `IsolatedGapSeconds` 15; `IsolatedMaxSeconds: 0` desliga): uma presença de relance com a vaga vazia, como uma empilhadeira cruzando a área, não conta. Ela é ignorada quando dura menos que `IsolatedMaxSeconds`, tem a vaga vazia por ao menos `IsolatedGapSeconds` antes e depois **e** a vaga já estava vazia além da tolerância antes dela ou continua vazia além da tolerância depois. Presenças de relance com os dois lados dentro da tolerância ficam, porque são iguais às de um caminhão parado que a câmera perde e reencontra. Por isso o filtro não separa dois caminhões quando todas as pausas entre eles são menores que a tolerância.
- **`Replication:*`** — réplica no Supabase: `IntervalSeconds` (30), `LiveIntervalSeconds` (5: envio leve da última permanência de cada doca, com o mesmo cálculo do sinalizador, para o painel acompanhar a cor em segundos; 0 desliga), `BatchSize` (1000 eventos), `MaxBatchesPerCycle` (20), `RecentWindowHours` (12: permanências e alertas recalculados) e `CommandTimeoutSeconds` (60). A connection string é cadastrada na tela **Supabase**.
- **`Notifications:*`** — monitor de alertas: `PollSeconds` (15), `LookbackHours` (12), `LateGraceMinutes` (15: trocas mais antigas, como com o serviço parado, não geram e-mail), `MaxAttempts` (5) e `SendTimeoutSeconds` (60). Remetente, connection string e destinatários são cadastrados na tela **Notificações**.
- **`Overlay:*`** — contagem no vídeo: `UpdateIntervalSeconds` (2), `RefreshIntervalSeconds` (60: confere o texto na câmera e reenvia), `RequestTimeoutSeconds` (5), `StaleAfterSeconds` (30), `StaleText` (`SEM DADOS`), `DockFreeText` (`LIVRE`), `DockDisabledText` (`DESATIVADA`), `DockLevelTexts` (nome do alarme por faixa de `DockStays:Levels`), `MaxConcurrentCameras` (10) e `MaxRetryDelaySeconds` (60). Sem a seção, valem esses padrões. Ligar, regras e textos ficam na tela **Overlay**.
- **`Plates:*`** — placas do License Plate Verifier: `Enabled` (true), `TopicContains` (trechos que identificam o tópico do LPV), `IgnoreInitialized` (true), os nomes aceitos para cada campo (`PlateItems`, `CountryItems`, `RegionItems`, `AreaItems`, `DirectionItems`, `ListItems`, `ConfidenceItems`, `VehicleIdItems`, `EventTypeItems`), `StayMatchWindowSeconds` (300), `TriggeredCaptureMinutes` (120) e `TriggerIntervalSeconds` (2). Ver **Placas**.
- **`DetectionQuality:*`** — limites das checagens da tela **Qualidade**: `DefaultHours` (24), `OverCountWarnPercent` (1) e `OverCountAlertPercent` (5), `NearLimitRatio` (0,75), `SplitGapSeconds` (180), `FlickerPerHourWarn` (60) e `ShortBlipsWarn` (5).
- **`Signals:*`** — sinalizadores das docas: `UpdateIntervalSeconds` (2), `RefreshIntervalSeconds` (60: confere o aparelho e reacende o perfil), `RequestTimeoutSeconds` (5), `StaleAfterSeconds` (30), `DemoStepSeconds` (5: tempo de cada cor no teste de cores), `MaxConcurrentDevices` (10) e `MaxRetryDelaySeconds` (60). Sem a seção, valem esses padrões. Aparelhos e perfis ficam na tela **Sinalizadores**.
- **`Capture:*`** — fila (`QueueCapacity`), reconexão (`InitialReconnectDelayMs`, `MaxReconnectDelayMs` = 30 s), timeouts, keepalive (0 = metade do timeout da câmera) e `AllowBasicAuthentication` (desligado: RTSP só com Digest e, no HTTPS, Basic só com o certificado da câmera validado; ligado: Basic também no RTSP e com validação ignorada, expondo a senha).

### Credenciais

Senhas são cifradas com DPAPI no escopo da máquina e gravadas no banco (`CameraCredentials`); nunca vão para URL, log, `appsettings.json` ou argumento de linha de comando. Foi usado DPAPI de máquina em vez do Credential Manager porque o cadastro é feito por um administrador e o serviço roda em outra conta (o Credential Manager é por usuário). Consequência: qualquer processo administrativo nesta máquina consegue decifrar — restrinja a ACL da pasta `data/`.

## Retenção

- Vale por sessão e usa o **horário de recebimento no coletor**: a cada `IntervalMinutes`, mensagens com `ReceivedAtUtc` anterior a (agora − dias) são excluídas junto com seus eventos e itens, em lotes curtos para não travar a gravação da coleta.
- Sessões "sem exclusão automática" e arquivos importados nunca são excluídos automaticamente. Exportações são arquivos à parte e não são afetadas.
- Reduzir o prazo exige confirmação: `GET /api/sessions/{id}/retention-preview?retentionDays=N` mostra quantas mensagens/eventos seriam excluídos; o `PUT /api/sessions/{id}/retention` só aplica com `confirmedAffectedMessages` igual (ou maior) ao valor atual da prévia, senão responde 409 com a prévia atualizada.
- O SQLite reutiliza o espaço liberado, mas o arquivo não encolhe sozinho (VACUUM não é executado automaticamente porque bloquearia a coleta). Após a limpeza o WAL é reduzido com `wal_checkpoint(TRUNCATE)`.
- Snapshots de configuração não são excluídos (são pequenos e necessários para interpretar os eventos retidos).

## Interface web

Com o serviço rodando, abra `http://127.0.0.1:5080` no próprio servidor. A captura não depende da interface: fechar o navegador não interrompe nada. Horários são exibidos em America/Sao_Paulo.

Desenvolvimento: `cd src/argus-collector-web && bun run dev` (porta 8080, encaminha `/api` para o serviço em 5080).

## Mapeamento de docas

**Docas** vincula cenários do Object Analytics a docas. O vínculo é sempre cadastrado: cenário 1 não é a doca 1, e `ScenarioANY` (agregado) não pode ser vinculado.

- A tela lista os cenários vistos nos eventos e os nomes declarados pela câmera, só para ajudar a conferir; nenhuma doca é sugerida.
- Cada vínculo tem vigência [início, fim). O início pode ser no passado, para interpretar eventos já coletados. Vigências sobrepostas do mesmo cenário são recusadas.
- Para trocar a doca, encerre o vínculo e crie outro: os eventos antigos continuam com a doca da época. Excluir é só para vínculo cadastrado por engano.
- Na consulta e nas exportações JSONL/CSV, `dockCode` vem do vínculo vigente no horário informado pela câmera (sem ele, o de recebimento). Sem vínculo, fica vazio. Os eventos gravados não são alterados.
- Cada doca pode ser **ativada ou desativada** (card Docas, no topo da tela). Desativada, ela não gera alertas e aparece como `Desativada` na réplica (`argus.docks.enabled`); eventos e permanências continuam gravados. Sem alteração, toda doca é ativa.

## Overlay no vídeo das câmeras

A tela **Overlay** escreve no vídeo um texto livre por câmera (até 500 caracteres). Os botões da tela inserem campos que o coletor atualiza:

| Campo | Mostra |
|---|---|
| `{entradas}`, `{saidas}`, `{total}` | Contagem de pessoas da câmera; no resumo, do site |
| `{alarme:D01}` | `LIVRE`, `EM USO` (Amarelo), `EM ATENÇÃO` (Laranja), `ATRASADO` (Vermelho), `ATRASADO CRÍTICO` (Roxo), `SEM DADOS` ou `DESATIVADA` |
| `{tempo:D01}` | Tempo desde a entrada do veículo (`41 min`, `1 h 11 min`); `--` sem veículo ou sem dados |

- Qualquer câmera pode mostrar qualquer doca com cenário vinculado. Texto sem campos também vale, e a contagem de pessoas não é obrigatória.
- A doca usa o mesmo cálculo de **Permanências** (faixas e tolerância de `DockStays`), refeito a cada 10 s. Abaixo da primeira faixa (30 s) aparece `LIVRE`; depois que o veículo sai, o alarme continua até vencer a tolerância.
- A doca fica em `SEM DADOS` sem coleta, sem eventos por mais de `MaxSilenceSeconds` ou, depois de uma interrupção com veículo, até a próxima leitura.

### Contagem de pessoas

O cálculo usa só o banco local; não precisa de internet nem do Supabase. Vem **desligado**.

1. Em cada câmera, **Configurar**: para exibir a contagem, escolha quais regras de cruzamento de linha contam entrada e saída. O nome da regra só sugere o sentido; nada é escolhido automaticamente. A lista vem da coleta (a câmera publica um resumo por minuto, mesmo sem passagens) ou de **Buscar na câmera**. Só cenários de contagem por cruzamento de linha contam.
2. Em **Resumo do site**, escolha a câmera que mostra a soma. Ela pode mostrar também a própria contagem, em outra posição.
3. **Ligar overlay** e **Testar**. O usuário cadastrado da câmera precisa do perfil **Operador**.

- A contagem recomeça no horário configurado (padrão 00:00 de Brasília). Vale a regra de `docs/contagem-pessoas.sql`: só pessoas, sem repetir eventos, com tratamento do reset da câmera.
- **Zerar agora** zera o overlay de todas as câmeras na hora. Zerar o contador na própria câmera não zera o overlay: o coletor continua somando a partir do novo contador.
- O total é entradas menos saídas. No resumo, saídas acima das entradas aparecem como `--`: indica sentido trocado ou pessoas que já estavam no local. Com mais de uma câmera, o total de cada porta pode ser negativo (entra por uma, sai por outra).
- Sem conexão com a coleta por mais de 30 s, a câmera mostra `SEM DADOS`; o resumo mostra `(parcial)` enquanto faltar alguma. Linha sem passagens, com a conexão ativa, continua com o último valor.
- Cada campo diferente do texto usa um slot de texto dinâmico da Axis, em sequência a partir do primeiro slot escolhido (padrão `#D1` na câmera e `#D4` no resumo; a câmera vai até `#D16`). Se outro texto da câmera já usar um deles, o coletor acusa o conflito e não sobrescreve.
- Só os textos criados pelo coletor são alterados. Desligar o overlay os remove; excluir a câmera do cadastro antes de desligar deixa o texto no vídeo.
- Falha em uma câmera não afeta as outras nem a coleta: as tentativas se espaçam até 60 s e, na volta, vai só o valor mais recente.

## Sinalizadores das docas

A tela **Sinalizadores** acende no sinalizador de cada doca (ex.: Axis D4200-VE) o perfil de luz da situação atual. A situação é a mesma do alarme do overlay e do painel: livre, faixa da permanência (Amarelo, Laranja, Vermelho, Roxo), sem dados ou desativada. Usa só o banco local; não precisa de internet nem do Supabase.

1. No próprio aparelho, crie um perfil de luz por situação (ex.: `Verde fixo`, `Amarelo fixo`, `Laranja fixo`, `Vermelho fixo`, `Roxo fixo`).
2. Cadastre o aparelho na tela **Câmeras** com o tipo **Sinalizador**, a credencial e o certificado. O usuário precisa de permissão para a API de sirene e luz; no D4200-VE, conferir se o perfil Operador basta, senão usar o Administrador. Aparelho já cadastrado como câmera vira sinalizador pelo botão **Tornar sinalizador**, sem perder credencial, certificado nem a configuração das docas.
   - Sinalizador fica fora das listas de câmeras (Docas, Nova coleta, Overlay, Analíticos, Eventos, Permanências, Importação); não aceita coleta nem vínculo de doca; o teste de conexão pula o RTSP.
   - Para virar sinalizador, o aparelho não pode ter coleta em andamento, vínculo de doca vigente nem overlay. Usado por uma doca em Sinalizadores, não volta a ser câmera.
3. Em **Sinalizadores**, **Configurar** a doca: escolha o aparelho, **Ler perfis do aparelho** e confira o nome de cada situação. Faixa sem perfil informado usa `<faixa> fixo`.
4. **Testar** confere se todos os perfis existem no aparelho e acende a cor atual.
5. **Testar cores** acende cada perfil em sequência (livre, faixas e sem dados; `DemoStepSeconds` cada) e volta sozinho à cor real. A tela mostra qual cor deve estar acesa a cada passo; **Parar teste** interrompe. Não altera faixas, permanências nem a réplica, e vale com o sinalizador desligado.

- Só um perfil do coletor fica aceso por vez: na troca, o anterior é apagado e o novo é aceso (API de sirene e luz da VAPIX, `/axis-cgi/siren_and_light.cgi`).
- **Sem dados** (coleta parada, interrompida ou sem eventos da doca) usa o perfil escolhido; vazio apaga a luz. Com o verde, a luz indica livre mesmo que haja veículo na doca.
- **Doca desativada** e sinalizador desligado apagam a luz. Remover a configuração só é aceito depois de a luz ser apagada.
- A cada `RefreshIntervalSeconds` o coletor apaga os outros perfis que gerencia e reacende o atual: recupera o aparelho reiniciado ou alterado manualmente.
- Falha em um aparelho não afeta os outros nem a coleta: as tentativas se espaçam até 60 s; credencial, permissão ou API ausente esperam o máximo.
- Um aparelho por doca. Perfis acesos por outros sistemas no mesmo aparelho não são alterados, exceto se tiverem o mesmo nome dos configurados aqui.

## Gravação das docas (AXIS Camera Station)

A tela **Gravação** (menu Docas) faz a câmera gravar a permanência inteira de cada caminhão. O coletor liga uma **entrada virtual** da câmera (`/axis-cgi/virtualinput/activate.cgi`, AXIS OS 5.50+) enquanto a doca tem permanência e a desliga quando ela termina. No AXIS Camera Station, uma regra de ação com o gatilho *Device event > Virtual input* e a ação *Record* grava enquanto a entrada estiver ligada.

- Usa a permanência do coletor, com a tolerância de quedas: a gravação não para nas quedas de detecção, nem numa troca rápida que o coletor uniu.
- A entrada liga quando a doca entra na primeira faixa (30 s de presença); use **pré-buffer de 30 s** na regra de gravação.
- Enquanto a doca segue ocupada, o coletor religa a entrada a cada `Recording:RefreshIntervalSeconds` (20) com prazo de `Recording:HoldSeconds` (90). Se o coletor parar, a câmera desliga a entrada sozinha ao fim do prazo.
- Sem dados da doca (coleta desconectada), o coletor não desliga nem religa: a entrada desliga ao fim do prazo.
- O botão **Testar** liga a entrada por `Recording:TestSeconds` (10), para conferir a regra no Camera Station.
- A câmera precisa de credencial com o perfil Operador. Cada doca usa uma entrada diferente (1 a 64).
- A gravação por movimento do Camera Station continua como está; as duas regras convivem.

API: `GET /api/recording`, `PUT`/`DELETE /api/recording/docks/{doca}`, `POST /api/recording/docks/{doca}/test` (502 quando a câmera não responde).

## Placas (AXIS License Plate Verifier)

A tela **Placas** mostra as leituras do AXIS License Plate Verifier (LPV). Elas chegam pelo mesmo stream de eventos ONVIF das outras câmeras: a coleta da câmera com o LPV precisa estar rodando e receber o tópico do aplicativo (sem filtro de tópico, ou com o tópico do LPV no filtro; confira em **Eventos declarados**).

- O coletor separa a leitura de cada evento cujo tópico contém um dos trechos de `Plates:TopicContains` e que traz a placa. Os nomes dos campos variam com a versão do aplicativo e ficam em `Plates:*Items`: vale o primeiro nome encontrado, sem diferenciar maiúsculas, em Data, depois Key, depois Source. O evento completo continua gravado em **Eventos**.
- Cada evento do LPV vira uma linha (nova leitura, correção, saída): o mesmo veículo pode aparecer mais de uma vez. Eventos `Initialized` (estado enviado ao conectar) são ignorados.
- **Avulsa:** sem vínculo, a leitura fica registrada com a câmera, a área, a direção, a lista e a confiança.
- **Ligada à doca:** em **Placas ligadas às docas**, ligue a câmera com o LPV (e opcionalmente uma área dela) a uma doca que já tenha cenário vinculado. O vínculo tem vigência, como em Docas; o vínculo da área vence o de qualquer área. Criar, encerrar ou excluir um vínculo refaz a doca das leituras já gravadas.
  - A placa aparece na permanência da doca (tela **Permanências**, coluna Placa): vale a leitura mais recente até 300 s antes da entrada (nunca antes da saída da permanência anterior da mesma doca); sem ela, a primeira leitura depois da entrada, até 300 s. "N placas lidas" indica mais de uma placa diferente na doca durante a permanência.
  - **Iniciar a coleta da doca:** quando a placa é lida, as câmeras da doca que estiverem sem coleta em andamento começam uma coleta de `TriggeredCaptureMinutes` (120 min), com as opções da última coleta da câmera. Câmera com coleta em andamento não muda. Leituras anteriores ao início do serviço não disparam.
- **Separar placas dos eventos gravados** cria as leituras de eventos coletados antes da 1.0.22 ou antes de ajustar `Plates:*`, sem mudar as existentes.
- A limpeza dos eventos antigos (retenção) não apaga as leituras de placa.
- Supabase: `argus.plate_reads` e `argus.plate_dock_links`, criadas pelo coletor com o usuário administrador. `docs/placas-lpv.sql` cria as views `v_plate_reads` e `v_dock_stay_plates` e libera a leitura por site **só com login** (placa é dado pessoal); o painel sem login não vê placas. Com o acesso restrito, rode de novo `docs/acesso-coletor-restrito.sql` depois do `placas-lpv.sql`; até lá, as placas ficam só no coletor e o restante da réplica segue.

## Qualidade da detecção

A tela **Qualidade** aponta problemas na detecção de cada doca, com regras fixas sobre os eventos já gravados no banco local. Não usa internet e não altera permanências, cores nem alertas. Atualiza a cada minuto.

| Achado | Quando aparece | O que costuma ser |
|---|---|---|
| Mais de um veículo na vaga | a contagem passa de 1 por 1% do tempo ocupado ou mais (alerta a partir de 5%) | área de inclusão alcançando vizinhos; o que conta é o centro do veículo, e área de exclusão fora da de inclusão não tem efeito |
| Queda perto do limite | a maior queda de detecção chega a 75% da tolerância | uma queda um pouco maior corta a permanência |
| Possível corte | uma permanência recomeça até 180 s depois da anterior | o mesmo caminhão cortado, ou uma troca rápida: conferir a gravação |
| Detecção instável | 60 quedas por hora de ocupação ou mais | a câmera perde o veículo parado; a tolerância absorve |
| Ocupações curtas | 5 ou mais ocupações abaixo da duração mínima | veículos cruzando a vaga |
| Dados interrompidos | permanência encerrada por falta de eventos | rede ou coleta da câmera |
| Sem dados | nenhuma contagem no período | coleta parada ou cenário sem vínculo |

- A contagem da doca é a maior entre os cenários vinculados a ela. Trechos sem dados por mais de 120 s não entram nas somas.
- `GET /api/quality?from=&to=&dockCode=` devolve as mesmas medidas e os achados.

## Turnos e turmas

A tela **Turnos e turmas** define os turnos, as turmas de cada um e a escala. A configuração **não fica no coletor**: é lida e gravada no Supabase, pela mesma conexão da réplica (menu **Supabase**), e vale para as pesquisas do painel. Sem conexão com o Supabase a tela avisa e a coleta segue normalmente.

- **Turno**: código, nome e início (`HH:mm`, Brasília). Cada turno vai até o início do próximo. Proposta inicial: dia 06:00 e noite 18:00.
- **Turmas** do turno, na ordem do revezamento, e como a turma de cada dia é definida:

| Opção | Como funciona |
|---|---|
| Revezam | Ciclo fixo: cada turma fica `Dias seguidos` dias. Na **data de referência** trabalhou a primeira turma da lista |
| Trabalham juntas | Todas as turmas do turno, todos os dias; a permanência conta para cada uma |
| Informada dia a dia | Sem padrão: a turma é informada na escala; dia sem informação fica sem turma |

- **Vale a partir de**: cada gravação é uma versão com data de início. O que aconteceu antes continua classificado pela versão anterior.
- **Escala dos próximos 14 dias**: mostra a turma de cada turno e permite **ajustar** um dia (troca ou folga). O ajuste vale sobre o revezamento.
- **Histórico**: as últimas 30 alterações, com data e hora.

Regras da classificação (iguais no coletor, `ShiftCalculator`, e no Supabase, `public.turno_turma`):

- A permanência pertence ao turno e à turma do momento da **entrada** do caminhão.
- O turno que atravessa a meia-noite vale pela data em que começou: uma entrada às 02:30 do dia 18 é do turno da noite do dia 17.

No Supabase, rode `docs/turnos-turmas.sql` (desfazer: `docs/turnos-turmas-desfazer.sql`). Ele cria:

- `public.turno_turma(coletor, instante)`: data do turno, turno e turmas.
- `public.v_stays_turno`: `v_dock_stays` com turno e turma.
- `public.pesquisa_permanencias(p_de, p_ate, p_site, p_doca, p_turno, p_turma, p_hora_de, p_hora_ate, p_so_caminhoes)`: datas do turno, `p_ate` inclusivo, até 93 dias; a faixa de hora pode atravessar a meia-noite.
- `public.resumo_turnos(p_de, p_ate, p_site, p_doca, p_so_caminhoes)`: totais por turno e turma (mediana e média só das concluídas).

Tabelas (`argus.shift_configs`, `argus.shift_overrides`, `argus.shift_config_log`): o coletor as cria quando o usuário do banco pode criar; com acesso restrito, o script as cria e é preciso rodar `docs/acesso-coletor-restrito.sql` de novo. A configuração é por coletor (`collector_id`).

API: `GET /api/shifts`, `PUT`/`DELETE /api/shifts/versions/{yyyy-MM-dd}`, `PUT`/`DELETE /api/shifts/overrides/{yyyy-MM-dd}/{turno}`. Supabase fora do ar: 502.

**Indicadores por turno e turma:** `docs/indicadores-turnos.sql` faz `kpi_docas`, `heatmap_docas`, `pareto_excessos` (e as versões `_site`) e o relatório semanal usarem os turnos configurados, e acrescenta o parâmetro opcional `p_turma` e a dimensão `turma` do Pareto. Onde não há configuração válida continua o turno antigo, mostrado como `A (8 h)`, `B (8 h)` e `C (8 h)`. Depois dele, não rode de novo `indicadores-eficiencia.sql` nem `permanencias-suspeitas.sql` inteiros; para voltar, use `docs/indicadores-turnos-desfazer.sql`. `public.turnos_configurados(site)` devolve a configuração em vigor, para a legenda do painel.

## Eventos declarados e filtros de tópico

**Câmeras → Eventos → Consultar câmera** chama `GetEventInstances` em `/vapix/services` (HTTPS com a validação TLS da câmera e credencial Digest ou Basic). A resposta original é gravada sempre que muda; consultas sem mudança só atualizam a data de confirmação. A tela lista cada tópico com o nome amigável, a expressão de filtro, se tem estado e os itens Source/Key/Data declarados.

Falhas aparecem separadas: rede, certificado, autenticação, API não suportada e resposta inválida. A última descoberta gravada continua valendo.

Filtros da coleta (`eventtopic`):

- A câmera espera os prefixos `onvif:` e `axis:`. `tns1:` e `tnsaxis:` (usados nas mensagens e declarações) são convertidos automaticamente; outros prefixos são recusados.
- `//.` no fim inclui o tópico e os subtópicos. Sem ele, entra só o tópico exato.
- Na **Nova coleta**, os filtros podem ser escolhidos da lista declarada. Na revisão, cada filtro é conferido com a última descoberta. Para iniciar mesmo com filtro sem correspondência, ou sem nenhuma descoberta, é preciso confirmar o aviso. Sintaxe inválida impede o início.

## Certificado HTTPS

O teste de conexão (tela **Câmeras** → **Testar**, ou `camera test` na CLI) roda RTSP e HTTPS/VAPIX com etapas separadas. No HTTPS: rede, certificado, autenticação (Digest, ou Basic quando o certificado apresentado for validado, mesmo com "ignorar validação" marcado: o AXIS OS recente oferece só Basic no HTTPS; com certificado não validado, Basic só com `Capture:AllowBasicAuthentication`) e API (`basicdeviceinfo.cgi` e `apidiscovery.cgi`).

A validação é sempre ativa. Câmeras Axis costumam vir com certificado autoassinado, que é rejeitado até ser cadastrado:

1. **Testar** mostra o certificado apresentado (titular, emissor, validade, IPs/nomes e SHA-256) e os motivos da rejeição.
2. Confira a impressão SHA-256 com a da câmera (página *System → Security → Certificates* da câmera) e use **Usar este certificado**.

Opções por câmera (**Certificado**, ou `PUT /api/cameras/{id}/tls`):

| Opção | Efeito |
|---|---|
| Certificado da própria câmera | Aceito exatamente esse certificado, mesmo que o IP não conste nele |
| Certificado da autoridade (CA) | Aceita certificados emitidos por ela, desde que o nome/IP confira |
| Ignorar validação | Só para diagnóstico; aparece como "Validação ignorada" no cadastro e "Ignorado" no teste, com os erros que seriam apontados |

PEM com chave privada é recusado. Nada disso altera a validação de outras câmeras.

## Exportação

Na tela **Eventos**, botão **Exportar**: usa os filtros aplicados, sem paginação, e mostra as quantidades antes do download.

| Formato | Conteúdo |
|---|---|
| JSONL | Um evento por linha: UtcTime, tópico e operação originais ao lado dos interpretados; itens Source/Key/Data na ordem recebida, nomes repetidos preservados |
| CSV | UTF-8 com BOM, separador `;`, horários em UTC e em Brasília. Valores iniciados por `= + - @` recebem `'` na frente para não virarem fórmula (o valor exato fica no JSONL); itens em JSON |
| ZIP | `messages/<id>.xml` com os bytes exatamente como recebidos + `manifest.json` (SHA-256, origem, sessão, status de parsing, eventos na mensagem) |

- A quantidade é fixada no início (cabeçalho `X-Export-Records`); o que a coleta gravar durante o download fica de fora.
- No ZIP, filtro de cenário/tópico/operação/horário da câmera seleciona as mensagens com ao menos um evento correspondente, cada uma inteira. Sem esses filtros, entram todas as mensagens da sessão/câmera/período, inclusive as não interpretadas.
- Arquivos exportados são cópias: a retenção não os apaga.

## Permanência por doca

**Permanências** calcula quanto tempo cada doca ficou ocupada, a partir da contagem de objetos (`total`) dos cenários vinculados em **Docas**, sem depender dos alertas de tempo da câmera. Nada é gravado: o cálculo é feito na consulta.

- A doca está ocupada quando qualquer cenário vinculado a ela conta ao menos um objeto.
- Quedas a zero de até a **tolerância** (padrão 60 s) não encerram a permanência: absorvem perdas de detecção do veículo parado, que chegaram a 39 s em 17/12/2026 (com 30 s a permanência era cortada). A doca só é dada como livre 60 s depois da saída, e trocas de veículo em menos de 60 s são unidas. Ocupações menores que a **duração mínima** (padrão 60 s) são descartadas e contadas no resumo. Os dois valores podem ser alterados na tela a cada cálculo.
- A **faixa** (Amarelo, Laranja, Vermelho, Roxo) sai da duração calculada.
- Situação: *encerrada* (esvaziou), *em andamento* (ocupada no último dado; duração mínima conhecida) ou *dados interrompidos* (mais de 120 s sem eventos dos cenários; fim real desconhecido). *Início incerto*: começou na primeira leitura do período ou após interrupção.
- Os eventos `Initialized` não entram: repetem o estado com o horário da última mudança, que pode ser de dias antes.
- O período usa o horário de recebimento (até 31 dias); os horários das permanências são os da câmera.

## Réplica no Supabase

O SQLite local continua sendo o banco principal; a réplica copia os dados para o Postgres do Supabase em segundo plano. Sem internet, os dados ficam pendentes e são enviados quando a conexão volta, sem duplicar.

1. No Supabase: **Connect → Session pooler**, copie a URI e troque `[YOUR-PASSWORD]` pela senha do banco. O pooler funciona em IPv4; a conexão direta (`db.<projeto>.supabase.co`) exige IPv6.
2. Na tela **Supabase**: cole a connection string, salve e clique em **Testar e criar estrutura**. As tabelas são criadas no esquema `argus`.
3. Marque **Enviar os dados ao Supabase** e salve.

- A connection string é gravada cifrada (DPAPI) e nunca é devolvida, exibida ou registrada em log.
- Fora de localhost a conexão exige TLS com certificado validado. Se o teste acusar certificado, baixe o certificado do projeto (Database → Settings → SSL Configuration) e cole em **Certificado raiz**.
- **Acesso restrito (1.0.12):** para separar clientes no mesmo projeto, cada coletor pode usar um usuário próprio do banco, criado com `docs/acesso-coletor-restrito.sql`. Com ele, o coletor não cria tabelas e só grava e lê os próprios dados. O usuário fica ligado ao primeiro coletor que o usar.
- O esquema `argus` não é exposto pela API REST do Supabase e tem RLS ligado sem políticas: só o usuário do banco lê e grava.
- Tabelas: `collectors`, `cameras`, `dock_mappings`, `capture_sessions`, `metadata_events` (itens em `items` jsonb), `dock_stays`, `dock_notifications`, `plate_reads` e `plate_dock_links` (1.0.22). Todas as chaves incluem `collector_id`, que identifica a instalação.
- Eventos são enviados em ordem e uma única vez. Câmeras, vínculos e sessões são espelhados a cada ciclo. Permanências e alertas das últimas 12 h são recalculados e atualizados (as abertas avançam até fechar). Se o recálculo mudar a entrada de uma permanência que atravessa o início dessa janela (troca de versão ou de configuração), a linha com a entrada antiga é removida.
- Não são enviados: mensagens brutas (XML), credenciais, certificados e configurações de e-mail. A retenção local não apaga dados no Supabase.
- Volume: cerca de 1 KB por evento; com a D01 (~100 mil eventos por dia), ~100 MB por dia.

## Alertas por e-mail

**Notificações** configura o envio pelo Azure Communication Services (mesmo padrão dos serviços R&M): remetente verificado e connection string (`endpoint=https://…;accesskey=…`). A connection string é gravada cifrada (DPAPI), nunca é devolvida pela API, exibida ou registrada em log. O botão **Testar** envia um e-mail com a configuração gravada.

- O serviço verifica as docas a cada 15 s com o mesmo cálculo de **Permanências** (vínculos, tolerância e duração mínima) e envia um e-mail ao entrar em Amarelo, Laranja, Vermelho e Roxo, e outro quando a doca é liberada, com a duração e a faixa máxima.
- A troca acontece em início + limite da faixa, nunca antes da duração mínima (com os padrões, o Amarelo sai 60 s após a chegada). A liberação sai quando a doca fica vazia por mais que a tolerância.
- Cada troca gera no máximo um e-mail, inclusive após reinício. Só trocas posteriores à ativação geram e-mail. Com dados parados há mais de 120 s, a faixa não avança e não há alerta de liberação.
- Destinatários por doca; docas sem lista própria usam a lista geral. Sem nenhum, o alerta fica no histórico como "sem destinatários".
- Falhas de envio são tentadas de novo até 5 vezes (30 s, 1 min, 2 min…). O histórico mostra cada alerta e a situação do envio.

## API local

Com o serviço rodando: Swagger em `http://127.0.0.1:5080/swagger`. Respostas no envelope `ApiResponse` (`success`, `message`, `data`, `count`, `traceId`), datas em UTC (ISO 8601), enums como texto.

| Recurso | Endpoints |
|---|---|
| Diagnóstico (anônimo) | `GET /api/diagnostics/health`, `GET /api/diagnostics/storage` |
| Câmeras | `GET/POST /api/cameras`, `GET /api/cameras/{id}`, `PUT /api/cameras/{id}/credential`, `POST /api/cameras/{id}/test`, `PUT /api/cameras/{id}/tls`, `POST /api/cameras/{id}/event-declarations/discover`, `GET /api/cameras/{id}/event-declarations`, `GET /api/cameras/{id}/event-declarations/{snapshotId}/raw`, `POST /api/cameras/{id}/event-topics/check`, `GET /api/cameras/{id}/scenarios` |
| Docas | `GET/POST /api/dock-mappings`, `POST /api/dock-mappings/{id}/end`, `DELETE /api/dock-mappings/{id}`, `GET /api/docks`, `PUT /api/docks/{codigo}/enabled` |
| Supabase | `GET/PUT /api/replication`, `POST /api/replication/test` (cria a estrutura), `POST /api/replication/run` (envia agora) |
| Notificações | `GET/PUT /api/notifications/channel`, `POST /api/notifications/test`, `GET/POST /api/notifications/recipients`, `DELETE /api/notifications/recipients/{id}`, `GET /api/notifications` (histórico) |
| Permanências | `GET /api/dock-stays`, `GET /api/dock-stays/export/csv` (câmera, doca, `from`, `to`, `gapToleranceSeconds`, `minimumDurationSeconds`) |
| Sessões | `GET/POST /api/sessions`, `GET /api/sessions/{id}`, `POST /api/sessions/{id}/stop`, `GET /api/sessions/{id}/segments`, `GET /api/sessions/{id}/incidents`, `GET /api/sessions/{id}/retention-preview`, `PUT /api/sessions/{id}/retention` |
| Eventos | `GET /api/events` (sessão, câmera, cenário, tópico, operação, período por recebimento ou horário da câmera, paginado), `GET /api/events/raw/{rawMessageId}` (original byte a byte), `GET /api/events/export/summary`, `GET /api/events/export/{jsonl\|csv\|raw-zip}` |
| Importação | `POST /api/imports/xml`, `POST /api/imports/configuration` (multipart, campo `file`) |

A senha da câmera só entra por `PUT .../credential`; nunca é devolvida nem logada (o log de requisições não registra corpo). `GET /api/sessions/{id}` separa conexão ativa (`live.connected`, `live.lastVerifiedAtUtc`) de recepção recente (`live.lastDocumentAtUtc`).

## Linha de comando (no servidor Windows)

O mesmo executável administra cadastros e sessões; o serviço em execução aplica início/encerramento em até 2 s.

```powershell
cd C:\Services\ArgusMetadataCollector
.\ArgusMetadataCollector.exe camera add --name "Doca P3285" --host 172.16.0.222
.\ArgusMetadataCollector.exe camera credential --name "Doca P3285" --user root      # pede a senha
.\ArgusMetadataCollector.exe camera test --name "Doca P3285"                        # rede / autenticação / track
.\ArgusMetadataCollector.exe session start --camera "Doca P3285" --duration 10m --retention-days 30
.\ArgusMetadataCollector.exe session list
.\ArgusMetadataCollector.exe session stop --id 1
.\ArgusMetadataCollector.exe import xml .\eventsAxis2.xml
```

Opções de `session start`: `--duration 15m|2h|1d`, `--until "2026-12-11 18:00"` (America/Sao_Paulo se sem fuso) ou `--continuous`; `--retention-days N` ou `--no-retention`; `--analytics` (adiciona `analytics=polygon`); `--topic <expressão>` (repetível, vai no parâmetro `eventtopic`); `--include-xinternal`.

Sem `--topic`, a câmera envia **todos** os eventos; mensagens contendo apenas `xinternal_data` são descartadas e contadas como "excluídas", a menos que `--include-xinternal` seja usado.

### Validação pendente na câmera real

1. `camera test` deve mostrar Rede/Autenticação/Track OK.
2. Coleta de 10 minutos (`--duration 10m`) comparando tipos de evento com o Metadata Monitor.
3. Sintaxe do `eventtopic` e o perfil `--analytics` (presença de `tt:Frame`) — não confirmados.

## Publicar e instalar como Windows Service

Na máquina de build (requer Bun ou Node para a interface):

```powershell
cd src/argus-collector-web; bun install; bun run build; cd ../..
dotnet publish src/ArgusMetadataCollector -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -o publish/win-x64
```

O build da interface vai para `src/ArgusMetadataCollector/wwwroot` e entra no `publish/`. Sem esse passo o serviço funciona normalmente, só sem interface.

Copie a pasta `publish/win-x64/` (ou extraia o ZIP) para o servidor Windows alvo (ex.: `C:\Services\ArgusMetadataCollector`). O pacote é self-contained: não precisa de .NET nem de SQLite instalados.
Depois, **abra o PowerShell como Administrador** e:

```powershell
cd C:\Services\ArgusMetadataCollector\scripts
.\install-service.ps1
```

Para conta de domínio:

```powershell
.\install-service.ps1 -ServiceAccount 'MYDOMAIN\svc_ArgusMetadataCollector'
```

O script pedirá a senha. Por padrão, o serviço é instalado como **Automatic
(Delayed Start)** com recuperação automática (3 reinícios escalonados).

Inicie manualmente após validar o `appsettings.json`:

```powershell
Start-Service ArgusMetadataCollector
Get-Content logs\ArgusMetadataCollector-Main-*.log -Wait -Tail 50
```

## Desinstalar

```powershell
cd C:\Services\ArgusMetadataCollector\scripts
.\uninstall-service.ps1
```

## Logs

- `logs/ArgusMetadataCollector-Main-<data>.log` — log principal (conexões, sessões, incidentes).
- Event Viewer → Windows Logs → Application, source `ArgusMetadataCollector` — apenas avisos e erros.

Arquivos antigos são removidos automaticamente após 30 dias.

---

© 2026 R&M Tecnologia
