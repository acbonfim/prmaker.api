# Plano de execucao no PRMake — comandos e regras

Leia so a secao que precisa: `bash ~/.claude/skills/analisar-bug/scripts/ref.sh plano <secao>` (`$PLAN` =
`~/.claude/skills/analisar-bug/scripts/prmake-plan.sh`). As regras essenciais e os comandos do dia a dia estao na SKILL.md.

## Comandos (lista completa)

Quem acompanha o card no PRMake ve, ao vivo, os planos (etapas), o que voce esta fazendo, as perguntas e os
arquivos. Por isso: **nada fica so na memoria/na maquina** — tudo o que voce produz vai para o plano em pedacos.
O PRMake tambem escreve sozinho na Timeline os marcos (perguntas, respostas, plano de correcao, etapas, chamados,
PRs mesclados, conclusao) — **nao duplique** esses registros com a `prmake-timeline`.

```bash
PLAN=~/.claude/skills/analisar-bug/scripts/prmake-plan.sh
bash $PLAN contexto <card>                                           # 1 comando: card, repro, plano (cria/retoma), comentarios, Base Solvace, KC
bash $PLAN usage <card>                                              # custo desta sessao no plano (vai sozinho ao mudar o status)
bash ~/.claude/skills/analisar-bug/scripts/prmake-card.sh <card>     # (terminal) volta para a sessao do card ou abre uma nova
bash $PLAN start <card> "Analise do bug <card>: <titulo curto>"      # cria OU retoma o plano aberto do card
bash $PLAN steps <card> - <<< '[{"key":"...","title":"...","description":"..."}, ...]'  # refina as etapas (lista parcial: so as enviadas mudam; STEPS_REPLACE=1 = plano inteiro, pendentes omitidas saem)
bash $PLAN step <card> <key> running                                  # comecou a etapa
bash $PLAN log <card> <key> progress "Lendo OrderService.cs (fluxo de aprovacao)"   # pedaco de andamento
bash $PLAN log <card> <key> finding  "UserStatus = FORCE_CHANGE_PASSWORD no pool demo"
bash $PLAN log <card> <key> decision "Nao vou consultar o SQL: o erro e de validacao no front"
bash $PLAN checkpoint <card> <key> "Onde parei / o que falta nesta etapa"   # para retomar
bash $PLAN sync <card> <key>                                          # envia arquivos novos/alterados da pasta do card
bash $PLAN step <card> <key> completed                                # terminou
bash $PLAN advance <card> <key> <proxima> "resumo curto" --result r.md # terminou + resultado na sub-tarefa + log + comecou a proxima
bash $PLAN result <card> <key> r.md                                    # completa/troca o resultado de uma etapa (card 78505)
bash $PLAN step <card> <key> cancelled "Motivo (ex.: nao necessario — bug so no front)"  # pulou
bash $PLAN block <card> <key> "Ligar a VPN e clicar em Ja resolvi (ou colar o resultado de scripts/00_x.sql)"  # travada esperando o usuario
bash $PLAN unblock <card> <key>                                       # o usuario resolveu pelo chat: volta a running
bash $PLAN control <card>                                             # entre etapas: 0 segue, 10 pausado, 11 parar
bash $PLAN wait <card>                                                # pausado: espera o "Continuar" da tela
bash $PLAN watch <card>                                               # VIGIA em segundo plano: acorda voce quando algo muda no PRMake
bash $PLAN ask <card> - <<< '[{"stepKey":"propor-solucoes","text":"...","options":[...]}]'  # pergunta
bash $PLAN wait-answers <card>                                        # espera as respostas (tela ou terminal)
bash $PLAN answer <card> <n> "resposta dada aqui no terminal"         # grava no PRMake (via claude)
bash $PLAN correction <card> "Correcao do bug <card>: <solucao>" - <<< '[...etapas...]'  # plano de correcao
bash $PLAN use <card> analysis|correction                             # em qual plano os comandos agem
bash $PLAN link <card> <key> <url> "titulo" [--blocks]                # anexa link (chamado/doc) a etapa
bash $PLAN notes <card> [n]                                           # comentarios do usuario no plano + anexos baixados
bash $PLAN attachment <card> "<ref>"                                  # baixa um arquivo citado ("imagem 2", "#12", nome)
bash $PLAN note <card> "texto" [arquivos...] [--step key]             # voce comenta no plano (resposta/observacao)
bash $PLAN settings <card>                                            # configuracao das skills no PRMake
bash $PLAN branches <card> <repo> [--flow f] [--base b]               # branches/PRs/titulos do repo (da configuracao)
bash $PLAN pr-text <card> <repo> <branch-correcao>                    # prompt configurado + diff (layout padrao)
bash $PLAN save-pr-text <card> desc.md rca.md <key>                   # salva descricao/RCA no card do PRMake
bash $PLAN open-pr <card> <repo> <branch> <destino> "<titulo>" desc.md   # abre PR (nunca merge) — linha pronta no `branches`
bash $PLAN status <card> completed "" "$CARD_DIR/analises/analise-inicial.md"   # fim do plano ativo
```

