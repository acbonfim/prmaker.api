---
name: executar-item-de-trabalho
description: Executa um item de trabalho de um card no PRMake (feature 0085) — as sub-tarefas na ordem, uma por vez (criar branch, cherry-pick, codigo, abrir PR, mover o card no DevOps, script SQL, validacao, comentario, tarefa manual, abrir chamado, avisar na Timeline/Teams, acao no DevOps — root cause, resumo, classificacao, Remaining, estados —, gerar o texto do PR sem abrir PR, consulta somente leitura, revisar PR, atender o review de um PR — ler o pedido de mudancas, ajustar, levar aos PRs do card, responder no PR e pedir nova revisao —, resumo do pedido — o racional do card: o que pede ou reclama, o que fazer e o estado atual, validar no ambiente com prints; e as de GESTAO da Mesa (0099) — consultar/criar/editar/mover cards no DevOps, relatorio, duplicados, entendimento, RCA em documento, PDF —, inclusive em itens de epico E<n>), registrando inicio, resultado, saidas (PR, branch, commit) e como desfazer cada uma. Usa as regras do PRMake para o card (nome de branch por destino, padroes de commit/titulo) — nunca inventa nomes —, so abre PRs (nunca mescla nem aprova) e grava tudo pelo PRMake; aplica as licoes aprendidas das regras e grava licao nova quando erra e e corrigido (0106). Roda pelo executor do PRMake (pedido "work-item") ou manualmente com /executar-item-de-trabalho <card> <numero>. Use quando o prompt pedir para executar o item de trabalho #n de um card ou de um epico (E<n>).
---

# executar-item-de-trabalho

Executa **um** item de trabalho (`#<numero>`) de um card: as sub-tarefas **na ordem**, uma por vez, cada uma com
`start` → fazer → `complete` (resultado + saidas + desfazer) ou `fail`/`wait`. Itens rodam em paralelo entre si (cada
um na sua pista); dentro do item, a ordem manda.

Instalada e atualizada pelo PRMake (fonte: `skills/executar-item-de-trabalho`). Depende da `analisar-bug` (scripts de
branches, PR, DevOps, testes). Token: env `PRMAKE_TOKEN` ou `~/.claude/prmake-token.txt`.

```bash
PLAN=~/.claude/skills/analisar-bug/scripts/prmake-plan.sh   # rules · work-items · branches · worktree · open-pr --item · devops · test
REPOS=~/.claude/skills/analisar-bug/scripts/revamp-repos.sh # where <repo> · master <repo>
MLG=~/.claude/skills/base-solvace/scripts/mlg.sh             # Multilingual (0107): search "<texto>" | exists "<termo>" | check --repo <wt>
CARD_DIR=~/.prmake/cards/<card>                             # cache do card (dados/regras.md, dados/card-resumo.txt)
```

## Regras que nao mudam
0. **Texto para a pessoa e skill intocavel (card 79218).** Motivo de espera, pergunta e resultado aparecem na tela: linguagem
  simples (o que aconteceu e o que fazer), sem numero de feature/regra interna nem nome de script da skill. Skill
  desatualizada ou comando que falta: espere a pessoa com "A skill <nome> desta maquina esta desatualizada. Para atualizar,
  rode no terminal: `bash ~/.claude/skills/.prmake/prmake-skills.sh update --force <nome>` e depois clique em Ja resolvi."
  **Nunca** edite nem sugira editar arquivos de `~/.claude/skills` (a governanca barra).
0b. **Correcao pontual no DynamoDB (autorizada em 2026-12-01, card 79104) — SO quando a analise encontrou o erro num item
   salvo no DynamoDB** (ex.: filtro avancado salvo com data invalida). E a unica escrita em dado de producao que o Claude faz;
   banco SQL continua por script via chamado. Passo a passo, sem pular:
   1. `aws dynamodb get-item` na **chave do erro** (tabela e chave da analise) → grave o JSON como evidencia
      (`backup-dynamodb-<card>-<tabela>.json`, kind `data`) e o desfazer no `undo` da sub-tarefa (`put-item` com o backup).
   2. Corrija **so esse item**: `update-item` (prefira `REMOVE`/`SET` so do atributo errado), `put-item` ou `delete-item`, sempre com
      `--condition-expression` conferindo o valor lido. Nunca `batch-write-item`, `transact-write-items`, PartiQL, laco
      (`for`/`xargs`), escrita a partir de `scan`/`query` nem operacao na tabela — a governanca barra.
   3. `get-item` de novo e confira; com acesso a tela, print do antes/depois.
   4. Sem permissao de escrita nesta maquina: espere a pessoa ("Já resolvi") — nunca procure outra credencial. Erro em varios
      itens nao e pontual: script via chamado.
1. **Toda gravacao pelo PRMake** (MCP ou `prmake-plan.sh`): PR, card no DevOps, Timeline, status das sub-tarefas.
   Nada de PAT nem API direta do GitHub/DevOps. `git` local (worktree, commit, push da branch de trabalho) e permitido.
2. **Nunca mescle nem aprove PR.** A sub-tarefa de PR conclui quando o PR esta **aberto**; o merge e humano.
3. **Nunca invente branch, titulo nem mensagem de commit**: venham dos `params` da sub-tarefa, conferidos com as regras
   (`prmake_rules(card, skill: "executar-item-de-trabalho")` / `bash $PLAN rules <card> --skill executar-item-de-trabalho`)
   e o `bash $PLAN branches <card> <repo>` (linhas `por-destino:` e
   `branches-por-destino:` = `BranchSuffixByTarget`, ex.: release-version → `hotfix/77434-rv`, nunca `-release`).
   Param vazio ou divergente da regra → use a regra e diga no `result`; regra ausente → `wait` com a pergunta.
4. **Item ligado a plano (`planId`) nao roda aqui**: ele e executado pelo plano (correcao no Bug, implementacao na US;
   pista do plano; o servidor
   sincroniza as sub-tarefas). Se cair aqui, nao toque em nada: diga no fim "item #n e do plano — use Continuar no
   plano" e encerre.
4b. **Item de epico (chave `E<numero>`, Mesa de gestao — 0099)**: o "card" do item e o epico. **Sem branch, PR,
   worktree, plano nem estado de card do epico**: `prmake_card`/`card-resumo.txt` nao se aplicam — o contexto e
   `prmake_epic(<numero>)` (time/board preferidos, cards do epico) e as regras de `prmake_rules("E<numero>")` (regras de
   gestao). Sub-tarefa de codigo/branch/PR/`devops-state` num item de epico → `fail` dizendo que isso e da Bancada do
   card (`auth/workbench?card=<id>`). Timeline/horas/acoes do DevOps sao sempre de um card real (numero), nunca `E…`.
5. **Cancelado para tudo**: antes de **cada** sub-tarefa, `prmake_work_item(card, number)`; status `cancelled`,
   `reverting` ou `reverted` → pare na hora (nao comece a proxima, nao marque nada).
5b. **A pessoa mexe nas sub-tarefas enquanto voce roda** (card 78680): ela pode mudar a ordem, pausar (`held: true`),
   continuar ou cancelar uma sub-tarefa. Siga sempre a ordem **atual** — a proxima e o `next` da resposta do
   `prmake_work_task` (ou a primeira pendente/em espera de `prmake_work_item` que nao esta pausada nem presa a uma pausada:
   `controls.waitsForHeld`). **Nunca comece sub-tarefa `held`** nem as que dependem dela (o PRMake recusa o `start`); so
   restaram pausadas → encerre a vez dizendo quais ficaram pausadas. Sub-tarefa `cancelled` nao se faz. Se o PRMake parar
   o pedido (cancelado "para mudar a ordem/pausar"), encerre — ele ja pos o item na fila de novo na ordem nova.
