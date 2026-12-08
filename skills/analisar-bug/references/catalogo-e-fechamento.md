# Catalogo de tratamentos, configuracao e fechamento do card

Leia so a secao da fase (`bash ~/.claude/skills/analisar-bug/scripts/ref.sh catalogo <secao>`): o catalogo ao
reconhecer o padrao do caso (passo 3/6) e ao montar o plano de correcao (passo 7); o resto no fechamento.

## Catalogo de tratamentos (aprendido dos cards reais)

Estudo de 300 bugs resolvidos (ultimos 120 dias, 2026-09) e das timelines do PRMake: **58% foram resolvidos sem
codigo**. Cada card e um caso: use o catalogo para **reconhecer o(s) padrao(oes)** e montar **etapas proprias
do caso** — nunca uma lista fixa, e combine padroes quando for o caso (ex.: codigo + correcao de dados; script +
orientacao ao cliente).

| Padrao | ~% | Sinais tipicos | Diagnostico | Etapas tipicas (adapte) | `devops classify` |
|---|---|---|---|---|---|
| **A. Defeito de codigo** | 32 | reproduz em qa/sandbox; comportamento contradiz a regra; erro identificavel no codigo | codigo (legado/revamp), reproducao | `corrigir-<repo>` → validar (build/local) → `pr-<repo>` (com `pr-text`/`save-pr-text`) → `validar-qa` (usuario) → fechamento | `code-fix` (ou `code-data-fix` se tambem corrigiu dados causados pelo defeito) |
| **B. Correcao de dados (script via chamado)** | 11 | registro excluido/estado inconsistente, preferencia ausente, flag/menu errado, `LAST_SITE_ID`/site/area errados | SQL **somente leitura** (`sql-query.sh`) | `preparar-script-<nome>` (voce: `scripts/01_<card>_*.sql` + `99_<card>_rollback_*.sql` + texto do chamado) → `chamado-<nome>` (usuario anexa o chamado na etapa; conclui quando resolvido) → `validar-chamado-<nome>` (voce, SQL somente leitura depois do chamado + evidencia) → fechamento | `script-defect` (causa foi defeito) · `script-user-action` (causa foi acao do usuario) · `script-environment` |
| **C. Acesso / Cognito / SSO** | (parte de B, D, E) | loop de login, usuario desabilitado/deslogado no Cognito, SSO trocou o e-mail, usuario nativo + federado duplicados, usuario sem planta/area | `cognito-query.sh` + SQL | ajuste no Cognito ou no cadastro → **etapa do usuario** (voce nao escreve no Cognito) com o passo a passo; se precisar de banco → padrao B; confirmar o login | conforme o que foi feito: `script-*`, `configuration` ou `user-education` |
| **D. Configuracao / ambiente / plataforma** | 11 | parametro de ambiente, WAF/instancia, habilitar modulo, criar usuarios de treino, configuracao de tela | codigo + ambiente + dados | `configurar-<o que>` (usuario ou time de infra — voce redige o passo a passo exato em `analises/configuracao.md`) → validar o ambiente (se fizer sentido) → fechamento (o resumo PT/EN leva a orientacao ao cliente) | `configuration` (ou `configuration-change-request`) |
| **E. User education (nao e defeito)** | 28 | funciona conforme a regra de negocio; filtro/uso incorreto; expectativa diferente do produto | provar pelo codigo/dados que o comportamento e o esperado | so o fechamento: voce redige a orientacao em `analises/orientacao-cliente.md` (sem jargao) e ela **e o resumo PT/EN** publicado na discussion — sem etapa `orientar-cliente` | `user-education` (ou `user-education-change-request`) |
| **F. Change request / requisito nao mapeado** | 5 | pedido de algo que o produto nao faz | confirmar que nao e defeito | redigir a justificativa e o encaminhamento (usuario) → fechamento | `change-request` · `not-mapped-requirement` |
| **G. Nao reproduz / sem retorno** | 10 | sem evidencia do erro; instabilidade passada; cliente nao responde | tentativas em qa/sandbox, logs, dados | registrar as tentativas (voce) → `pedir-informacoes` ao cliente (usuario) → fechamento | `cannot-reproduce` · `no-user-feedback` |
| **H. Duplicado** | 3 | mesmo problema de outro card | buscar o card original | vincular/avisar (usuario) → fechamento | `duplicated` |