## Comecar, retomar e refinar as etapas
- **Comece por ele.** Assim que souber o numero do card (passo 1), rode `start`. Se ele responder
  `PLANO INDISPONIVEL` (PRMake fora do ar ou sem o recurso), siga normalmente: os comandos do plano viram
  no-op. Se ja existir um plano aberto (analise **ou correcao**), o `start` **retoma** o mais recente e imprime
  as etapas com status, checkpoints, perguntas, links e arquivos: continue da **primeira etapa pronta**, usando
  o checkpoint; rode `pull` se a pasta do card nao tiver os arquivos. **Analise ja concluida sem plano de
  correcao** (inclusive a feita na versao anterior da skill, que parava em `publicar`): o `start` a reabre para
  o passo 6 (acrescenta `propor-solucoes` se faltar) — **nao refaca a analise**; use a analise publicada
  (`analises/analise-inicial.md`) para propor as solucoes. So use `start ... --new` se o usuario pedir uma
  analise nova do zero.
- **Refine o plano de analise** depois de ler o card (passo 2): ajuste titulos/descricoes ao caso concreto (a
  descricao diz *o que vai ser feito*), remova/cancele (com motivo) o que nao se aplica e acrescente o que
  surgir. Keys: minusculas, numeros, `-`/`_`, estaveis (nunca renomeie uma key).
Etapas padrao da analise (o `start` cria se voce nao passar outras; vem do PRMake — `AnalysisDefaultSteps` do Skills
Configurations, 0063): `identificar-card`, `coletar-dados`, `consultar-base` (Base Solvace antes do codigo; a trava da
engenharia reversa vale aqui), `consultar-sentry` (0118: modulo revamp com erro relatado — a issue do Sentry diz onde, desde
quando e quais clientes; senao cancele com o motivo — `ref.sh consultas 3d`), `investigar-codigo` (confirmar no codigo), `consultar-ambiente` (cancele com motivo so se o caso nao depender de dados; se depender, nao
fecha sem o banco — `ref.sh consultas 3c`), `causa-raiz`,
`montar-analise`, `publicar`, `propor-solucoes`.

## Em cada etapa e entre etapas (control, pausa)
- **Em cada etapa:** `step running` → `log` a cada acao relevante (arquivo lido, hipotese, achado, decisao,
  consulta — frases curtas, markdown ok; `finding` para achados, `decision` para escolhas, `warning`/`error`
  para problemas) → salve os arquivos na pasta do card e rode `sync <card> <key>` → `checkpoint` → `step completed`.
- **Entre etapas (e antes de qualquer coisa demorada):** `control`. Exit **10** = pausado pelo usuario: rode
  `wait <card> 3600` **em segundo plano** (Bash com `run_in_background: true`), avise que ficou pausado e encerre a
  sua vez — quando o usuario clicar *Continuar* no PRMake o comando termina e te acorda (exit 0 = continue;
  11 = cancelado: pare). Exit **11** = cancelado/concluido pela tela: pare e
  nao envie mais nada. O `control` tambem lista: etapas **canceladas** (pule), **prontas** (pode comecar),
  **aguardando o usuario** (as que voce bloqueou), **aguardando** (resposta/chamado/merge — nao mexa), **perguntas
  sem resposta** e as **pendencias do usuario** que o PRMake mostra para ele.
