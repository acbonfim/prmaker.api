# 0117 — Tratamento do card sem depender do "Analisar bug"

Pedido do usuário (2026-12-02, card 79155):

> observe que no card 79155, eu nao iniciei clicando no botao Analisar Bug, pois eu ja tinha a analise feita e so queria
> executar num fluxo um pouco atipico, como por ex ter o paliativo de banco e uma correcao pontual de codigo. O problema eh
> que ele continua exibindo o botao pra analisar bug, e tambem nao me sugere nada, como realizar estimativa inicial, inserir
> horas, resumo nao tecnico, root cause, e tudo que deveria fazer.
>
> Preciso de uma solucao pra isso, que esse fluxo de gerar o prmake nao dependa exclusivamente do botao analisar bug e que
> possa ser invocado em outras situacoes. Ele precisa considerar todos os itens de trabalho na hora de gerar os textos, da
> situacao atual do card e tudo mais

## O que acontecia (79155)
- O card tinha só itens do especialista (#1353 paliativo no banco com chamado, #1359 correção no revamp-Documents com PR) e
  nenhum plano. Para o PRMake, "card tratado" era "card com plano":
  - o botão "Analisar bug" e o aviso "Este bug ainda não foi analisado" continuavam;
  - as sugestões (estimativa inicial, publicar os resumos de espera, lançar horas) só nasciam com o plano de análise;
  - a Situação atual dizia "Nada aguardando" com o chamado do #1357 esperando a pessoa;
  - o fechamento (texto do PRMake, root cause, classificação + Bug Type, resumo PT/EN, Remaining) só existia como etapa do
    plano de correção, e os textos liam a branch/diff e a análise do plano — nunca os itens.