## Quem grava e configuracao do PRMake
**Quem grava e o PRMake — sempre.** Voce le o card (pelo PRMake), investiga e **gera os textos** (analise, root
cause, resumo nao tecnico PT/EN, descricao do PR, passo a passo, orientacao ao cliente), mas **nada e gravado
direto no Azure DevOps**: toda gravacao (root cause, resumo na discussion, classificacao, estimativa, Remaining,
mudanca de estado, registro do card, PRs, timeline) vai pelos endpoints do PRMake — ele usa a integracao do
Azure/GitHub que o usuario configurou, registra na Timeline e guarda as configuracoes por usuario. Se faltar um
endpoint para algo que precisa gravar, **pare e avise** (nao contorne com PAT/API direta).

**Configuracao vem do PRMake — nada presumido.** Tudo o que pode mudar fica configurado no PRMake (tela de
plugins) e muda sem atualizar a skill:
- **Skills Configurations** (`bash $PLAN settings <card>`): fluxo de branches pela area do card
  (`BranchFlowByArea`), estrategia por tipo de repositorio e fluxo (`BranchStrategy`: base, branches derivadas,
  cherry-picks, destinos dos PRs), nome da branch (`BranchNamePattern`), mensagem de commit
  (`CommitMessagePattern`), titulo do PR (`PrTitlePattern`), repositorio padrao e o sistema de chamados
  (`TicketSystem`). O `branches <card> <repo>` ja aplica tudo isso e imprime os comandos prontos.
- **Acoes DevOps** (`bash $PLAN devops <card> config` e `devops <card> classifications`): estados e areas de
  destino, area exigida, comentario, estimativa inicial, prompt do resumo nao tecnico e opcoes de classificacao.
- **Campos do DevOps** (nomes dos campos de classificacao, Remaining, estimativa, root cause) e prompts do PR:
  usados pelo PRMake ao gravar; aparecem no `settings`.
Leia antes de perguntar ou de gravar e use os valores exatamente como vierem (nunca escreva de memoria nomes de
estado, area, branch ou titulo). Faltou uma regra (ex.: repositorio sem tipo, fluxo sem regra) → **pergunte ao
usuario** e sugira que o admin configure no PRMake. O que o card tem hoje (estado, area, tipo) vem do card lido
pelo PRMake (`bug-fetch.sh` → `state`/`area`).

## Fechamento do card (devops)
**Fechamento (todo card, com ou sem codigo)** — o que os cards reais sempre tem no fim, via `devops` (endpoints
das "Acoes DevOps" do PRMake). Comece por `bash $PLAN devops <card> config`:
1. root cause no DevOps: `bash $PLAN devops <card> rootcause rca.md` (com codigo, a `gerar-prmake` ja faz). **Com ou
   sem codigo, o RCA segue o "Modelo do RCA" do prompt de Bug do PRMake** — o mesmo da `gerar-prmake`: em **ingles**,
   um titulo em negrito por secao (hoje `**Main Cause:**`, `**Contributing Factors:**`, `**Impact:**`,
   `**Applied Solution:**`, `**Action/Prevention Plan:**`, `**Modified files/Modified code/Altered data in the
   database:**`, `**Ticket:** <card>`), linha em branco entre elas, so o caso do card. Sem codigo, a secao de arquivos diz
   "No code changes" e quais dados foram alterados (tabela/registros). Nunca texto livre nem em portugues: o
   `rootcause` (e o `save-pr-text`) conferem pelo prompt configurado (`analises/rca-prompt.txt`) e recusam fora do padrao;
2. classificacao + **Bug Type**: escolha pela evidencia a opcao correta entre as que o PRMake devolve em
   `devops <card> classifications` (a coluna da tabela acima mostra as usuais, mas o admin pode ajusta-las) e o
   Bug Type entre os valores do picklist do DevOps em `devops <card> bug-types` (a area/funcionalidade afetada pelo
   bug — nunca invente valor fora da lista; o card ja preenchido mantem o valor, salvo se estiver errado) e grave
   os dois juntos com `bash $PLAN devops <card> classify <opcao> "<bug type>"` (so o Bug Type: `classify - "<bug type>"`);
