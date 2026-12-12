# Argus Doca Inteligente

**Cada minuto parado na doca tem custo. Agora ele tem cor, nome e relatório.**

---

## Em uma frase

O Argus Doca Inteligente usa as câmeras da doca para saber, em tempo real, quais docas estão ocupadas e há quanto
tempo. Ele avisa antes de o atraso virar custo e entrega os indicadores para a gestão decidir com dados.

## O problema

Na expedição e no recebimento, a doca é o gargalo que ninguém vê com precisão:

- o caminhão encostou, mas ninguém sabe exatamente quando;
- a carga demorou, mas não há registro para mostrar onde travou;
- a fila do pátio cresce enquanto uma doca fica livre sem ninguém perceber;
- a cobrança de estadia chega e a empresa não tem como conferir.

Planilha e apontamento manual não acompanham o ritmo da operação.

## A solução

A câmera detecta o caminhão na doca. O Argus transforma essa detecção em **permanência**: hora de entrada, hora de
saída, duração e situação. Tudo aparece num painel ao vivo, com cores que dizem na hora onde agir.

| Cor | Quando |
|---|---|
| Verde | Doca livre |
| Amarelo | Caminhão encostado |
| Laranja | Passou de 41 minutos |
| Vermelho | Passou de 56 minutos |
| Roxo | Passou de 71 minutos |

*Faixas configuráveis conforme a operação.*

## Como funciona

1. **A câmera detecta:** o analítico da câmera Axis identifica o veículo na área da doca.
2. **O Argus mede:** calcula a permanência e tolera falhas rápidas da detecção, para uma oscilação de segundos não
   zerar o tempo.
3. **O painel mostra:** situação de cada doca ao vivo, em cores, com o tempo correndo.
4. **A gestão analisa:** indicadores, mapa de calor, Pareto dos atrasos e relatório semanal automático.

## Recursos

- **Painel ao vivo,** com visão de comando, maquete e radar do pátio.
- **Histórico de permanências** por doca e período, com entrada, saída, duração e nível atingido.
- **Linha do tempo** da detecção da câmera, para entender cada caso.
- **Indicadores de eficiência:**
  - mediana e P90 da permanência ("90% dos caminhões saem em até…");
  - ocupação e tempo livre de cada doca;
  - intervalo entre caminhões;
  - percentual acima do limite.
- **Por turno e por doca,** com totais da operação.
- **Mapa de calor** por dia da semana e hora: onde estão os picos e as docas ociosas.
- **Pareto dos excessos:** quais docas, turnos ou horários concentram os atrasos.
- **Relatório semanal automático,** com comparação com a semana anterior e versão para impressão ou PDF.
- **Ativar e desativar docas** pelo painel, sem chamar o suporte.
- **Várias unidades:** cada cliente e site com os próprios dados.

## Por que isso importa

- **Estadia sob controle:** a legislação do transporte rodoviário de cargas prevê prazo para carga e descarga e
  cobrança de estadia depois dele (Lei 11.442/2007, com a redação da Lei 13.103/2015). Com o registro de entrada e
  saída de cada caminhão, a empresa tem base para acompanhar prazos e conferir cobranças.
  *Recomendamos validar com o jurídico o uso desses registros em cada contrato.*
- **Menos fila, mais giro:** doca livre com caminhão esperando aparece na hora.
- **Decisão com dado:** dimensionamento de equipe, turnos e janelas de agendamento a partir do que realmente acontece.

## Para quem é

- Centros de distribuição e operadores logísticos.
- Indústrias com expedição e recebimento.
- Varejo com centrais de abastecimento.
- Transportadoras que operam docas próprias.

## Integrações

- Câmeras Axis com Object Analytics.
- Painel web, acessível de qualquer lugar.
- Dados disponíveis para sistemas de gestão de armazém e de pátio.

**Usa outro sistema? A gente integra.**

## Perguntas frequentes

**Preciso de sensor na doca?**
Não. A câmera com analítico faz a detecção. Sensores de porta podem ser somados para ainda mais precisão.

**E se a câmera perder o caminhão por um instante?**
O Argus tolera quedas curtas da detecção e mantém a mesma permanência, sem zerar o tempo.

**Funciona sem internet?**
A coleta e o cálculo continuam no servidor local. O painel web atualiza quando a conexão volta.

**Consigo ver mais de uma unidade?**
Sim. Cada cliente e site tem os próprios dados, e cada usuário vê só o que foi liberado para ele.

## Chamada final

**Pare de adivinhar o que acontece na doca.**

Agende uma demonstração: comercial@rmtecho.com.br · www.rmtecho.com.br

---

*Marcas citadas pertencem aos seus respectivos titulares.*

## Pendências antes de publicar

- [a preencher] Telas reais do painel, dos indicadores e do relatório, com dados fictícios.
- [a confirmar] Login por usuário e seleção de unidade no painel: em implantação. Divulgar só depois de entregue.
- [a confirmar] Alertas por e-mail a cada troca de faixa: implementados, mas desligados e sem validação de envio real.
- [a confirmar] Argumento da estadia: validar o texto com o jurídico antes de publicar.
- [a preencher] Nome comercial do módulo ("Argus Doca Inteligente" é proposta, a partir do nome atual "Argus - Doca").