## Etapa travada esperando o usuario (block)
- **Etapa travada por algo que so o usuario resolve** (o Claude Code barrou o comando por permissao/auto mode, VPN
  desligada/timeout, credencial ausente, acesso negado): `block <card> <key> "<texto>"` **na hora** — a etapa sai de
  "em andamento" e o PRMake mostra "Aguardando voce" no topo do plano, na linha da etapa, no sino e no titulo da aba,
  com o botao *Ja resolvi*. O texto e **para a pessoa** (linguagem simples, sem numero de feature/regra interna, sem
  nome de script interno da skill — card 79218) e acionavel e curto: o que fazer (ex.: liberar a regra
  `Bash(bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh:*)` ou rodar
  `bash ~/.claude/skills/.prmake/prmake-skills.sh permissions`; ligar a VPN) e a alternativa (rodar a consulta e
  colar o resultado num comentario). Diga o mesmo no chat, siga com outras etapas prontas que nao dependem disso e
  rode o vigia. Quando o vigia imprimir `PENDENCIA RESOLVIDA` (ou o usuario resolver pelo chat → `unblock`), rode
  `step <key> running` se preciso e **tente de novo**. Nunca deixe a etapa `running` parada so com um `log warning`.
## Etapas do usuario e vigia (watch)
- **Etapas do usuario** (`executor: user`, ex.: abrir o chamado, validar em QA): diga ao usuario o que fazer
  (com o texto/arquivos prontos) e **siga com as outras etapas prontas** — o usuario conclui a dele na tela.
- **Nunca fique parado esperando o PRMake sem o vigia.** O PRMake nao consegue chamar esta sessao; quem te
  acorda e um comando rodando em segundo plano. Sempre que a sua vez for terminar com algo pendente de fora
  (etapa do usuario, chamado, PR aguardando merge, perguntas, plano pausado), rode
  `bash $PLAN watch <card>` **em segundo plano** (Bash com `run_in_background: true`) e so entao encerre a vez
  dizendo o que esta aguardando. Quando o vigia terminar, a saida diz o que mudou (etapa concluida pelo
  usuario, chamado resolvido, PR mesclado → etapa de PR concluida, respostas, pausa/continuar, plano
  concluido/cancelado): rode `control` e **continue sozinho** com a proxima etapa pronta — sem pedir ao usuario
  para escrever nada. Se ainda restar espera, rode o vigia de novo. Exit 11 = plano concluido/cancelado: faca o
  relatorio final (passo 9) e pare. O usuario nao precisa clicar em nada nem avisar no chat.
  (Se a sessao for fechada, o vigia morre junto — `/analisar-bug <card>` retoma depois.)
## Comentarios e anexos do usuario
- **Comentarios e anexos do usuario (PRMake)** — o usuario pode escrever comentarios no plano e anexar imagens
  (arrastando, colando com Ctrl+V ou pelo icone de anexo) e arquivos (logs, planilhas, PDFs). Cada comentario e
  cada arquivo tem um **numero por card** (`comentario #3`, `anexo #12`), o mesmo nas abas Analise e Correcao.
  **Isso e entrada da analise, com o mesmo peso dos repro steps**:
  - Rode `prmake_notes` (MCP; sem MCP: `notes <card>`) logo depois do `start` (antes de investigar), sempre que o vigia (`watch`) ou o
    `wait-answers`/`control` avisar que os comentarios mudaram, e antes de propor solucoes ou montar o plano de
    correcao. Ele imprime os comentarios (marca os **novos**) e **baixa os anexos** para
    `$CARD_DIR/anexos-prmake/`, mostrando o caminho local de cada um.
  - **Abra cada anexo novo com a ferramenta Read** (imagens aparecem para voce; PDF com `pages`; logs/CSV/JSON
    como texto) e considere o que ele mostra: tela com erro, dados, passo a passo, configuracao. Registre com
    `log <card> <key> finding "Considerado o anexo #12 (print da tela X): ..."` e cite comentarios/anexos na
    analise e nas decisoes.
  - **Referencias**: quando o usuario — aqui no terminal, numa resposta dada no PRMake ou num comentario — disser
    "veja a imagem 2", "olha o anexo #12", "o print.png", "comentario 3", resolva antes de responder:
    `attachment <card> "imagem 2"` / `attachment <card> "#12"` / `attachment <card> print.png` (baixa e mostra o
    caminho) ou `notes <card> 3`, e **abra o arquivo com Read**. Nunca diga que nao consegue ver um anexo do
    PRMake sem tentar esses comandos. Ambiguo (o comando lista candidatos) → pergunte qual.
  - Se o comentario pedir algo (ex.: "considere tambem o ambiente X"), trate como instrucao do usuario; se mudar
    o plano, ajuste as etapas. Pode responder no proprio plano com `note <card> "..."` (aparece na tela e na
    Timeline) — util quando o usuario comentou pela tela e nao esta no terminal.
  - **Comentario/anexo que muda a analise com perguntas abertas** (card 75648): ao refazer as solucoes, revise
    **cada pergunta ainda aberta** — nenhuma que perdeu o sentido pode ficar esperando o usuario. Ver
    `$REF correcao 6` ("Nova rodada de perguntas").