5c. **Agendada (0103)** = pausada ate a hora (`scheduled: [{number, at}]` na resposta do `prmake_work_task`; o `next` ja
   pula): nunca comece a agendada nem as que dependem dela e **nunca espere na sessao** — faca as independentes e encerre
   dizendo quando ela roda; na hora o PRMake libera e retoma o item. Sub-tarefa que precisa esperar uma **hora conhecida**
   (pipeline ~2 h depois do merge, job da madrugada — card 78794 #1080: conferir depois das 04:30 de Brasilia) → **nao
   use `wait` so para esperar a hora**: `prmake_work_schedule(card, <n>, "set", at: "+2h30m" | "<ISO com offset>")` (sem
   offset = Brasilia; ate 60 dias; nunca no passado), diga no `result` quando roda e encerre.
6. **Nunca force-push** nem reescrever historico de branch ja publicada. **Banco e somente leitura** (sub-tarefa `sql-script` so escreve o script); sem comentarios novos no codigo.
7. Modo executor (`PRMAKE_EXECUTOR=1`): ninguem le o chat. O que depende de alguem vira `wait` na sub-tarefa (com o
   que a pessoa precisa fazer/decidir) e voce **encerra a vez** — o PRMake retoma quando ela agir.
8. **Licoes aprendidas (0106) — aprenda sem pessoa no meio.** As regras do inicio (`prmake_rules` com `skill:
   "executar-item-de-trabalho"`) terminam em "Licoes aprendidas" (as mais reincidentes primeiro) e "Sinais de erro deste
   card ainda nao aprendidos": **as licoes valem como regra** — aplique-as nas sub-tarefas. Durante o item, a pessoa
   **corrigiu, recusou ou refez** algo seu (sub-tarefa reaberta "refazer: <motivo>", "Ja resolvi" que mostra que voce errou
   o caminho, `prmake_work_task_redo`), ou uma sub-tarefa falhou por **erro seu** e voce corrigiu → `prmake_lesson_record(
   trigger, lesson, why, scope: ["executar-item-de-trabalho"], card, reference: "#<sub-tarefa>")` na mesma vez — a licao
   GERAL ("quando X → faca Y / nunca Z"), nao o caso do card; parecida com uma existente, ela reforca (conta a
   reincidencia). Sinal de erro aberto do card que voce entende → licao com `signal: <n>`, ou
   `prmake_lesson_signal_dismiss(signal, reason)` se nao foi erro de agente. Licao **nunca** afrouxa regra fixa (merge,
   aprovar PR, senha, banco so leitura) nem a governanca.
9. **Timeline so a pedido.** So publique na Timeline o que a sub-tarefa pede (`comment`/`notify`, ou `params.timeline` =
   `sim`); vazio/`nao` → nao publique (card 79047: a revisao publicou sem ninguem pedir).
10. **Texto que o usuario final le = termo do Multilingual (0107, card 79047).** Sub-tarefa `code`/`pr-update` que poe ou
   muda mensagem, rotulo, aviso ou e-mail: use um termo **ja cadastrado** (`bash $MLG search "<o que a tela precisa
   dizer>"` — exatamente como esta, pontuacao inclusive) e prefira o que diz o motivo ao generico; nada de texto fixo
   concatenado ao termo nem termo novo com `{0}`. **Antes do commit**: `bash $MLG check --repo "$WT" --base
   origin/<base>` — `NAO CADASTRADO` → troque pelo termo sugerido de mesmo sentido e diga no `result` (tabela "texto →
   termo (EN)"); nenhum serve → `wait` com o texto proposto para a aprovacao do time do produto. A descricao da
   sub-tarefa ja traz o termo escolhido pela pessoa? Use-o como esta. Sem acesso ao Multilingual (exit 3/4): diga no
   `result` que nao conferiu — grep no codigo nao prova o cadastro.
11. **Logs da AWS: comeca curta, com teto (card 79158), e amplia em degraus (79047).** Como na `analisar-bug`: 1o degrau de no maximo 7 dias, um termo
   por busca com teto de 90 s (`perl -e 'alarm 90; exec @ARGV' aws ...`) e `--max-items 50` (ou Logs Insights com `limit`), `prmake_log` antes de buscar; sem
   resultado, **amplie em degraus** como na `analisar-bug` (Logs Insights 14 → 30 dias, varios termos, outros grupos do
   servico, teto por busca); "logs nao conclusivos" so depois dos degraus, listando grupos/periodos/termos tentados.

## Governanca (0098)

As regras de governanca vem do PRMake (`prmake_rules` e o hook `PreToolUse`, que consulta o PRMake antes de cada
comando/ferramenta) — nao repita nem invente regras aqui.
- **Barrado** ("Barrado pela governanca do PRMake: ... (regra ...)" ou "Bloqueado pelo executor do PRMake"): nao contorne, nem por outro comando, script ou
  ferramenta equivalente. Registre na sub-tarefa (`wait`, com a regra) o que precisa de uma pessoa e siga com as sub-tarefas que nao dependem dela.
- **Aviso** ("Aviso da governanca do PRMake: ..."): siga e cite o aviso (com a regra) no resultado da sub-tarefa.

## Padroes (0101)

Sub-tarefa que escreve script SQL (`sql-script`), migracao, objeto de banco ou codigo (`code`): **antes de escrever**,
leia os padroes do card — `prmake_standards(card, repository?)` ou a secao "Padroes de banco e de aplicacao" do
`prmake_rules` (script: `bash $PLAN standards <card> [--repo <r>]`); **antes de gravar** (`prmake_work_item_file`,
`prmake_file`, `prmake_pr_open`), confira o texto com `prmake_standards_check(card, text, target: sql|migration|code,
path?, repository?)` (script: `bash $PLAN standards-check <card> <arquivo>`) e corrija os achados. Efeito **block**
impede gravar — corrija e confira de novo (nao contorne gravando por outro caminho); **warn** segue citando o achado
(codigo do padrao) no `result`; **monitor**/padrao proposto: ajuste quando der. Legado no `dbo` mantem os nomes atuais.
PRMake fora: siga e diga no `result` que nao conferiu.

## Custo: varias ferramentas por resposta
Cada resposta sua relê o contexto inteiro da sessao. Registro do item (`prmake_work_task` start/complete, `prmake_work_deliverable`,
`prmake_timeline`) vai **na mesma resposta** da proxima ferramenta (chamadas em paralelo) — o `complete` de uma sub-tarefa junto
com o `start` da seguinte e a primeira ferramenta dela; nunca uma resposta so para registrar quando ja sabe o proximo passo.
Saida que pode vir numa linha enorme (JSON, `settings`, `jq -c`) vai com `| cut -c1-300 | head -40`. As ferramentas abaixo, num
**unico** ToolSearch.

## MCP primeiro
Carregue uma vez, no inicio:
`ToolSearch("select:mcp__prmake__prmake_work_item,mcp__prmake__prmake_work_items,mcp__prmake__prmake_work_task,mcp__prmake__prmake_rules,mcp__prmake__prmake_card,mcp__prmake__prmake_devops,mcp__prmake__prmake_work_item_file,mcp__prmake__prmake_work_deliverable,mcp__prmake__prmake_standards,mcp__prmake__prmake_standards_check")`
Item com kinds de gestao (0099): tambem `mcp__prmake__prmake_devops_query,mcp__prmake__prmake_devops_board,mcp__prmake__prmake_devops_meta,mcp__prmake__prmake_devops_card_get,mcp__prmake__prmake_devops_card_create,mcp__prmake__prmake_devops_card_update,mcp__prmake__prmake_devops_card_move,mcp__prmake__prmake_epic,mcp__prmake__prmake_pdf,mcp__prmake__prmake_work_item_files`.
(`prmake_timeline`, `prmake_pr_open`, `prmake_file`, `prmake_devops_config`, `prmake_base_impact`, `prmake_work_item_evidence`,
`prmake_work_item_files`, `prmake_notes`, `prmake_case_context`, `prmake_work_schedule`, `prmake_pr_reviews`,
`prmake_pr_review_reply`, `prmake_pr_request_review`, `prmake_lesson_record`, `prmake_lesson_signal_dismiss` so quando precisar).

| O que | MCP | Script (reserva) |
|---|---|---|
| detalhe do item (sub-tarefas, params, output, undo, status) | `prmake_work_item(card, number)` | `bash $PLAN work-items <card> <n>` |
| regras do card (branch por destino, padroes, licoes aprendidas) | `prmake_rules(card, skill: "executar-item-de-trabalho")` | `bash $PLAN rules <card> --skill executar-item-de-trabalho` (cache 10 min em `dados/regras.md`) |
| review do PR no GitHub (0106) · responder · pedir nova revisao | `prmake_pr_reviews(card, number, repository?)` · `prmake_pr_review_reply(card, number, body, commentId?, repository?)` · `prmake_pr_request_review(card, number, reviewers?, repository?)` | — |
| licao aprendida (0106) | `prmake_lesson_record(trigger, lesson, why, scope?, card?, reference?, signal?)` / `prmake_lesson_signal_dismiss(signal, reason)` | — |
| iniciar / concluir / falhar / esperar / pular sub-tarefa | `prmake_work_task(card, taskNumber, action, result?, output?, undo?)` — `start\|complete\|fail\|wait\|skip` | `bash $PLAN work-task <card> <n> start\|complete\|fail\|skip "resultado" --output '{..}' --undo '{..}'` (wait so MCP) |
| agendar sub-tarefa para uma hora conhecida (0103) | `prmake_work_schedule(card, number, "set", at)` | — |
| card (estado, area, tipo) | `prmake_card(card)` | `dados/card-resumo.txt` |
| mover o card / lancar horas | `prmake_devops(card, action)` (`log-hours` com `hours`) | `bash $PLAN devops <card> <acao>` |
| arquivo do item (chamado completo, script, resultado) | `prmake_work_item_file(card, number, name, content, kind?, taskNumber?)` | — |
| abrir PR | `prmake_pr_open(card, repository, source, target, title?, draft?, description, taskNumber)` (devolve `output`/`undo`) — **descricao obrigatoria**: sem ela o PRMake usa a salva no card e, sem nenhuma, recusa | `bash $PLAN open-pr ... --item <n> --task <sub-tarefa>` |
| codigo alterado (branch + diff completo) da sub-tarefa | — | `bash $PLAN deliver-code <card> <repo> --task <sub-tarefa> --item <n>` |
| outra entrega (chamado, aviso, link) | `prmake_work_deliverable(card, taskNumber, kind, ...)` | — |

## Fluxo
**0. Atualizar** — `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet executar-item-de-trabalho analisar-bug tarefas-de-gestao 2>/dev/null || true`.

**1. Carregar (uma vez)** — `prmake_work_item(card, number)` + `prmake_rules(card, skill: "executar-item-de-trabalho")`
(ou `bash $PLAN rules <card> --skill executar-item-de-trabalho`: usa o cache do card) — com as licoes (regra 8). Contexto minimo do card: `$CARD_DIR/dados/card-resumo.txt` se existir; senao `prmake_card(card)`.
Chave `E<numero>` (epico) → `prmake_epic(<numero>)` no lugar do card (regra 4b).
0094: se o card tiver **relatados** (itens de outros cards ligados a este — vem no `prmake_case_context`, secao "Relatados"),
leia o resumo e inclua no contexto da analise quando for relevante (detalhe sob demanda: `prmake_work_item(card, n)`).
Nao rode o `contexto` da analise nem releia planos/analises inteiras — so o arquivo que a sub-tarefa citar.
- `planId` presente → regra 4. Status `completed`/`cancelled`/`reverted` → nada a fazer, encerre.
- Sub-tarefas: siga `order`; pule as `completed`/`skipped`; retome a `running`/`waiting` (o executor te chamou de novo
  porque a pessoa agiu — confira o que mudou antes de seguir). Sub-tarefa que voltou de uma espera pelo **"Já resolvi"**
  fica `pending` com `**Resolvido por <pessoa>:** <nota>` no fim do `result`: e o que a pessoa fez (ex.: "adicionei o
  alias X") — use isso e tente de novo; ainda sem saida → `wait` de novo dizendo o que continua faltando.
  Sub-tarefa **reaberta** (item reaberto para refazer) fica `pending` com `**Reaberta por <pessoa> — refazer:** <motivo>`
  no fim do `result`: **refaca do zero** atendendo o motivo (ex.: "reproduzir com prints do antes e depois") — o
  resultado anterior e so contexto, nao conta como feito; os arquivos ja gravados no item continuam la. O `result` novo
  substitui o anterior.

**2. Para cada sub-tarefa, na ordem atual** (uma por vez — regra 5b):
1. Checagem do item (regras 5 e 5b).
2. `executor: user` → `prmake_work_task(action: wait, result: "<o que a pessoa faz, com os arquivos/links>")` e
   **pare** (encerre a vez). A pessoa conclui pela tela; o executor retoma o item. O `result` do wait e texto da tela;
   o que vai para a discussion do card e o `prmake_handoff` — grave-o junto, em primeira pessoa (o que fiz, o que falta e
   de quem, quando confiro), sem citar o PRMake (`bash ~/.claude/skills/analisar-bug/scripts/ref.sh correcao 8`).
3. `prmake_work_task(action: start)`.
4. Faca, pelo guia do `kind` abaixo.
5. `prmake_work_task(action: complete, result, output, undo)`:
   - `result`: **comeca por uma manchete curta em negrito** (ex.: `**Legado: persiste.**`; a tela mostra essa frase na
     lista de etapas) e depois o RESULTADO completo em markdown, no estilo da analise (card 78505 — a pessoa abre a
     sub-tarefa e ve o que ela entregou, assim que ela conclui): consulta → a SQL em ```sql``` + **tabela com as linhas**
     (ate ~20, diga o total); pesquisa/analise → o achado detalhado (confirmado × hipotese, itens `modulo#ID` da Base em
     tabela); codigo → os trechos como fotografia `[caminho:linhas](ref:<id>)` (`bash $PLAN coderef`) + o que cada um
     mostra; acao (branch/PR/DevOps) → nomes reais (branch, PR, commit) e avisos. Nunca so "feito".
   - `output`: so fatos para a tela e para o desfazer — `{"pr": url, "number": "n", "repository", "branch", "target",
     "commit": sha, "commits": [...], "created": "true|false", "from": "<estado anterior>"}` (o que se aplicar).
   - `undo`: `{"action": "...", "params": {...}}` do catalogo abaixo — **sempre** que a sub-tarefa mudou algo fora;
     `{"action":"none","params":{"reason":"..."}}` quando nada precisa ser desfeito.
   - Nao deu: `fail` com o motivo e o que tentar (e pare o item). Depende de decisao/acao de alguem: `wait` e pare.
   - **Entregas (0091)** — o que a sub-tarefa gerou aparece no modal dela e na aba Entregas do item: `code`/`branch`/
     `cherry-pick` → **antes** do `complete`, `bash $PLAN deliver-code <card> <repo> --task <sub-tarefa> --item <n>`
     (branch, base, commits e o diff completo, direto do worktree — nao cole diff no chat); PR, acoes do DevOps e Timeline
     sao registrados sozinhos (passe `taskNumber`/`--task` quando a ferramenta aceitar); chamado com link, aviso ou
     documento → `prmake_work_deliverable` (o `output` do `complete` tambem e lido, mas a entrega deixa claro).
6. Proxima sub-tarefa = o `next` da resposta (pula as pausadas e as agendadas — regra 5c). No fim, `prmake_work_item` para conferir: todas
   concluidas → o PRMake conclui o item sozinho.
7. **Item recorrente (0114)** — `recurrence` no item (status `recurring` entre as execucoes): cada execucao e uma rodada
   nova — as sub-tarefas ja chegam pendentes e limpas; faca-as como sempre (sem reabrir, cancelar nem mexer na recorrencia).
   Ao concluir todas, o PRMake guarda a execucao no historico e o item volta a "recorrente" sozinho. Se a sub-tarefa pede
   comparar com a vez anterior ("o que mudou desde ontem"), leia `prmake_work_recurrence(card, number, "history")` (resultado
   de cada sub-tarefa nas execucoes anteriores). Nao deu: `fail` como sempre — a execucao fica com falha e a proxima segue marcada.

**Situacao atual em dia (card 79738)** — antes do relatorio, sempre que esta vez mudou o quadro do card (sub-tarefa
concluida com resultado, conferencia feita, espera nova, agendamento): `prmake_handling(card)` (TODOS os itens e
sub-tarefas do card, nao so este item) + `prmake_situation(card)` → reescreva o contexto em primeira pessoa (o que ja foi
feito e confirmado, o que esta pendente e de quem, o que esta agendado e **quando**, o proximo passo e os riscos; fato
velho sai): `prmake_handoff(card, text)` quando o card tem plano (o comentario da discussion atualiza sozinho); sem plano,
`prmake_situation_publish(card, markdown)`. Item de epico (`E<n>`) nao tem situacao — pule. Sub-tarefa agendada nunca vai
para `wait` (o PRMake a mantem pendente ate a hora).

**3. Relatorio** — 3–6 linhas no chat (item, sub-tarefas feitas, PRs/branches, o que ficou esperando quem). Os marcos
ja ficam no historico do item; nao duplique na Timeline (so a sub-tarefa `comment` escreve la).

## Guia por kind
Use os `params` da sub-tarefa (`repository`, `branch`, `source`, `target`, `from`, `commits`, `action`, `text`...).
Pasta do repositorio: `bash $REPOS where <repo>` (ou a linha `pasta=` do `branches`); fora do mapa → `wait` pedindo a
pasta (`prmake-skills.sh repos set <repo> <pasta>`). Trabalhe **sempre num worktree do card**:
`WT="$(bash $PLAN worktree <card> <pasta|repo> <branch> <base> --item <n>)"` (worktree proprio do item, em
`.prmake-wt/<card>/item-<n>/<repo>`; outra branch do mesmo item troca nele) — nunca no clone de trabalho da pessoa.
Push sempre explicito: `git -C "$WT" push -u origin <branch>` (o worktree nasce rastreando a base).

| kind | O que fazer | output | undo |
|---|---|---|---|
| `branch` | Nome pela regra (param conferido com `branches`/`rules`). `git -C <pasta> fetch origin`; ja existe no origin (`git ls-remote --heads origin <branch>`)? → so siga se foi criada **por este item** (retomada: `output` desta sub-tarefa); senao **nao reaproveite** (regra do PRMake): `wait` dizendo de onde ela veio (PR/item do card) e o que a pessoa decide. Nao existe → `WT=$(bash $PLAN worktree <card> <repo> <branch> <from> --item <n>)` e `git -C "$WT" push -u origin <branch>` | `{branch, from, created}` | criada pelo item: `delete-branch {repo, branch}`; ja existia: `none` |
| `cherry-pick` | No worktree da branch: `git cherry-pick -x <shas>` (shas dos params, ou os commits da branch de origem: `git log --format=%H --reverse origin/<base>..origin/<source>`). Conflito: resolva mantendo a intencao, `--continue`, avise no `result`; nao conseguiu → `git cherry-pick --abort` e `fail`. **Push so com o cherry-pick concluido** (`! git -C "$WT" rev-parse -q --verify CHERRY_PICK_HEAD && git -C "$WT" push -u origin <branch>`) | `{branch, commits:[novos shas]}` | `revert-commit {repo, branch, sha:"<sha1 sha2>", createdByItem:"true\|false"}` |
| `code` | Mudanca descrita na sub-tarefa, so no escopo dela, **sem comentarios no codigo**; texto para o usuario → termo do Multilingual + `bash $MLG check` antes do commit (regra 10); testes so do que mudou (`bash $PLAN test <card> "$WT"`; .NET: um `dotnet build` + `dotnet test --no-build --filter`); commit no `CommitMessagePattern` (linha `commit=` do `branches`); `git -C "$WT" push -u origin <branch>` | `{branch, commit}` | `revert-commit {repo, branch, sha, createdByItem}` |
| `pr` | **Descricao obrigatoria antes de abrir** (PR que muda codigo nunca sai so com `AB#<card>` — o PRMake recusa): reaproveite a do card se servir; senao `bash $PLAN pr-text <card> <repo> <branch>` e gere `desc.md` como a `gerar-prmake` (sem RCA para US). Abrir: `prmake_pr_open(card, repo, branch, target, title?, description: <desc.md>)` ou `bash $PLAN open-pr <card> <repo> <branch> <target> ["titulo"] <desc.md> --item <n>` (sem titulo = `PrTitlePattern`). Os dois devolvem o JSON `{output, undo}` pronto — use-o. **Nunca mescle** | `{pr, number, repository, branch, target}` | `close-pr {repo, number}` (PR que ja existia: `none`) |
| `devops-state` | `prmake_card` → anote o estado atual (`from`). Mova so pelo PRMake: estado de uma acao configurada → `prmake_devops(card, action)` / `bash $PLAN devops <card> dev-test-in-qa\|test-in-production\|ready-for-qa`; outro estado valido do tipo (a lista do editor vem de `GET Azure/card/<card>/states`) → `prmake_devops(card, "set-state", state: "<estado>")`. `ready-for-qa` so se a sub-tarefa foi pedida pela pessoa (item criado/executado por ela) — senao `wait` pedindo a autorizacao. **Card com codigo (card 79912) nunca vai para `test-in-production`**: passa pelo QA (Dev Test in QA → validacao da pessoa → Ready for QA), inclusive revamp-backend; o PRMake recusa (409) — `wait` dizendo isso, sem contornar com `set-state`. Estado fora da lista → `fail` com os estados validos que a API devolver | `{from, to, action}` | `devops-state {from, action:"<acao que volta, se houver>"}` |
| `sql-script` | **Nunca executa escrita.** Consulte so leitura se precisar (`sql-query.sh`), escreva o script com rollback e a consulta de validacao em `$CARD_DIR/scripts/<nn>_<card>_<nome>.sql` (rollback em arquivo: `99_<card>_rollback_<nome>.sql` — o numero do card vai sempre no nome, ex.: `99_78262_rollback_ligar-sso-otronnier.sql`), confira nos padroes (`prmake_standards_check`, secao "Padroes (0101)"), grave como arquivo do item (`prmake_work_item_file(card, number, "<nn>_<card>_<nome>.sql", script, kind: "script", taskNumber)`) e cole no `result` (bloco ```sql). Quem roda e o chamado: o item com script sempre tem as sub-tarefas `ticket` logo depois (o PRMake acrescenta se faltarem) | `{file, rollback:"true"}` | `none` (nada executado) |
| `validation` | `executor: user` → `wait` com o roteiro (o que testar, onde, criterio). `claude`: build/testes do que mudou (`$PLAN test`), consulta somente leitura, conferir PR/CI (`gh pr checks <url>`) | `{checks}` | `none` |
| `comment` | Texto da sub-tarefa (curto, pt-BR; no card do DevOps em PT/EN se for para o cliente). Timeline: `prmake_timeline(card, markdown)`. Discussion do DevOps: `bash $PLAN devops <card> comment <arquivo.md> --task <n> [--image <print.png>]...` — comentario **novo**, sem precisar de registro de PR do card (a Bancada nao cria um; nunca peca para "salvar o card"); prints que o texto cita vao com `--image` (vira anexo do DevOps embutido no comentario; baixe o arquivo antes: anexo do plano `bash $PLAN attachment <card> <ref>`, arquivo da conversa do caso `bash ~/.claude/skills/especialista-do-caso/scripts/prmake-case.sh file <card> <n>`). **Nao** use `summary` para isso: ele e o resumo nao tecnico do fechamento e sobrescreve o resumo ja publicado | `{where}` | `none` (comentario nao se apaga) |
| `manual` | `executor: user` (padrao) → `wait` com o passo a passo e pare. `claude` → faca o que a descricao pede, dentro destas regras | — | conforme o que fez |
| `research` | **Somente leitura**. `params.scope=handling` (0117): junte o tratamento do card — `prmake_handling(card)` / `bash $PLAN handling <card>` (grava `analises/tratamento.md`) — e escreva no resultado, em pt-BR, o que cada item da solucao fez (dados, codigo, configuracao, chamados e PRs); anexe `tratamento.md` no item. Nos outros: entenda o que a descricao pede — card/evidencias (`prmake_card`, `prmake_evidence`), Base Solvace (`prmake_base_search`/`prmake_base_get`/`prmake_base_impact`), codigo (ler, nunca alterar), dados (`sql-query.sh`, so SELECT), erros dos modulos revamp no Sentry (`prmake_sentry_issues` → `prmake_sentry_issue`/`prmake_sentry_events`, janela curta; sem integracao: diga que nao consultou). **Causa sem prova nao fecha a pesquisa** (card 79047): se a conclusao depende do que acontece no ambiente (sessao, redirect, tela que nao carrega), reproduza nesta mesma sub-tarefa com o diagnostico do navegador (`validar-ambiente`, secao "Diagnostico") e veja o commit implantado pela esteira do ambiente (`aws codepipeline` → `sourceRevisions` + `git merge-base --is-ancestor`); "inconclusivo" so depois disso, com o que foi tentado e a proxima prova possivel. Pedido de HAR/log a uma pessoa nao e proximo passo enquanto a ferramenta consegue. Conclusao detalhada (o que achou, codigo como `[caminho:linhas](ref:<id>)`, itens da base em tabela) no `result`; texto muito longo tambem em arquivo do item (`prmake_work_item_file(..., kind: "analysis", taskNumber)`). **`params.scope` = `pr-diff`** (ler o review do PR — item `atender-review-pr`): secao "Atender o review do PR" abaixo | `{file?}` (pr-diff: `{pr, apply, skip, followUp}`) | `none {reason:"so leitura"}` |
| `decision` | Apresente as opcoes (pros, contras, riscos) e pergunte: com plano, `prmake_ask`; sem plano, `wait` com as opcoes na mensagem — a pessoa responde no PRMake. Nao decida sozinho | `{choice?}` | `none` |
| `task` | Faca o que a descricao pede, dentro destas regras (nada de codigo, PR, script ou mover card fora do tipo proprio — se a sub-tarefa pedir isso, `fail` dizendo o tipo certo) | — | conforme o que fez |
| `ticket` | **Fluxo de chamado do PRMake** (o mesmo das etapas `chamado-*` da `analisar-bug`, `references/correcao.md`), em duas sub-tarefas. **`executor: claude`** ("Gerar o chamado completo (arquivo do chamado)"): escreva o chamado **completo** em markdown — 1a linha = titulo (`params.title`, ex.: `AB#<card> ...`); corpo: link do card, cliente/ambiente/banco, o que o script faz e por que, o script inteiro (ou "anexo `<nn>_<card>_<nome>.sql`"), rollback, consulta de validacao, prioridade (`params.priority`) e `params.description` — e grave como **arquivo do item**: `prmake_work_item_file(card, number, "chamado-<card>-<slug>.md", texto, kind: "ticket", taskNumber)` (o `.sql` ja foi no `sql-script`). Card com plano de correcao/implementacao aberto → grave tambem nos arquivos do plano: `prmake_file(card, "chamado-<card>-<slug>.md", texto, "ticket", <etapa do chamado, se houver>, phase: "correction")`. `complete` com `{file}`. **`executor: user`** ("Abrir o chamado no sistema de chamados e anexar o link"): `wait` com "Abra o chamado no <`params.system` ou `TicketSystem`> com o texto de `chamado-<card>-<slug>.md` (Arquivos do item) e anexe `<nn>_<card>_<nome>.sql`; depois use *Anexar chamado* nesta sub-tarefa — ela conclui sozinha quando o chamado for marcado como resolvido" e pare. **Nunca** `complete` esta sub-tarefa (nem com o link no chat): quem conclui e o chamado resolvido na Bancada. A conferencia depois do chamado e a sub-tarefa `sql-query` seguinte ("Conferir os dados depois do chamado"): consulta de validacao do script, resultado como arquivo do item (evidencia); divergencia → `fail` | claude: `{file}` · user: `{ticket:{url, title, status}}` (gravado pela Bancada) | `none {reason:"chamado nao se desfaz pelo PRMake"}` |
| `devops-action` | Acao do PRMake no card (`params.action`), **sempre pelo PRMake**: `spec` (User Story, card 78525) → especificacao nos campos do card: `prmake_devops_spec(card)` mostra as secoes; escreva o documento com uma linha de titulo por secao e grave com `prmake_devops_spec(card, document, filesFrom)` (script: `bash $PLAN devops <card> spec <arquivo.md> --files-from <card-do-item>`) — imagens como `![legenda](anexo:<arquivo do item>)`; o item roda noutro card → `filesFrom: ["<card do item>"]` · **Contexto dos textos = o tratamento inteiro (0117, card 79155)**: antes de escrever `rootcause`/`summary`, leia `prmake_handling(card)` (ou `bash $PLAN handling <card>`) — TODOS os itens do card (nao so este), chamados, PRs e a situacao; o RCA e o resumo contam tudo o que foi feito (ex.: paliativo no banco por chamado **e** correcao de codigo); o `rca.md` do `pr-text` deste item vale como RCA · `rootcause` → escreva o RCA (Bug e **US de RCA**; US que nao e de RCA → `skip` com o motivo) em `$CARD_DIR/analises/rootcause.md` **no "Modelo do RCA" do prompt de Bug do PRMake** (ingles, um titulo em negrito por secao — Main Cause, Contributing Factors, Impact, Applied Solution, Action/Prevention Plan, Modified files/…/Altered data in the database, Ticket; sem codigo: "No code changes" + dados alterados) e `bash $PLAN devops <card> rootcause <arquivo>` (confere pelo prompt e recusa texto livre/em portugues; **User Story** nao tem o campo de root cause → o mesmo comando publica o RCA como comentario na discussion, com o titulo "Root Cause Analysis (RCA)" — nao repita com `comment`) · `summary` → resumo nao tecnico **PT/EN** (prompt de `bash $PLAN devops <card> config` → `analises/summary-prompt.txt`; `params.value` = contexto novo, se houver) e `bash $PLAN devops <card> summary <arquivo>` (cria comentario novo, nao apaga os anteriores) · `classify` → `params.value` = preset de `bash $PLAN devops <card> classifications` (**vazio = escolha pela evidencia do tratamento**: codigo corrigido → code-fix/code-data-fix; so dados → script-*; configuracao → configuration) + **Bug Type** (so Bug: um valor de `bugTypes` do `prmake_devops_config`, pela area/funcionalidade afetada; nunca fora da lista; **US sem Bug Type** — `prmake_devops(card, "classify", preset)`) → `prmake_devops(card, "classify", preset, bugType)` · `zero-remaining` / `initial-estimate` / `dev-test-in-qa` / `test-in-production` → `prmake_devops(card, action)` · `ready-for-qa` → como no `devops-state` (so com autorizacao da pessoa ou `validar-qa` concluida; senao `wait`); na **User Story** move para o Ready for QA da US (`devops <card> config`, linha "User Story"). Anote o estado antes (`prmake_card`) quando a acao move o card | `{action, from?, to?, value?}` | move o card: `devops-state {from, action?}`; texto/campo: `none {reason:"comentario/campo do DevOps nao se desfaz pelo PRMake"}` |
| `pr-text` | **`params.source=handling` (0117, `fechamento-tratamento`)**: o texto do PRMake do **tratamento inteiro**, sem branch — leia `prmake_handling(card)` (ou `bash $PLAN handling <card>`), e para cada PR dos itens o diff (`bash $PLAN pr-text <card> <repo> <branch>` so para ler `diff.txt`); escreva `desc.md` (o que foi feito, item por item: dados por chamado, correcao de codigo por PR, configuracao) e `rca.md` no Modelo do RCA (Applied Solution e Modified files/.../Altered data cobrem **todos** os itens) → `bash $PLAN save-pr-text <card> desc.md rca.md` (sem plano o texto vai so para o card) e anexe os dois no item. **Sem `source`**: o texto do PR **sem abrir PR** (mesmo caminho da `gerar-prmake`): `bash $PLAN pr-text <card> <params.repository> <params.branch>` → siga o `PROXIMO:` impresso (prompt configurado; Bug com `<RCA>`, US sem RCA) gerando `pr/<repo>/desc.md` (+ `rca.md`) → `bash $PLAN save-pr-text <card> <desc.md> [rca.md]` (grava no card e nos arquivos do plano; card sem plano: o texto vai no `result`). Nada de `open-pr` aqui | `{repository, branch, file}` | `none` |
| `sql-query` | **Somente leitura**: monte o SELECT a partir de `params.how` (o que conferir) e rode `bash $AB/sql-query.sh --host <alias> -d <db> -q "SELECT ..."` (`AB=~/.claude/skills/analisar-bug/scripts`; host pela regra de hosts por cliente da `analisar-bug`; `params.database` = banco/ambiente; `cognito` → `bash $AB/cognito-query.sh user <ambiente> <email>`). Resultado em arquivo: `$CARD_DIR/scripts/<nome>-resultado.md` (consulta + tabela) e, com plano, `prmake_file(card, "<nome>-resultado.md", texto, "analysis")`; no `result` a consulta (```sql```) e a **tabela com as linhas** (ate ~20, diga o total; sem dado sensivel alem do necessario) e o que ela confirma. Sem acesso (VPN/credencial) → `wait` dizendo o que falta. Nunca UPDATE/DELETE/INSERT | `{database, file, rows}` | `none` |
| `pr-review` | Revisar o PR `params.pullRequest` (numero/URL) de `params.repository`: `gh pr view <pr> --json title,headRefName,baseRefName,files` + `gh pr diff <pr>` (so leitura), compare com a analise/plano do card e as regras (branch/destino/titulo), riscos, testes que faltam, `params.focus` primeiro. **Avalie so o codigo que o PR muda** (linhas adicionadas/alteradas do diff — card 79047); problema em codigo que o PR nao mexe vai numa secao separada "Fora do PR (seguimento)", nunca como ajuste do PR. Conclusao no `result` (aprovaria / ajustes, com `caminho:linha`). **Timeline so com `params.timeline` = `sim`** (`prmake_timeline(card, conclusao curta)`); `nao`/vazio → nao publique. **Nunca aprove, comente no PR nem mescle** — quem decide e a pessoa | `{pr, verdict:"ok\|ajustes", timeline:"true\|false"}` | `none` |
| `pr-update` | **Levar o ajuste aos PRs do card** (0106): `params.from` = branch do card com o ajuste (ex.: `hotfix/79047`), `params.targets` = destinos pelas regras. Commits do ajuste = os da sub-tarefa `code` anterior (`output.commit`) ou `git log --format=%H --reverse <base>..origin/<from>` dos novos. Para **cada destino**, a branch e a da regra (`bash $PLAN branches <card> <repo>`, linha `branches-por-destino:` — ex.: development → `hotfix/79047-dev`, qa → `hotfix/79047-qa`) e o estado do PR dela (`gh pr list --head <branch> --state all --json number,state,mergedAt,url`): **PR aberto** → worktree da branch, `git cherry-pick -x <shas>` e push — o PR se atualiza, sem PR novo; **PR ja mesclado** → worktree da **MESMA branch**, atualizada com o destino sem reescrever historico (`git -C "$WT" merge --no-edit origin/<target>`; branch remota apagada no merge → recrie-a de `origin/<target>`), cherry-pick, push e **PR novo** dela para o destino (`prmake_pr_open(card, repo, <branch>, <target>, taskNumber)`; titulo pelo `PrTitlePattern`) — card 79047: o `development` ficou sem o ajuste; **PR fechado sem merge** → `wait` perguntando se reabre ou pula esse destino. **Nunca invente branch nem pergunte "qual nome de branch"** quando a regra da o nome; regra sem o destino → `wait` com o que falta. Conflito: como no `cherry-pick`. **Nunca mescle** | `{targets:"dev=atualizado, qa=pr-novo #n", commits:[...], prs:[...]}` | `revert-commit {repo, branch, sha, createdByItem:"false"}` por branch (PR novo: tambem `close-pr {repo, number}` — use o undo de maior efeito e liste os demais no `result`) |
| `review-reply` | **Responder o review e pedir nova revisao** (0106): `prmake_pr_reviews(card, params.pullRequest, params.repository)` de novo (pega os ids atuais) e a decisao da sub-tarefa `research` (`pr-diff`). **Uma resposta por comentario** com `prmake_pr_review_reply(card, number, body, commentId, repository)`: aplicado → o que mudou + commit (`sha` curto) e onde (PRs/branches levados); nao aplicado → o motivo; fora do PR → "fica como seguimento" (+ o `#n`/card do seguimento, se houver). Pedido de mudancas sem thread (texto do review) → uma resposta na conversa do PR (sem `commentId`) cobrindo os pontos. Em pt-BR ou na lingua do revisor, curto, sem citar o PRMake. Depois `prmake_pr_request_review(card, number, params.reviewers, repository)` (vazio = quem pediu mudancas). **Nunca aprove nem mescle**; nao resolva/feche thread | `{pr, replies:"<n>", reviewers}` | `none {reason:"comentario no PR nao se apaga pelo PRMake"}` |
| `card-brief` | **Racional do card, em portugues** (mesmo com o card em ingles: interprete, nao traduza), so leitura. **Entenda tudo do card** antes de escrever. **1. Pedido:** `OUTDIR=$CARD_DIR/dados bash ~/.claude/skills/analisar-bug/scripts/bug-fetch.sh <card>` e leia **inteiros** `card-resumo.txt`, `description.txt` (repro steps no Bug, descricao na US), `criterios-aceite.txt` (US) e `discussion.txt` (sem o script: `prmake_card(card, comments: 50)`); comentarios do PRMake no plano, se houver: `prmake_notes(card)`. **2. Evidencias:** `prmake_work_item_evidence(card, number)` (anexos e prints da descricao/repro/discussion vao para os arquivos do item, mesmo sem plano) e abra **cada** legivel com `prmake_work_item_files(card, number, file: "#n")` (imagem volta como imagem; PDF/Office: `curl -s -H "x-api-key: $PRMAKE_TOKEN" "${PRMAKE_API_BASE:-https://api.softhouse.app.br/api/v1}/<contentUrl>" -o $CARD_DIR/dados/<nome>` + `python3 ~/.claude/skills/analisar-bug/scripts/evidence-text.py $CARD_DIR/dados/<nome>`). **3. Estado atual:** `prmake_card(card)` (estado no DevOps, responsavel), `prmake_case_context(card)` (planos e versoes, decisoes, perguntas abertas, PRs, divergencia) e `prmake_work_items(card)` (itens feitos/pendentes, chamados). **4. Escrever** `resumo-do-pedido.md`: **texto corrido e curto, sem secoes nem formulario fixo** (3–5 paragrafos), como quem explica o card a um colega que vai assumir — o que esta sendo **pedido** (US) ou **reclamado** (Bug) e por que; **o que precisa ser feito** para atender (o entendimento da entrega/correcao, nao a solucao tecnica nem a causa, que sao da analise); e **o estado atual** (onde o card esta, o que ja foi feito, o que a discussion mudou, o que esta aguardando quem). `params.focus` (se houver) guia o que destacar. Cite a fonte so quando ajudar (comentario de <pessoa> em dd/mm, evidencia #n); o que nao da para saber pelo card, diga em uma frase. Sem senha/token/dado pessoal alem do necessario. **5. Gravar:** `prmake_work_item_file(card, number, "resumo-do-pedido.md", texto, kind: "analysis", taskNumber)` (fica nos arquivos do card; se faltar, o PRMake grava o `result` com esse nome); `params.timeline` = `sim` → `prmake_timeline(card, texto)` tambem (`nao`/vazio: nao publique). `result` = o **racional inteiro** (e a entrega) | `{file, evidences:"<lidas>/<total>", timeline:"true\|false"}` | `none {reason:"so leitura"}` (Timeline: comentario nao se apaga) |
| `env-validation` | **Validar no ambiente com prints** — leia `cat ~/.claude/skills/validar-ambiente/SKILL.md` (faltando: `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet validar-ambiente`) e siga o fluxo da sub-tarefa `env-validation`. O navegador e o script `env.sh` pelo Bash (nao e ferramenta/MCP): rode `env.sh setup` antes de concluir que falta navegador; `params.user`/`plant` vazios = o `env.sh` escolhe (quem ja tem senha nesta maquina vence o admin da planta; planta diferente → troque no seletor da tela). Fluxo: `bash ~/.claude/skills/validar-ambiente/scripts/env.sh resolve <params.environment>` → `browser start <amb> [--user <params.user>] --card <card> --task <n>` → roteiro (`params.scenario`/`expected` ou o que o card pede) com `snap`/`click`/`fill` (navegacao) e `shot` so da tela que prova cada resultado esperado (2–5 prints) → `browser stop` → `evidence <card> <item> <n> <pasta> --report validacao-<amb>.md`. **Sem senha** (exit 4), login recusado (exit 3) ou sem navegador (exit 2) → o `env.sh` (com `--task`) ja deixa a sub-tarefa aguardando a pessoa na ferramenta com o comando (`prmake-skills.sh env-credentials set <amb> <email>`) e o *Ja resolvi*: so pare (saida `AVISADO NA FERRAMENTA`; senao, `wait` voce mesmo com a orientacao). Mudanca ainda nao publicada no ambiente → PR ja mesclado (so falta a esteira) → agende a nova tentativa (`prmake_work_schedule set`, ex.: `+1h`, regra 5c) e encerre; PR ainda aberto/deploy manual → `wait` dizendo o PR/deploy que falta. DEMO/producao: so leitura. Reprovado → `fail` (nao siga para os outros ambientes) | `{environment, url, user, plant?, shots, verdict:"ok"}` | `none {reason:"so leitura/validacao"}` |
| `evidence-comment` | **Comentario com as evidencias da validacao** — o texto e **sempre** gerado; publicar e opcional. **1. Juntar:** `prmake_work_item(card, number)` (resultado de cada sub-tarefa ja feita) e `prmake_work_item_files(card, number)` — relatorios `validacao-<amb>.md` e prints (`kind: evidence`/imagens) por sub-tarefa; abra os prints que vai citar. Item de **validacao em QA** (sub-tarefa `manual`/`validation` da pessoa): o resultado que ela escreveu + os prints que ela anexou na sub-tarefa; se o card tiver outro item com `env-validation` concluida no `qa` (`prmake_work_items`), use tambem os prints dele (anote o numero para o `--from-item`). Nenhuma validacao concluida/sem resultado → `wait` dizendo o que falta. **2. Escrever** `$CARD_DIR/validacao/comentario-evidencias-<card>-item-<n>.md`, curto, **PT e EN** (`**PT** --- ... **EN** --- ...`, como o resumo), para quem acompanha o card: o que foi validado, onde (ambiente, URL, planta; usuario so pelo perfil — nunca senha/token), quando, e por resultado esperado o resultado com o **nome do print** que prova (ex.: `01-lista-planos.jpg`); reprovado/parcial: diga claramente. **3. Gravar/publicar:** `bash ~/.claude/skills/validar-ambiente/scripts/env.sh evidence-comment <card> <number> <taskNumber> <arquivo.md> [--from-item <n>]...` grava nos arquivos do item; `params.discussion` = `sim` → acrescente `--publish` (vai para a discussion do card no DevOps, com os prints citados como anexos); `nao`/vazio → **nao publique**. `result` = o **texto inteiro** (sem o script, o PRMake grava o `result` como arquivo do item) e se foi publicado | `{file, discussion:"true\|false", shots}` | `none {reason:"comentario nao se apaga"}` |
| `env-reproduction` | **Reproduzir o bug no ambiente com prints** — leia `cat ~/.claude/skills/validar-ambiente/SKILL.md` (secao "Reproduzir o bug") e siga: `params.environment` = `cliente` (padrao: o relatado no card, `env.sh card-env <card>`) ou outro; `browser start <amb|cliente> --card <card> --task <n>` → passos (`params.steps` ou os do card) com `shot` so do inicio do fluxo e do erro (defeito que a tela nao explica: `mark` → passo → `watch <s>` → `diag <nome>`, e anexe o `diagnostico-*.md`) → `browser stop` → `evidence ... --report reproducao-<amb>.md`. Sem senha/login recusado/sem navegador: o `env.sh` ja avisa na ferramenta, so pare. Producao/DEMO: o que grava vai para o sandbox do cliente ou qa. **Sem `wait` para achar tela/URL/menu, usuario, planta ou "aceitar evidencia alternativa"** (secoes "Autonomia" e "Achar a tela" da skill): nao deu para mostrar → print do que aparece + codigo que explica + `reproduced: parcial` com "Para decidir depois:" e siga para a proxima sub-tarefa. **Conclua com `complete` mesmo sem reproduzir** (o resultado e a informacao) | `{environment, url, user, plant?, shots, reproduced:"sim\|nao\|parcial"}` | `none {reason:"so leitura/reproducao"}` |
| **gestao (0099)**: `devops-query`, `devops-create`, `devops-update`, `devops-move`, `report`, `duplicates`, `understanding`, `rca-doc`, `pdf` | Leia `cat ~/.claude/skills/tarefas-de-gestao/SKILL.md` (faltando: `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet tarefas-de-gestao`) e siga o guia do kind — consulta/numeros pelo `gestao.sh` (nunca estimados), duplicado antes de criar card, tags existentes, picklists do `prmake_devops_meta`, lote > 10 cards so com confirmacao (`wait`), **nunca fechar/remover/ligar card sem a pessoa decidir**, documento como arquivo do item (+ `prmake_work_deliverable` kind `doc`), RCA no Modelo do prompt de Bug conferido (`gestao.sh rca-check`), PDF pelo servidor (`gestao.sh pdf` / `prmake_pdf`). Vale em item de epico (`E…`) e de card | conforme o kind (`tarefas-de-gestao`) | conforme o kind; card criado/editado/movido no DevOps: `none {reason: "<como voltar a mao>"}` |
| `aws-deploy-map` | **Mapear o deploy na AWS** (0100, somente leitura; o PRMake poe sozinho nos itens com codigo) — `bash ~/.claude/skills/aws-deploy/scripts/aws.sh collect <card>` (faltando: `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet aws-deploy`). Grava o retrato no PRMake (aba AWS); conclua com o resumo que ele imprime (uma linha por ambiente: "Nosso codigo esta em QA", "Ainda nao esta em Sandboxefeso"...) e os avisos. **Nunca falha o item**: sem CLI/perfil da AWS, repositorio fora da maquina ou PR ainda nao mesclado → `complete` com o aviso (o retrato fica para o botao Atualizar da aba AWS). Nao rode `aws` a mao nem tente mudar esteira | `{environments:"dev=deployed, qa=waiting, ...", collectedAt}` | `none {reason:"so leitura"}` |
| `sentry` | **Sentry dos modulos revamp** (0118, somente leitura, token pessoal de quem executa — `prmake_sentry_*`; detalhes: `bash ~/.claude/skills/analisar-bug/scripts/ref.sh consultas 3d`). **`mode=investigate`**: `prmake_sentry_issues(card, module, environment, from, to, query)` (padrao: modulo, ambiente e dia do relato do card ±1; no maximo 7 dias) → `prmake_sentry_issue` (excecao, frames do nosso codigo, tags) → `prmake_sentry_events` (clientes/ambientes) e, para o caminho ate o erro, `prmake_sentry_issue(..., eventId, breadcrumbs=60)` (logs do ILogger e chamadas HTTP antes do erro). Resultado: tabela **Issue \| O que diz \| Ambiente \| Eventos/usuarios \| 1a/ultima vez**, onde acontece (frame conferido no codigo, com fotografia `coderef` quando citar linha), desde quando (1a vez/1a release), quais clientes e os logs que explicam; link no card (`prmake_link`, title `Sentry <shortId>`). **`mode=verify`**: depois do deploy (`prmake_aws_status`), `prmake_sentry_events(card, issue, environment, from=<deploy>)` — sem eventos da release nova → `complete` dizendo ate quando olhou; com eventos → `fail` com o evento (o desvio "O erro continua no Sentry"); deploy ainda nao chegou → `wait`/agendar. Vazio → "Sentry sem ocorrencias no periodo" (nao amplie). Sem integracao → `complete` com "Sentry nao consultado (sem integracao: Minhas integracoes → Sentry)"; nunca peca o token | `{issue, environment, events, firstSeen, lastSeen, verdict?}` | `none {reason:"so leitura"}` |
| `notify` | Aviso curto no card com `params.message` (pt-BR; sem segredo nem dado de cliente alem do card): Timeline sempre — `prmake_timeline(card, markdown)`. Se `params.where` pedir Teams: o aviso no Teams e a sub-tarefa `teams-message` (o PRMake envia sozinho) — nao envie por aqui; diga no `result` que o aviso no Teams vai pela sub-tarefa de mensagem no Teams | `{where:"timeline\|timeline+teams"}` | `none` (aviso nao se apaga) |
| `teams-message` | **Mensagem no Teams — e do SERVIDOR (0122): nao execute, nao conclua, nao envie.** O PRMake envia sozinho quando chega a vez dela (a anterior terminou) — inclusive o **pedido de aprovacao do PR** que vem logo depois de cada sub-tarefa `pr` (`template = pr-approval`, etapa `aprovacao-teams-*` no plano). Ao concluir a sub-tarefa anterior, siga para a proxima depois dela (no plano: `prmake_advance` com `to` = a etapa depois da `aprovacao-teams-*`; o advance ja pula para ela). Se ainda estiver `pending` quando for a vez: `prmake_work_task(card, n, start)` (o servidor envia nessa hora). `failed` (grupo inativo, URL vencida, PR em rascunho): nao tente de novo — e da pessoa (trocar o grupo na sub-tarefa ou "Tentar de novo"); siga com as que nao dependem dela | `{group, groupName, template, title, message}` | `none` (mensagem nao se apaga) |

**Fechamento do RCA da User Story (ferramenta `fechamento-rca-us`, card 78323)** — US de RCA (`[RCA]` no titulo /
Requirement Type RCA) fecha como o Bug, so que sem campo de root cause e sem Bug Type, e **so depois da validacao em QA**:
1. `validation` "Conferir a validacao em QA e os criterios de aceite" (claude): leia o item de validacao em QA do card
   (`prmake_work_items` → `prmake_work_item(card, n)`: resultado e prints) e os CAs da analise. Tabela no `result`:
   `| CA | Resultado em QA | Evidencia |` (aprovado / reprovado / nao validado). CA reprovado, nenhuma validacao em QA, ou
   CA nao validado que a pessoa nao aceitou (as lacunas aceitas vem em `params.how`) → `wait` dizendo o que falta. Tudo
   aprovado ou lacunas aceitas → `complete`; as lacunas entram no RCA (Action/Prevention Plan) e no resumo.
2. `rootcause`: RCA no Modelo do prompt de Bug (ingles; Applied Solution = o PR mesclado e o que mudou; Ticket = o card e
   o card de origem, se houver) → `bash $PLAN devops <card> rootcause <arquivo>` (vira comentario na discussion).
3. `classify` com `params.value` (preset; US sem Bug Type). 4. `summary` PT/EN (o que mudou para quem usa + validado em
   QA, com as lacunas se houver). 5. `zero-remaining` (ja zerado → `skip`). 6. `ready-for-qa` com
   `authorization: "Item de fechamento #<n> executado por <quem pediu>"` (a execucao do item e a autorizacao) — depois,
   `prmake_situation_publish(card)` para a "Situacao atual" da discussion sair de "Pendente: validacao em QA".

**Atender o review do PR (ferramenta `atender-review-pr`, card 79047 — 0106)** — o PRMake cria o item sozinho (pendente)
quando um PR do card recebe "changes requested" (ou a pessoa/especialista cria). Os PRs dos cards ficam no **GitHub
(`electradv/*`)**, nao no Azure DevOps: leia sempre com `prmake_pr_reviews` — nunca diga que nao consegue ler sem chamar.
1. `research` (`scope: pr-diff`) "Ler o review e decidir ponto a ponto": `prmake_pr_reviews(card, pullRequest,
   repository)` (quem pediu mudancas, texto do review, threads com `arquivo:linha`, "codigo NOVO do PR" × contexto,
   desatualizado). Por ponto: **aplicar** / **nao aplicar** (motivo tecnico) / **fora do PR** (linha de contexto ou codigo
   que o PR nao mexe → seguimento, nunca ajuste deste review). `result`: tabela `| # | Comentario (id) | Onde | Codigo novo? |
   Decisao | O que fazer |`. Decisao que precisa da pessoa (discordar do revisor, mudar a solucao) → `wait` com as opcoes.
   Escreva o "O que fazer" de cada **aplicar** tambem na instrucao da sub-tarefa `code` (`prmake_work_task_update(card,
   <n do code>, description)`) — ela nasce com `instructions` vazio.
2. `code` "Ajustar o codigo na {branch}": so os pontos **aplicar**, so no codigo novo do PR, na branch principal do card
   (`hotfix/<card>` ou `feature/<card>`), um commit no `CommitMessagePattern`, push.
3. `validation`: build/testes do que mudou. 4. `pr-update` (guia acima). 5. `review-reply` (guia acima).
Seguimento (fora do PR) nao vira commit aqui: cite no `result` e na resposta; item/card novo so se a pessoa pedir.

**Visao geral do item de pesquisa/analise** (sub-tarefas `research`): o item tem (ou ganha, se faltar) o arquivo
`00-visao-geral-<id>.md` (`prmake_work_item_file(..., kind: "analysis")`, `<id>` = codigo do achado/item, ex.:
`00-visao-geral-GS-002.md`; sem codigo, `item-<numero>`) desde a criacao — a pessoa le, copia, baixa e **edita** esse
arquivo na Visao geral. **Atualize-o ao concluir cada sub-tarefa `research`** (o que ja foi confirmado entra com o selo;
o que falta continua como hipotese/a confirmar) e, na **ultima**, deixe o resumo executivo final. **Antes de regravar,
leia a versao atual** (`prmake_work_item_files(card, number, file: "00-visao-geral-<id>.md")`): o que a pessoa escreveu ou
corrigiu nele fica (incorpore, nao apague). O resumo final que a Visao geral mostra no topo, pt-BR com acentos,
no **mesmo formato visual da `analise-inicial.md`** (`bash ~/.claude/skills/analisar-bug/scripts/ref.sh analise 4` e
`4b`: selos, callouts, fotografias):
- `> [!SUMMARY]` com `**Problema:**`, `**Causa (confirmada):**` (ou `(provável)`) e `**Decisão:**`;
- `### O que vai ser feito` — tabela `| # | Onde | Mudança | Por quê |` com os selos `**Alterar**`, `**Criar**`,
  `**Remover**`, `**Só leitura**`;
- `### Evidências` — cada uma com `**Confirmado:**` ou `**Hipótese:**`;
- codigo citado = `[caminho:linhas](ref:<id>)` com fotografia (`bash $PLAN coderef <card> <ref> ...` — funciona em card
  sem plano) e prints da reproducao como `![legenda](anexo:<nome>)` (o nome do arquivo do item/plano).

Catalogo do `undo` (o `desfazer-item-de-trabalho` le exatamente isto): `close-pr {repo, number}` ·
`delete-branch {repo, branch}` · `revert-commit {repo, branch, sha, createdByItem}` · `devops-state {from, action?}` ·
`none {reason}`. Valores sempre texto.

## Exemplo — "PR master → release-version" (card 77434, item #12)
1. `#13 branch` `{repository: edv-solvace, branch: hotfix/77434-rv, from: release-version}` → regra confere
   (`release-version=hotfix/77434-rv`) → worktree + push → `complete` `output {branch, from, created:"true"}`,
   `undo delete-branch`.
2. `#14 cherry-pick` dos commits de `hotfix/77434` (ja mesclados na master) → push → `undo revert-commit
   {createdByItem:"true"}`.
3. `#15 pr` → `open-pr 77434 edv-solvace hotfix/77434-rv release-version "" desc.md --item 12` → `complete` com o JSON
   impresso. Item concluido; o merge fica com o revisor.