3. resumo nao tecnico PT/EN na discussion: se o `config` trouxe `summary-prompt`, **siga esse prompt** (arquivo
   `analises/summary-prompt.txt` da pasta do card; mesmos placeholders da `gerar-prmake`) mantendo o formato
   `**PT**` `---` texto `**EN**` `---` texto; senao use esse formato direto. Sem codigo, nao diga que houve
   correcao de codigo. **Este resumo e a orientacao ao cliente** (user education/configuracao/acesso): leve para
   ele o conteudo de `analises/orientacao-cliente.md` (o que aconteceu, o que foi feito ou o que o cliente faz, o
   passo a passo) — nao ha etapa separada para enviar a orientacao. Grave com `bash $PLAN devops <card> summary resumo.md`;
4. `bash $PLAN devops <card> zero-remaining` e, **se o usuario confirmou**, a mudanca de estado configurada (depois
   dela, `step fechar-card completed` — sem etapas do usuario sobrando, o plano conclui sozinho):
   `devops <card> test-in-production` (**so sem codigo** — script, configuracao, orientacao, acesso; so se o `config` a
   mostrar configurada e o card estiver na area exigida — senao o PRMake devolve 409; card com codigo o PRMake recusa) ou `devops <card> ready-for-qa` (**so nas condicoes abaixo**). Acao "NAO
   configurado" no `config` → nao ofereca; avise que o admin pode configura-la no PRMake (AI Configurations).

Sem codigo, antes do passo 1 salve o texto do tratamento no card com `save-pr-text` (descricao do que foi feito +
RCA) — o registro do card no PRMake passa a existir e o resumo fica vinculado.

## Dev Test in QA e Ready for QA
**Dev Test in QA → Ready for QA** (ex.: card 74572 — estado "In Development (doing)", coluna "Dev Test in QA" = o
dev validando a correcao em QA):
- Enquanto a correcao nao foi validada em QA, o card fica em **Dev Test in QA**. **0075: quem move e o PRMake** — ao
  ver o PR para a branch de QA (`QaBranchPattern`, padrao `qa`) mesclado com `validar-qa` pendente — sem PR para QA no
  plano (revamp-backend so tem `development`), com todos os PRs mesclados —, ele move o card uma
  vez (config `AutoDevTestInQa`), registra na Timeline e a *Situacao atual* vira 🧪 *Validar em QA*. Voce so confere
  (`prmake_plan`/`bash $PLAN situation <card>`): se a situacao mostrar erro ao mover (sem integracao, 409) ou a
  automacao estiver desligada, rode `bash ~/.claude/skills/analisar-bug/scripts/prmake-plan.sh devops <card> dev-test-in-qa`
  — **pode mover sem perguntar**. Estado e coluna vem do `config` (AI Configurations); nunca escreva de memoria.
  Grave tambem o `prmake_handoff` com o roteiro do que o QA deve validar (`ref.sh correcao 8`).