## Falha de rede e PII
- **Falha de rede** nao interrompe a skill: o envio vai para uma fila local e e reenviado na proxima chamada
  (`flush` forca). Erro 400 (ex.: plano cancelado) interrompe — leia a mensagem.
- PII: o que vai para o plano fica visivel no PRMake — mesmo cuidado da timeline.

## Executor do PRMake e MCP (0039)
- **Quem abre a sessao**: o `prmake-agent` (servico na maquina do usuario) quando alguem clica em "Analisar com Claude"/
  "Continuar com Claude", responde pela tela, conclui uma etapa dele, resolve um chamado, um PR e mesclado ou a regra
  automatica do DevOps pede. O ambiente traz `PRMAKE_EXECUTOR=1`, `PRMAKE_CARD` e `PRMAKE_REQUEST_ID`.
- **Encerrar a vez e o normal**: com algo pendente de fora, registre no plano (pergunta, `block`, etapa `waiting` com o
  motivo) e termine. `watch`, `wait` e `wait-answers` nao esperam (exit 12) — o PRMake cria o proximo pedido e retoma
  esta sessao (`claude --resume`) quando houver trabalho. Pausa pela tela por mais de 10 min encerra o processo; o
  "Continuar" retoma. Cancelar pela tela mata o processo na hora.
- **Correcao numa sessao nova (0049)**: quando o card passa para a correcao (respostas de `propor-solucoes` dadas ou
  plano de correcao aberto), o executor nao retoma a sessao da analise — abre outra, com o prompt pedindo
  `contexto-correcao <card>` (resumo deixado no checkpoint de `propor-solucoes`, respostas, comentarios, arquivos). As
  retomadas seguintes da correcao continuam essa sessao nova. O prompt manda **ler esta SKILL.md** (`cat`) em vez de
  invocar a skill: o `model: opus` do cabecalho valeria para a execucao inteira e a correcao roda no modelo configurado
  (`ExecutorCorrectionModel`) — nao chame a ferramenta Skill nessa sessao. "Skills Configurations" → `ExecutorCorrectionNewSession`.
- **Comentario retoma na hora (0080)**: a conversa com as pessoas e do Especialista do caso; comentario no plano e
  instrucao explicita (proposta aceita, "Levar para o plano") e o executor retoma o card na hora. Leia **todos** os
  comentarios novos (`prmake_notes`) e atenda-os juntos.
- **Sem prompt de permissao**: merge/aprovacao de PR, push forcado ou em branch protegida, escrita em banco/Cognito sao
  bloqueados pelo executor (o comando volta com "Bloqueado pelo executor do PRMake") — registre no plano o que precisa
  de uma pessoa e siga.
- **Worktree por card**: `WT="$(bash $PLAN worktree <card> <pasta-do-repo> <branch> <base>)"` cria
  `<pasta-do-repo>/../.prmake-wt/<card>/<repo>`; trabalhe com `git -C "$WT" ...` e caminhos absolutos dentro de `$WT`.
  O executor remove o worktree 7 dias depois que o plano termina. Fora do executor: `PRMAKE_WORKTREE=1` faz o mesmo.
  Projeto Node: o `worktree` ja liga o `node_modules` do clone principal (macOS/Linux) — nao instale dependencias nem
  crie o link na mao. Testes so pelo `$PLAN test <card> "$WT"` (ver `$REF correcao 8`).
- **MCP** (`mcp__prmake__*`, 0039/0041): `prmake_plan`, `prmake_steps`, `prmake_step`, `prmake_advance`, `prmake_log`,
  `prmake_checkpoint`, `prmake_control`, `prmake_block`/`prmake_unblock`, `prmake_ask` (com `replaces`)/`prmake_answer`/`prmake_answers`/`prmake_cancel_questions`,
  `prmake_notes`, `prmake_attachment`, `prmake_link`, `prmake_correction`, `prmake_plan_status`, `prmake_config`,
  `prmake_devops_config`, `prmake_card`, `prmake_devops` (registra na Timeline; `classify`), `prmake_timeline`,
  `prmake_queue`. Mesmo efeito do script no PRMake; `phase` escolhe analise/correcao (padrao: o plano aberto mais
  recente). O custo da sessao vai pelo `status` do script (ele conta as chamadas MCP × script para o comparativo).
