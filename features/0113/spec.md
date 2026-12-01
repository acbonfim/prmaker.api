# 0113 — Fluxos conhecidos (Bug, US, RCA) e nenhum beco sem saída

Pedido do usuário (2026-12-01):

> em situacoes onde saem do "normal", como a solicitacao que fiz para o 79229, a aplicacao se perde. Ela precisa entender o
> contexto de maneira dinamica e nao se perder nas coisas basicas. Por ex, ele cancelou a 1260 e criou a 1287 pra aguardar o
> retorno do chamado, mas eu nao consigo informar que o chamado foi resolvido pra destravar o passo atual. Nao so esse ajuste
> que voce vai fazer, mas eh importante demais que reveja todos os outros fluxos se estao corretos. A aplicacao precisa
> entender que existe um fluxo a seguir para os tipos de bugs conhecidos, quando for uma US, planejar e montar os itens de
> trabalhos planejados para aquela Melhoria ou novo desenvolvimento. Sinto que toda a aplicacao sempre se perde em muitas
> dessas situacoes.
>
> Talvez seria ate interessante na parte de governanca ter esses fluxos conhecidos para bugs, US e RCA, de maneira que possa
> ser visualmente facil identificar esses fluxos e ate alterar eles com o especialista do PRMAKE
>
> aqui dentro de acao inteligente poderia ter uma aba de fluxos e dentro dessa aba a lista de fluxos com os seus tipos (US,
> RCA e BUG)

Hotfix já em produção (front #169): sub-tarefa de chamado do Claude esperando o chamado ganha "Marcar como resolvido".

## Revisão dos fluxos (2026-12-01) — o que se perdia

**Esperas sem saída para a pessoa**
1. Chamado aberto em etapa do Claude (79229): sem botão (corrigido no #169 só na sessão/diálogo; a lista não tinha).
2. PR fechado sem merge: a etapa ficava "Aguardando o merge" para sempre.
3. Espera "externa" sem link e espera de resposta: a tela mostrava "Já resolvi" e o servidor recusava.
4. Etapa do Claude que falhou: não dava para pular nem tentar de novo, e tudo o que dependia dela travava.

**Desvio do fluxo que quebrava o plano**
5. Etapa nova pelo especialista sempre do Claude e do tipo `task` (sem executor, tipo nem dependências).
6. Script recusado no chamado → o especialista pulava a etapa do chamado e criava outra (o chamado era o mesmo).
7. Pular etapa não religava quem dependia dela; chamado de etapa pulada continuava "aberto" na situação.
8. O especialista não conseguia corrigir a forma de uma etapa (executor, tipo, dependências) pelo `prmake_step`.
9. Modelo `abrir-chamado` com a sub-tarefa de chamado do Claude.

**US e RCA**
10. A análise da US termina num único item; as entregas previstas são texto livre, nada confere se viraram itens.
11. A especificação (seções → DevOps) não é etapa do plano da análise da US e é pulada.
12. US comum não fecha (Ready for QA exige classificação/Resolution Type que a US não tem).
13. US de RCA não é detectada (Requirement Type não chega ao contexto); `fechamento-rca-us` aparece para toda US;
    `rca-pdf` não vale para US.

## O que muda

### Parte 1 — nenhum beco sem saída (guardião do fluxo)
- Toda espera tem uma saída visível para a pessoa: chamado (menu do chamado, em qualquer executor e também na lista),
  PR fechado sem merge (volta para a pessoa: "abra outro PR ou pule"), espera externa sem link (Já resolvi aceito), espera
  de resposta (responder as perguntas — sem "Já resolvi"), etapa com falha (Tentar de novo / Pular).
- A sub-tarefa mostra `waitingOn` (user | external | answer) e a tela decide o botão por ele.
- Etapa nova no plano (especialista/pessoa) com executor, tipo e dependências; chamado nasce da pessoa.
- Só uma etapa de chamado aberta por vez: refazer o script mantém a etapa do chamado (a instrução é ajustada e o mesmo
  chamado segue); criar outra etapa de chamado com uma em aberto é recusado com a orientação certa.
- Pular uma etapa com `substituída por` religa as dependentes na substituta; chamado de etapa pulada sai da situação.
- `prmake_step` ajusta executor, tipo e dependências de etapa ainda não terminada.

### Parte 2 — Fluxos na Governança (Ações inteligentes → Fluxos)
- Catálogo de fluxos por tipo (**Bug**, **US**, **RCA**), cada um com: quando vale (classificação/sinais), etapas em ordem
  (chave, tipo, quem faz, o que destrava, estado no DevOps), desvios conhecidos (o que fazer quando sai do normal) e o
  fechamento. Semeado com os fluxos de hoje (revisados).
- Sub-aba **Fluxos** em Ações inteligentes: lista agrupada por tipo, desenho do fluxo (etapas em cadeia, cor por quem faz,
  esperas e desvios), edição pela tela e pelo **Especialista do PRMake**, histórico e voltar ao padrão.
- Sem deploy: as skills e o especialista do caso leem o fluxo vigente (`prmake_flows`); o plano grava qual fluxo segue e
  a Bancada mostra "onde estou no fluxo".

### Parte 3 — US e RCA no fluxo
- US: especificação como etapa da análise; entregas previstas estruturadas, que viram itens de trabalho planejados (um
  por entrega) na correção, com fechamento próprio de US.
- RCA: US de RCA detectada (Requirement Type/título), fechamento de RCA só nela, `rca-pdf` também na US.