- **Ready for QA so com autorizacao**: ao concluir `validar-qa` na tela, o PRMake ja oferece "Mover para Ready for QA
  agora" (0075) — se o card ja estiver em Ready for QA, nao mova de novo. Rode `devops <card> ready-for-qa` **somente**
  quando (a) o usuario concluir a etapa `validar-qa` na tela do plano (o `control`/`watch` mostra `etapa validar-qa: ... -> completed`)
  ou (b) o usuario autorizar explicitamente depois disso, pelo chat ou por comentario no plano ("pode mover para
  Ready for QA"). A resposta a pergunta de fechamento do passo 6 **nao** autoriza o Ready for QA — ela veio antes
  da validacao. Sem (a) ou (b), nao mova: deixe o `watch` em segundo plano e siga quando a etapa for concluida.
- Por isso, com codigo, o fechamento e dividido (0075, ordem corrigida no card 78728): **`preparar-fechamento` com a
  correcao em QA** — `dependsOn` as etapas `pr-*`, que so concluem com **todos** os PRs mesclados (o PR da branch de QA
  mesclado leva o card a Dev Test in QA); ai sim root cause, classificacao, resumo PT/EN e `zero-remaining` (itens 1–4
  de *Fechamento do card*, sem mover). **Nunca antes do merge**: com o PR aguardando, encerre a vez — nao troque o
  `dependsOn` para adiantar o fechamento. `validar-qa` (usuario) depende dele e o plano **espera** a pessoa; o
  `fechar-card` tem `dependsOn: ["validar-qa"]`, confere (`prmake_card`) e move para Ready for QA se o card ainda nao
  estiver la — **Ready for QA e o fechamento e o fim do fluxo do dev**. Assim o card chega ao Ready for QA sem
  pendencias (o PRMake recusa com 409 se faltar Root Cause, Resolution Type, classificacoes, Bug Type ou Remaining
  zerado — card 77698). O item de validacao em ambiente (0092) e uma ferramenta opcional da pessoa: **nao substitui**
  `validar-qa` nem a tira do plano.
- **Codigo sempre passa pelo QA (card 79912)**: vale para todo repositorio, inclusive o revamp-backend, que nao tem branch
  de QA — o PR para `development` e o que chega ao QA; o plano tem `preparar-fechamento` → `validar-qa` (pessoa) →
  `fechar-card` (Ready for QA). Card com codigo **nunca** vai para Test in Production, nem que a pergunta de
  fechamento ofereca: nao ofereca essa opcao com codigo (o PRMake recusa o `test-in-production` do Claude num card com
  etapa de codigo concluida ou PR mesclado, salvo autorizacao explicita da pessoa).
- Card que fecha em **Test in Production** = **so sem codigo** (script via chamado, configuracao, orientacao, acesso,
  DynamoDB pontual): nao ha `preparar-fechamento`/`validar-qa` — o `fechar-card` faz os itens 1–4 e move (secao acima).

## Mover o card (permissao, DevOps fora do ar, 409)
**Mover o card e sempre pelo PRMake — voce chama, o usuario nao move na mao.** `devops <card> ready-for-qa` e
`devops <card> test-in-production` chamam o endpoint do PRMake `POST Azure/card/<card>/actions/<acao>`; o PRMake
move o card com a integracao do Azure do usuario e registra na Timeline. A resposta do usuario a pergunta de
fechamento (passo 6, ou a pergunta que voce fizer no fim) **e a autorizacao**: assim que ela chegar (pela tela ou
pelo chat), rode o comando da acao escolhida — sem perguntar de novo e **sem pedir ao usuario para mover o card na
tela do DevOps/PRMake**. "Nao mover agora" → nao chame e registre no plano.
- O instalador das skills libera no Claude Code a regra
  `Bash(bash ~/.claude/skills/analisar-bug/scripts/prmake-plan.sh devops:*)`. Para ela valer, rode os comandos
  `devops` com esse caminho literal e **cada um num comando proprio** (sem `PLAN=...;`, sem `&&`/`;`), ex.:
  `bash ~/.claude/skills/analisar-bug/scripts/prmake-plan.sh devops <card> ready-for-qa`.
- Se o Claude Code barrar o comando (permissao/auto mode), explique que ele e o endpoint do PRMake (nao uma
  escrita direta no DevOps), peca para o usuario autorizar e rode de novo. Nao ofereca mover na mao como saida.
- `HTTP 502/503` com `TF10216`/"Azure DevOps services are currently unavailable" = DevOps fora do ar: o script ja
  tenta de novo por alguns minutos; se ainda falhar, rode de novo **em segundo plano** (Bash com
  `run_in_background: true`), ex.: `for i in 1 2 3 4 5 6; do sleep 120; bash ~/.claude/skills/analisar-bug/scripts/prmake-plan.sh devops <card> <acao> && exit 0; done; exit 1`,
  registre um `log warning` e conclua o fechamento quando ele terminar com sucesso.
- `HTTP 409` = o card nao esta na area exigida pela acao: diga qual e a area e ofereca as outras acoes configuradas.
