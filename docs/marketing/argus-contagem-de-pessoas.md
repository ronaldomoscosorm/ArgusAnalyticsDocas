# Argus Contagem de Pessoas

**Quem entrou, quem saiu, quantos estão lá dentro. Na tela da câmera, agora.**

---

## Em uma frase

O Argus Contagem de Pessoas usa a linha virtual de contagem das câmeras Axis (Crossline) para registrar cada
entrada e cada saída. Ele mostra o total direto no vídeo e guarda o histórico por hora, por dia e por local.

## O problema

Saber quantas pessoas passaram por uma porta parece simples, até ser preciso fazer isso todo dia:

- contador manual erra, cansa e não fica registrado;
- catraca e sensor dedicado custam caro e exigem obra;
- o número fica num aparelho isolado, sem histórico nem comparação;
- quem está no monitoramento não vê o total junto com a imagem.

## A solução

A câmera já sabe contar quem cruza uma linha, nos dois sentidos. O Argus pega essa contagem, separa entradas e
saídas, calcula o saldo e faz duas coisas ao mesmo tempo:

1. **Escreve no vídeo:** entradas, saídas e total aparecem na imagem da câmera, com um resumo do site inteiro em uma
   delas.
2. **Guarda o histórico:** por hora, por dia e por local, para relatórios e painéis.

Sem sensor novo, sem obra, aproveitando a câmera que já está instalada.

## Como funciona

1. **Na câmera:** desenhe a linha de contagem no analítico Axis, uma regra para entrada e outra para saída.
2. **No Argus:** escolha quais regras contam entrada e saída em cada câmera e qual câmera mostra o resumo do site.
3. **Ligue o overlay:** o total passa a aparecer no vídeo e é atualizado a cada poucos segundos.
4. **Acompanhe:** totais do dia, gráfico por hora e histórico por local.

## Recursos

- **Entradas, saídas e saldo** por porta e por site.
- **Overlay no vídeo** da câmera, com o resumo do site numa câmera à sua escolha.
- **Só pessoas:** a contagem filtra a classe de objeto, sem misturar veículos.
- **Zera no horário que você define** (padrão: meia-noite), ou na hora, com um clique.
- **Contagem à prova de falhas:**
  - se a coleta cair, as passagens do intervalo são recuperadas pelo total acumulado da câmera e marcadas como de horário aproximado;
  - se o contador da câmera for zerado, o Argus continua somando sem perder nada.
- **Aviso de dado desatualizado:** sem comunicação por mais de 30 segundos, o vídeo mostra "SEM DADOS", em vez de um número velho.
- **Funciona sem internet:** o overlay usa só o servidor local.
- **Histórico na nuvem** por site, com acesso restrito a usuários autorizados.
- **Não interfere em outros textos da câmera:** só altera o que ele mesmo criou.

## Onde usar

- **Portarias e acessos de funcionários:** fluxo por turno e horário de pico.
- **Refeitórios e áreas comuns:** quantas pessoas passaram e em que horário.
- **Lojas e shoppings:** fluxo de visitantes por entrada e por hora.
- **Eventos e espaços com controle de lotação:** acompanhamento do saldo entre entradas e saídas.

*O saldo é entradas menos saídas e indica a presença aproximada. Para controle formal de lotação, combine com os
procedimentos do local.*

## Integrações

- Câmeras Axis com contagem por cruzamento de linha (Object Analytics).
- Histórico em banco na nuvem, para painéis e relatórios.
- Funciona junto com o Argus Doca Inteligente na mesma instalação.

**Usa outro sistema? A gente integra.**

## Perguntas frequentes

**Preciso comprar sensor ou catraca?**
Não. A câmera Axis com analítico de contagem faz a detecção.

**E se uma pessoa entrar por uma porta e sair por outra?**
O resumo do site soma todas as portas. Cada porta mostra o próprio saldo, que pode ficar negativo, e isso é esperado.

**O que acontece se a rede cair?**
O vídeo indica "SEM DADOS". Quando a coleta volta, as passagens do intervalo são recuperadas e ficam marcadas como de horário aproximado.

**Quem vê os números?**
No vídeo, quem acompanha a câmera. No histórico, só usuários com acesso ao site.

## Chamada final

**Conte com a câmera que você já tem.**

Agende uma demonstração: comercial@rmtecho.com.br · www.rmtecho.com.br

---

*Marcas citadas pertencem aos seus respectivos titulares.*

## Pendências antes de publicar

- [a confirmar] Overlay validado só com câmera simulada. Validar em câmera real antes de divulgar.
- [a confirmar] Contagem: conferida com coleta real. Medir a precisão em campo antes de citar qualquer percentual.
- [a preencher] Página de histórico no painel web: em desenvolvimento (fase 3 do painel). Até lá, o histórico fica na
  tela Analíticos do coletor e no banco.
- [a preencher] Imagem real do overlay no vídeo, com local fictício, para ilustrar.
- [a preencher] Nome comercial do módulo ("Argus Contagem de Pessoas" é proposta).
