# Argus Coletor de Metadados

**Sua câmera já sabe o que acontece. O Argus guarda, organiza e entrega.**

---

## Em uma frase

O Argus Coletor de Metadados lê os eventos de analítico das câmeras Axis em tempo real, guarda tudo num banco
local, seguro e auditável, e transforma esses dados em informação para a operação: ocupação, contagens, alertas,
relatórios e painéis.

## O problema

Câmeras com analítico embarcado detectam veículos, pessoas, cruzamentos de linha e ocupação o dia inteiro. Mas, na
maioria das instalações, esses eventos:

- ficam presos na câmera ou no gravador;
- somem quando a rede cai;
- não viram histórico, indicador nem relatório;
- dependem de alguém olhando a tela para virar decisão.

Ou seja: a inteligência já está paga e instalada, mas quase ninguém a aproveita.

## A solução

O Argus se conecta às câmeras pelo fluxo de metadados (RTSP/ONVIF), registra cada evento com horário da câmera e
horário de recebimento e mantém tudo num banco local. A partir dele, calcula o que interessa ao negócio:
permanência em docas, entradas e saídas de pessoas, ocupação de áreas, ativações de regras.

**Funciona mesmo sem internet.** O banco local é o principal. A nuvem é uma réplica opcional, para painéis e relatórios
de qualquer lugar.

## Como funciona

1. **Instale:** um serviço Windows completo, sem dependências extras, roda num servidor ou computador da unidade.
2. **Cadastre as câmeras:** o Argus testa rede, certificado e credencial, etapa por etapa, e diz exatamente o que falta.
3. **Descubra os eventos:** consulta a câmera e lista os analíticos disponíveis, com nomes amigáveis.
4. **Colete:** sessões de captura com reconexão automática. Se a câmera ou a rede cair, ele volta sozinho.
5. **Use os dados:** telas, exportações, réplica na nuvem, alertas e painéis.

## Recursos

- **Coleta contínua por câmera,** com reconexão automática e registro de cada sessão.
- **Descoberta de eventos:** lista o que cada câmera publica, sem configuração às cegas.
- **Analíticos por regra:** contagem, ocupação, estado e ocorrências, por hora ou por dia, de qualquer câmera.
- **Exportação** em JSONL, CSV e ZIP, por período e por câmera.
- **Retenção configurável,** com prévia do que será apagado antes de confirmar.
- **Réplica na nuvem** (PostgreSQL/Supabase) para painéis web e relatórios.
- **Separação por cliente e site:** cada unidade enxerga só os próprios dados.
- **Interface web em português,** servida pelo próprio serviço.
- **Módulos prontos:** gestão de docas e contagem de pessoas com overlay no vídeo.

## Segurança desde o projeto

- **Senhas das câmeras cifradas** no servidor. Nunca aparecem em tela, log ou exportação.
- **Validação de certificado** nas conexões HTTPS. Exceções só por decisão explícita, câmera a câmera.
- **Acesso restrito na nuvem:** cada coletor pode usar um usuário de banco próprio, que só grava e lê os dados da sua instalação.
- **Rastreabilidade:** cada evento guarda a câmera, a sessão, o horário de origem e o de recebimento.

## Para quem é

- Centros de distribuição e operações logísticas.
- Indústrias com pátio, docas e portarias.
- Varejo, shoppings e espaços com controle de fluxo de pessoas.
- Integradores de segurança eletrônica que querem entregar mais valor com as câmeras que já instalam.

## Integrações

- Câmeras Axis com analíticos embarcados (Object Analytics e outros eventos ONVIF).
- Banco PostgreSQL na nuvem para painéis e relatórios.
- E-mail para alertas.

**Usa outro sistema? A gente integra.**

## Perguntas frequentes

**Preciso trocar as câmeras?**
Não, se elas já forem Axis com analítico. O Argus aproveita o que a câmera já detecta.

**E se a internet cair?**
A coleta continua normalmente no banco local. A réplica na nuvem retoma de onde parou quando a conexão volta.

**Os dados de uma unidade aparecem para outra?**
Não. A separação por cliente e site é feita no banco, e cada usuário vê só o que foi liberado para ele.

**Dá para levar os dados para outro sistema?**
Sim: por exportação, pela API local ou pela réplica em banco de dados.

## Chamada final

**Suas câmeras já trabalham o dia inteiro. Comece a usar o que elas veem.**

Agende uma demonstração: comercial@rmtecho.com.br · www.rmtecho.com.br

---

*Marcas citadas pertencem aos seus respectivos titulares.*

## Pendências antes de publicar

- [a preencher] Telas reais em homologação, com dados fictícios, para ilustrar a página.
- [a preencher] Confirmar o nome comercial do módulo ("Argus Coletor de Metadados" é proposta).
- [a confirmar] Alertas por e-mail: implementados, mas o envio real ainda não foi validado em campo.
- [a confirmar] Requisitos mínimos do servidor para divulgar.
