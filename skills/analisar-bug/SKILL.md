---
name: analisar-bug
description: Faz a analise (triagem tecnica) de um bug a partir do card no PRMake/Azure DevOps e do codigo do repositorio, publica a analise na Timeline, propoe solucoes perguntando ao usuario (responde no PRMake ou no Claude) e monta e executa o plano de correcao (codigo, PRs por repositorio seguindo o fluxo de branches Solvace, chamados), que o PRMake transforma em item de trabalho (entregas independentes viram itens proprios) — so abre PRs, nunca faz merge. Card User Story vai para a skill analisar-us. Tudo vai para o plano de execucao no PRMake em tempo real (o usuario acompanha, pausa, continua ou cancela pela tela do card; se a sessao cair, retoma de onde parou). Usa a Base Solvace (engenharia reversa + regras de negocio do Knowledge Center) antes de vasculhar codigo. Descobre o card pela branch atual (hotfix/<card> ou bugfix/<card>) ou por um numero informado. Considera os comentarios, imagens e arquivos que o usuario anexou no plano pelo PRMake. Use quando o usuario pedir para "analisar bug", "fazer analise inicial", "triagem de bug", "investigar o card", "retomar o card" ou similar — e tambem quando ele pedir para ver/analisar um anexo, imagem ou comentario do plano de um card no PRMake ("veja a imagem 2 do card 74519", "olha o anexo print.png", "leia o comentario 3").
model: opus
---

# analisar-bug

Leva um bug **da analise a correcao**, em duas fases, cada uma com o seu plano de execucao no PRMake:
1. **Analise** — repro steps + comentarios do usuario, Base Solvace, codigo, causa raiz provavel, analise na
   Timeline e **solucoes propostas como perguntas ao usuario**.
2. **Correcao** — com as respostas, **plano de correcao** proprio do caso (codigo, PRs por repositorio, chamados,
   configuracao, orientacao ao cliente) e execucao da sua parte. **Voce so abre PRs — nunca faz merge.**

Instalada e atualizada pelo PRMake (fonte: `skills/analisar-bug` no repositorio do PRMake — nao edite a copia
instalada). Depende da skill `base-solvace` (instalada junto). Token: env `PRMAKE_TOKEN` ou
`~/.claude/prmake-token.txt` (HTTP 401/403 = token expirou).

```bash
PLAN=~/.claude/skills/analisar-bug/scripts/prmake-plan.sh    # plano de execucao (lista completa: ref.sh plano comandos)
REF=~/.claude/skills/analisar-bug/scripts/ref.sh              # referencias por SECAO: ref.sh [arquivo] [secao]
KB=~/.claude/skills/base-solvace/scripts/kb.sh               # Base Solvace: index [termos] | show <projeto> [secao] | find <termo>
KC=~/.claude/skills/base-solvace/scripts/kc.sh               # Knowledge Center: search <termos> | article <n>
MLG=~/.claude/skills/base-solvace/scripts/mlg.sh             # Multilingual (0107): search "<texto>" | exists "<termo>" | check --repo <wt>
```

## Economia de tokens (vale para todo o fluxo)
O custo e **respostas × contexto**: tudo o que entra (saida de comando, arquivo lido) e relido em **cada resposta
seguinte** — 10 KB lidos cedo numa analise de 80 respostas = ~200 mil tokens. Por isso:
- **Plano junto com a investigacao, nunca numa resposta so dele**: cada resposta sua relê o contexto inteiro (100+ mil
  tokens no meio da analise) — registrar o plano numa resposta separada custa o mesmo que investigar. Mande o registro
  (`prmake_advance`, `prmake_step`, `prmake_file`, `prmake_log`, `prmake_timeline`, `prmake_evidence`, `prmake_checkpoint`)
  **na mesma resposta** da proxima ferramenta da investigacao (chamadas em paralelo). Etapas que terminam juntas
  (identificar-card + coletar-dados; causa-raiz + montar-analise; publicar → propor-solucoes) vao num **advance so**:
  `prmake_advance(card, from, to, message, result, then: [{from, to, message, result}])`. Card 80284: 19 das 44 respostas
  da analise foram so de plano — mais caro que a investigacao inteira.
- **Saida curta sempre**: comando que pode devolver uma linha enorme (JSON numa linha: `settings`, `devops <card> config`,
  `jq -c`) vai com `| cut -c1-300 | head -40` — `grep` numa saida de uma linha so nao corta nada (no 80284,
  `settings | grep ticket` trouxe 25 mil caracteres que ficaram relidos ate o fim).
- **Contexto inicial num comando**: `bash $PLAN contexto <card>` ja traz os campos do card (`dados/card-resumo.txt`),
  repro steps, plano, comentarios/anexos, os projetos da Base Solvace e os artigos do KC ligados ao card. Nao abra
  `card.json`, nao rode `kb.sh index` sem termos nem repita essas buscas.
- **Referencias so por secao, so na hora**: `bash $REF <arquivo> <secao>` (tabela no fim). **Nunca** `cat`/Read de
  um arquivo inteiro de `references/`, nunca varios de uma vez, nunca "para ja ter". Esta SKILL.md ja esta no
  contexto — nao a releia (so se o passo 0 disser que atualizou).
- **Engenharia reversa primeiro (0052, obrigatorio)**: o `contexto` ja traz o bloco `=== ENGENHARIA REVERSA` com os
  itens do modulo do card (regras `RN`, casos de uso `UC`, telas, endpoints, tabelas) que casam com o titulo/repro — e o
  texto dos primeiros. Investigue **a partir deles**: `prmake_base_search(query, module, kinds, card)` para outros
  assuntos (barato: so referencias) → `prmake_base_get(refs, card)` para o texto do item → `prmake_base_impact(tabela|item)`
  para quem mais usa. **Sempre com `card`** (registra a consulta). O codigo entra so para **confirmar o `Onde:`** que o
  item cita (Read com offset/limit naquele arquivo:linha) ou quando a base nao tem o assunto — ai e lacuna: diga qual e
  registre (`arch.sh suggest <modulo> re-funcional lacuna.md --kind gap --card <card>`). Modulo com engenharia
  **COMPLETA**: a etapa `consultar-base` (0063; em plano antigo, `investigar-codigo`) so conclui citando no resumo os
  itens usados (`revamp-kaizen#RN-012`) ou `lacuna: ...` — o PRMake recusa o `advance` sem isso. Cite os IDs tambem na analise e no RCA. O consumo do plano
  (0055) mede de onde voce leu: engenharia reversa × base antiga × codigo **confirmando** um item (o arquivo que o `Onde:`
  cita) × codigo **explorando** (sem item que o cite — vira candidato a lacuna na tela).
- **Historico desempata o modulo (0097)**: o bloco da engenharia reversa do `contexto` (e o `for-card`) pode trazer a linha
  **"Pelo historico (cards parecidos …)"** — os modulos que cards de titulo/repro parecidos REALMENTE leram. O campo Module
  erra ("All", modulo trocado — 77697, 78266, 77698): quando ele e generico, nao casa com o titulo ou diverge do historico,
  comece pelos modulos do historico (`prmake_base_search` com `module` deles) e diga na analise de onde veio o modulo.
- **Item desatualizado = confirmar no codigo antes de citar (0097)**: item marcado **"(codigo mudou desde a geracao —
  confirme no codigo)"** (no `contexto`, no `prmake_base_search`/`prmake_base_get`) teve o trecho citado alterado na master
  depois da geracao. Use-o como mapa, mas **abra o `Onde:` dele** (Read com offset/limit, na copia da master) e confirme a
  regra antes de cita-la na analise, na causa raiz ou no RCA; divergiu → `log warning` + lacuna/sugestao no item
  (`arch.sh suggest <modulo> re-<doc> ... --item <ID>`). Esse codigo conta como "confirmando", nao "explorando".
- **Nunca pule a engenharia reversa pelo `contexto` (0060)**: se ele disser "nao publicada"/"nenhum modulo casou", o campo
  Module do card pode ter apontado o mundo errado (card 75294: "Checklist" foi para o revamp e a tela era do legado, que
  tinha engenharia reversa). Antes de `kb.sh`, rode `prmake_base_search` **sem `module`** com o nome da tela/relatorio e
  os termos do card **em portugues e em ingles** (os cards vem em ingles: "Compliance per Checklist" = "Cumprimento por
  Checklist"; "calendar" = "calendario/data"). So sem nenhum item, a base antiga.
- **Lacuna obrigatoria (0060)**: tudo o que voce precisou ler no codigo **sem item que o cite** (codigo "explorando") e
  fez parte da causa vira lacuna registrada antes de publicar — `arch.sh suggest <modulo> re-<doc> lacuna.md --kind gap
  --card <card> --item <ID do item mais proximo>` (ex.: a conversao de datas do filtro salvo, ao lado de `UI-009`). Diga
  na analise quais lacunas registrou. E isso que faz a proxima analise do mesmo assunto nao precisar do codigo.
- **Voltar a base sempre que surgir duvida (0063)** — a consulta nao e so no comeco:
  1. **Antes de abrir um arquivo, funcao ou tabela que nenhum item usado cita**: `prmake_base_search` pelo nome dele
     (arquivo, metodo, `TB_...`, tela) com o card. Achou item → leia e siga por ele; nao achou → abra o codigo, e o que
     ele mostrar e parte da causa vira lacuna (regra acima).
  2. **Hipotese nova, outra tela ou outro modulo no caminho** (ex.: o helper compartilhado, a integracao): volte a
     `prmake_base_search`/`prmake_base_get` antes do codigo — inclusive em `consultar-ambiente` e `causa-raiz`.
  3. **Antes de propor solucoes**: `prmake_base_impact` em **cada ponto de alteracao** de cada opcao (arquivo, funcao,
     tabela, item) e cite o resultado na opcao ("o `getFilters` e usado por N telas em M modulos: ..."). Opcao que
     mexe em codigo compartilhado sem esse levantamento e estimativa no escuro.
- **Base antiga (modulo sem engenharia reversa)**: a PRIMEIRA consulta sobre o codigo e a base:
  `kb.sh show <projeto> modulos` do mundo certo — legado (`legado-<modulo>`: telas → `.asp`/controller → service/SP)
  ou revamp (`revamp-<modulo>`); o `contexto` mostra os dois. So entao os arquivos que ela aponta. Outro modulo:
  `kb.sh index <termos>`; nao sabe o mundo: `kb.sh show edv-solvace modulos` (glossario de siglas → projeto). Base sem o
  caso → busca **so na pasta do modulo, na copia da master** (`revamp-repos.sh master <repo>`; nunca `grep -r` na pasta de todos os
  repositorios) e, ao achar, registre a lacuna
  (`arch.sh suggest <projeto> modulos lacuna.md --kind gap --card <card>`); varredura ampla inevitavel → subagente
  `Explore` (volta so o resumo). Diga no `advance` de `consultar-base` qual secao da base usou.
- **Saidas curtas**: `head`/`grep -m`/`sed -n` com limite; SQL/logs longos → `$CARD_DIR/dados/` e leia so o trecho.
- **Menos turnos**: agrupe comandos independentes numa chamada (`>/dev/null` no que so confirma), troque de etapa
  com `advance`, `log` curto; nada de "vou fazer X" sem fazer.
- **Toda etapa conclui com RESULTADO (card 78505)**: cada etapa vira uma sub-tarefa do item e a pessoa abre a
  sub-tarefa para ver o que ela entregou — **na hora em que a etapa termina**, nao so no fim. Conclua sempre com
  `prmake_advance(card, from, to, message, kind, result)` (script: `advance ... --result <arquivo.md>`); `message` e o
  resumo de uma linha, `result` e o markdown rico, no mesmo estilo da analise (callout `> [!SUMMARY]`, selos
  `**Confirmado:**`/`**Hipotese:**`, tabelas, `ref:`). Por tipo de etapa:
  - `identificar-card`/`coletar-dados`: tabela do card (tipo, estado, area, cliente/ambiente, versao) + o pedido em 2-3
    linhas + evidencias abertas (`#n` e o que mostram);
  - `consultar-base`: tabela **Item | O que diz | Uso no caso** com os itens consultados e encontrados (`modulo#ID`),
    as buscas feitas (termos) e as lacunas; KC: `ART-n` usados ou "sem artigo";
  - `consultar-sentry` (0118): tabela **Issue | O que diz | Ambiente | Eventos/usuarios | 1a/ultima vez** com o link de cada
    issue, o frame do nosso codigo (arquivo:linha:funcao — "a conferir no codigo"), os clientes/ambientes (tags) e os logs
    antes do erro que explicam o caminho (breadcrumbs relevantes, nao todos); ou "Sentry sem ocorrencias no periodo";
  - `consultar-ambiente`: por consulta, o host/banco, a SQL em bloco ```sql``` e uma **tabela com as linhas** (corte
    em ~20 linhas e diga o total); Cognito/logs do mesmo jeito; o que cada resultado confirma;
  - `investigar-codigo`: repositorio + commit lido e os trechos como fotografia `[caminho:linhas](ref:<id>)` (o PRMake
    mostra o codigo) — uma linha por trecho dizendo o que confirma; o fluxo reconstruido em passos numerados;
  - `causa-raiz`: a analise detalhada — causa confirmada, hipoteses priorizadas (confirmado × hipotese, com
    evidencia), pontos suspeitos `ref:`, por que acontece so neste caso. **Hipotese que decide a solucao se prova antes de
    concluir** (card 79047): reproduza no ambiente com o diagnostico do navegador (`validar-ambiente`, secao
    "Diagnostico": `mark`/`watch`/`net`/`console`/`diag`), confira o commit implantado pela esteira do ambiente
    (`sourceRevisions` + `git merge-base --is-ancestor`) e leia os logs. So depois disso e "nao provado", dizendo o que
    foi tentado; nunca "peca um HAR a alguem" sem ter tentado a captura;
  - `montar-analise`/`publicar`: o que foi gerado (arquivos, scripts) e o link/resumo publicado;
  - `propor-solucoes`: as opcoes (tabela pros/contras/risco/impacto) e as perguntas feitas.
  Esqueceu ou faltou dado: `prmake_step(card, key, result: ...)` / `bash $PLAN result <card> <key> arquivo.md` completa
  depois (substitui o anterior). Nunca conclua etapa com resultado vazio.
- **Analise → correcao sem carregar a analise (0049)**: a analise termina deixando o **resumo para a correcao** no
  checkpoint de `propor-solucoes` (`$REF correcao 6`). No executor a correcao comeca numa **sessao nova** so com ele
  (`contexto-correcao`) — nao rele a conversa da analise a cada resposta.

## Comandos do plano no dia a dia — MCP primeiro
Com as ferramentas `mcp__prmake__*` na sessao (MCP do PRMake), conduza o plano por elas: menos tokens, sem bash/jq.
Elas chegam "adiadas": carregue as que vai usar **uma vez, no inicio**, num unico
`ToolSearch("select:mcp__prmake__prmake_base_search,mcp__prmake__prmake_base_get,mcp__prmake__prmake_base_impact,mcp__prmake__prmake_advance,mcp__prmake__prmake_step,mcp__prmake__prmake_log,mcp__prmake__prmake_block,mcp__prmake__prmake_ask,mcp__prmake__prmake_control,mcp__prmake__prmake_plan,mcp__prmake__prmake_file,mcp__prmake__prmake_checkpoint,mcp__prmake__prmake_standards,mcp__prmake__prmake_standards_check,mcp__prmake__prmake_evidence,mcp__prmake__prmake_evidence_reading,mcp__prmake__prmake_attachment,mcp__prmake__prmake_handling,mcp__prmake__prmake_timeline,mcp__prmake__prmake_flows,mcp__prmake__prmake_plan_flow")`
(nova rodada de perguntas: `prmake_answers,prmake_cancel_questions`)
(as outras so quando precisar). Sem as ferramentas (MCP nao registrado) use o script — mesmo efeito no PRMake.

| O que | MCP | Script (reserva) |
|---|---|---|
| **Base Solvace (antes do codigo)**: itens da engenharia reversa, secoes, KC · impacto entre modulos | `prmake_base_search(query, module?, kinds?, card)` · `prmake_base_get(refs, card)` · `prmake_base_impact(term)` · `prmake_base_module(module)` | `kb.sh re find` · `kb.sh re get <m>#<ID> --card` · `kb.sh show` |
| concluir etapa (com o resultado) e iniciar a proxima | `prmake_advance(card, from, to, message, kind, result)` | `advance <card> <key> <proxima\|-> "resumo" [finding] --result r.md` |
| completar o resultado de uma etapa | `prmake_step(card, key, result: ...)` | `result <card> <key> r.md` |
| mudar etapa / registrar andamento | `prmake_step(card, key, status, reason)` · `prmake_log(card, message, kind, stepKey)` | `step` · `log` |
| criar/refinar etapas · onde parei | `prmake_steps(card, steps)` · `prmake_checkpoint(card, key, text)` | `steps` · `checkpoint` |
| entre etapas (pausado? cancelado?) | `prmake_control(card)` (`action`: continue/wait/stop) | `control` (0/10/11) |
| travada esperando o usuario | `prmake_block(card, key, text)` · `prmake_unblock` | `block` · `unblock` |
| perguntar · resposta dada no chat · cancelar/substituir | `prmake_ask(card, questions)` (`replaces: [n]` na revisada) · `prmake_answer(card, n, text)` · `prmake_answers` · `prmake_cancel_questions(card, [n], motivo)` | `ask` · `answer` · `answers` · `cancel-questions` |
| comentarios e anexos do usuario | `prmake_notes(card)` · `prmake_attachment(card, "imagem 2")` (ja mostra a imagem) | `notes` · `attachment` + Read |
| **evidencias do card no DevOps** (0076: anexos, prints da descricao e da discussion) | `prmake_evidence(card)` · `prmake_attachment(card, "#n")` | `evidencias` · `attachment` + Read · `evidence-text.py` |
| **leitura de evidencia** (0128: video, audio, zip, grande demais → texto) | subagente `leitor-de-evidencias` (grava com `prmake_evidence_reading`) | `leitor-de-evidencias/scripts/ev.sh` (`baixar`, `video`, `enviar`) |
| **Sentry** (0118, modulo revamp com erro relatado; so leitura, token de quem pediu) | `prmake_sentry_issues(card, module, environment, from, to, query)` · `prmake_sentry_issue(card, issue)` · `prmake_sentry_events(card, issue, query?)` | — (`$REF consultas 3d`) |
| estado do plano / retomar | `prmake_plan(card)` (etapas com checkpoint, atividade, links) | `resume-info` |
| link/chamado na etapa · plano de correcao | `prmake_link(...)` · `prmake_correction(card, title, steps)` | `link` · `correction` |
| contexto da passagem ao entrar em espera (0075) · situacao atual | `prmake_handoff(card, text)` | `handoff` · `situation` |
| arquivo nos arquivos do plano (script `.sql`, analise `.md`, texto do chamado) | `prmake_file(card, name, content, kind?, key?)` | `upload` · `sync` |
| **itens/etapas ricos (0087)** — codigo, linha, fotografia, regras da Base, arquivos e imagens no item | ver *Itens de trabalho ricos* em `references/correcao.md` | — |
| **fotografia do codigo citado** (0075: popover com codigo real, diff e notas) · ajustar why/notas | `prmake_code_ref(card, reference, ...)` (so ajuste) | **`coderef`** (le o arquivo local — sempre por ele) |
| configuracao · card do DevOps · mover o card | `prmake_config` · `prmake_devops_config` · `prmake_card(card)` · `prmake_devops(card, action)` | `settings` · `devops <card> config` · `devops` |
| Timeline | `prmake_timeline(card, markdown)` | skill `prmake-timeline` |
| **regras do card** (0085: fluxo, base, nome de branch por destino, padroes) · **itens de trabalho** (listar, criar entrega separada) | `prmake_rules(card, skill: "analisar-bug")` · `prmake_work_items(card)` · `prmake_work_item(card, n)` · `prmake_work_item_create(card, ..., planPhase: "correction")` | `rules <card> --skill analisar-bug` (cache `dados/regras.md`) · `work-items [n]` |
| **review do PR** (0106, GitHub) · **licao aprendida** | `prmake_pr_reviews(card, number)` · `prmake_lesson_record(...)` / `prmake_lesson_signal_dismiss(signal, reason)` | — |
| **agendar** etapa/sub-tarefa ou item para uma hora conhecida (0103) · validacao pos-merge agendada/em espera sem data | `prmake_work_schedule(card, number, set\|park\|clear\|run-now, at?)` · `prmake_env_validation(..., scheduledAt? \| parked?)` | — |

**Sempre pelo script** (arquivos locais, git, custo): `contexto` (inicio), `sync`/`upload`, `branches`, `worktree`,
`pr-text`/`save-pr-text`/`open-pr`, `watch`/`wait` (fora do executor) e `status <card> completed|failed` ao concluir o
plano (envia o custo da sessao). Depois de `prmake_correction`, se for usar o script: `bash $PLAN use <card> correction`.

## Regras que valem sempre
- **O que a pessoa le e para a pessoa (card 79218).** Motivo de espera/bloqueio (`block`, `wait`, `step ... waiting`),
  pergunta, resultado e situacao aparecem na tela de quem trata o card: linguagem simples, dizendo **o que aconteceu e
  o que fazer**. Nunca: numero de feature ou de regra interna do PRMake (0075, 0087...), "a copia local", nome de script
  ou funcao interna da skill, caminhos de arquivo da skill, jargao do Claude Code. Skill desatualizada ou comando que
  falta na skill: trave com **"A skill <nome> desta maquina esta desatualizada. Para atualizar, rode no terminal: `bash
  ~/.claude/skills/.prmake/prmake-skills.sh update --force <nome>` e depois clique em Ja resolvi."** **Nunca** edite
  nem sugira editar arquivos de `~/.claude/skills` para contornar uma regra ou suprir um comando (a governanca barra).
- **Plano de execucao obrigatorio**: tudo o que voce produz vai para o plano em pedacos; `control` entre etapas;
  nunca encerre a vez com algo pendente de fora sem o vigia (`watch` **em segundo plano**), exceto no modo executor.
  O PRMake escreve sozinho os marcos na Timeline — nao duplique.
- **Modo executor (`PRMAKE_EXECUTOR=1`: sessao aberta pelo PRMake, sem terminal)**: ninguem le esta sessao. Nada de
  `watch`/`wait`/`wait-answers` (saem com exit 12) nem pergunta no chat: o que depende de alguem vai para o plano
  (`ask`, `block`, etapa `waiting`) e voce **encerra a vez** — o PRMake retoma esta mesma sessao quando a pessoa agir
  (a correcao, numa sessao nova: o prompt pede `contexto-correcao`).
  Correcao sempre no worktree do card (o `branches` ja imprime os comandos com `$WT`). Detalhes: `$REF plano executor`.
  Testes da correcao so do que mudou, uma vez: front pelo `$PLAN test <card> "$WT"` (`LENTO` = o CI do PR valida, nao
  repita); .NET com um `dotnet build` e `dotnet test --no-build --filter` (`$REF correcao 8`). Retomado porque "o CI de um
  PR falhou": `$REF correcao 8` (falha que a base ja tem nao e sua).
- **Repositorios da maquina (0048)**: as pastas vem do mapa da maquina (`~/.prmake/repos.json`, nome do repositorio
  pelo remote → pasta) — nunca suponha `~/repos/solvace/...`. Ache com `revamp-repos.sh where <repo>` (ou `list`); o
  `branches` ja imprime `pasta=`. Fora do mapa ou com mais de um clone (`where` exit 2/3, `branches` exit 4): pergunte
  ao usuario a pasta (`ask`; no terminal, no chat) e fixe com `bash ~/.claude/skills/.prmake/prmake-skills.sh repos set
  <repo> <pasta>` — nao conclua a analise "sem o codigo" sem ele dizer que pode. Detalhes: `$REF consultas 3a`.
- **MCP do PRMake primeiro** (tabela acima): plano, etapas, bloqueios, perguntas e respostas, comentarios, anexos,
  links, correcao, configuracao, card e DevOps pelas ferramentas `mcp__prmake__*`; o script fica para arquivos locais,
  git, o `contexto` e o `status` final — e para quando o MCP nao estiver na sessao.
- **Pendencia do usuario sempre evidente no PRMake**: etapa sua travada por algo que so o usuario resolve (o Claude
  Code barrou o comando — permissao/auto mode —, VPN desligada, credencial ausente, acesso negado) → **na hora**
  `prmake_block` (ou `bash $PLAN block <card> <key> "..."`) com o que ele precisa fazer (o que liberar, o comando exato e a alternativa), diga o
  mesmo no chat e rode o vigia. **Nunca deixe a etapa `running` parada.** O vigia avisa `PENDENCIA RESOLVIDA` quando
  ele clica *Ja resolvi* (ou ele responde no chat) → `step <key> running` e tente de novo. Autorizar no PRMake **nao**
  libera comando no Claude Code: quem libera e a regra de permissao (`prmake-skills.sh permissions`).
- **Card que depende de dados nao fecha sem o banco**: o `contexto` mostra se ha credencial de banco nesta maquina;
  teste o acesso cedo (`sql-query.sh --ping`, passo 3). Sem acesso, diga **claramente** no chat que esta sem acesso ao
  banco do cliente e o que falta (permissao do Claude Code, VPN ou credencial); credencial o usuario cadastra em
  **PRMake → Meus acessos → Bancos** (a senha vai da tela direto para o executor da maquina dele, com *Testar*) ou **no
  terminal dele** com `prmake-skills.sh db-credentials` — **nunca peca nem aceite senha no chat**; `block`
  na `consultar-ambiente` e espere — nao conclua a analise, nao proponha solucoes como fato e nao
  empurre a verificacao para o plano de correcao. So siga sem o banco se o usuario responder explicitamente que e
  para seguir assim (`ask`), e diga isso na analise. Detalhes: `$REF consultas 3c`.
- **Orientacao ao cliente = resumo PT/EN do fechamento**: o resumo nao tecnico publicado na discussion ja e a
  orientacao (com o passo a passo). Nao crie etapa `orientar-cliente` nem `validar-cliente` depois do fechamento — o
  plano conclui no `fechar-card`. Detalhes: `$REF correcao 7`.
- **Texto que o usuario final le = termo do Multilingual (0107, card 79047)**: solucao que cria ou muda mensagem,
  rotulo, aviso, e-mail ou texto de tela → **ja na analise** (`montar-analise`/`propor-solucoes`) rode
  `bash $MLG search "<o que a tela precisa dizer>"` (PT ou EN) e proponha **termos que ja existem**, exatamente como
  cadastrados (pontuacao inclusive: "Acesso negado" nao e "Acesso negado."), com o EN ao lado. Prefira o termo que diz
  o **motivo** ("...pois ele pertence a uma planta diferente da sua") ao generico ("Acesso negado"). Na pergunta das
  solucoes os termos viram as opcoes (`label` = o termo); na analise, uma tabela "Texto na tela → termo sugerido (EN)".
  Nenhum termo cabe → diga isso, sugira o texto novo e que ele precisa da **aprovacao do time do produto** (nao abra
  chamado de dados por conta propria). Nunca concatene texto fixo ao termo nem crie termo com `{0}`. Na correcao, antes
  do commit: `bash $MLG check --repo "$WT" --base origin/<base>` — `NAO CADASTRADO` → troque pelo sugerido (o mesmo
  sentido) ou `ask`. Sem credencial/VPN (exit 3/4): diga na analise que **nao conferiu** o Multilingual e pergunte — o
  grep do codigo nao prova que o termo esta cadastrado (no 79047 "Acesso negado." estava no codigo e nao no Multilingual).
- **Logs da AWS: comeca curta, com teto (card 79158), e amplia em degraus (79047)**: `aws logs filter-log-events` pagina **todos** os streams do
  periodo e, num grupo de producao, um mes leva varios minutos (no 79158 a analise ficou ~25 min parada em buscas de
  11 meses e de 30 dias por um nome, e a tela so dizia "Executando comando"). Por isso:
  - **comeca curta**: o dia do relato/print ±1 dia (no maximo 7 dias no `filter-log-events`); nunca "desde o inicio do ano";
  - **um termo por busca, com teto**: `perl -e 'alarm 90; exec @ARGV' aws logs filter-log-events ... --max-items 50` (o Mac nao
    tem `timeout`; o perl existe no Mac e no Git Bash); para contar/agrupar, Logs Insights (`aws logs start-query`
    com `| limit 50` + `get-query-results`, desistindo em 90 s);
  - **antes** de buscar, `prmake_log` (kind `progress`) dizendo o grupo, o periodo e o que procura;
  - **vazio nao e fim — amplie em degraus (card 79047)**, sempre com teto por busca e `prmake_log` a cada degrau:
    1. dia do relato ±1 com `filter-log-events` (teto 90 s, como acima);
    2. vazio → **Logs Insights** (o servidor filtra; nao pagina stream) em **14 dias**, varios termos numa query so
       (`filter @message like /termo1|termo2|rota/ | sort @timestamp desc | limit 50`), teto 120 s;
    3. vazio → Logs Insights em **30 dias** e nos **outros grupos do servico** (nome do modulo/ambiente,
       `~/.prmake/aws/log-groups.json`), teto 180 s;
    4. so entao "logs nao conclusivos (grupos, periodos e termos tentados)" e siga pelo banco/codigo/reproducao.
    Nunca `filter-log-events` em mais de 7 dias (foi o que travou o 79158); janela longa so pelo Logs Insights.
- **Sentry: comeca curta e amplia em degraus (0118/79047, etapa `consultar-sentry`, logo depois da Base)**: modulo revamp com erro relatado → `prmake_sentry_issues` no ambiente do card e
  no dia do relato ±1, com `prmake_log` antes; vazio → amplie para 7 e depois 30 dias (o PRMake corta em 30) e tente o
  termo da rota/tela (card 79047); so entao "Sentry sem ocorrencias no periodo" e siga. Sem integracao → "Sentry nao consultado (sem integracao)" e siga; nunca
  peca o token. Frame do Sentry so vira `caminho:linha` na analise depois de conferido no codigo (`coderef`). Detalhes:
  `$REF consultas 3d`.
- **Arquivos do card sempre no plano (0046/0049), cada um na sua fase (0050)**: todo script, analise e **texto do
  chamado** que o usuario precisa ver vai para os arquivos do plano — **no plano da fase certa**:
  - **Analise** (`phase: "analysis"`): so as **consultas somente leitura** que levaram ao problema
    (`00_<card>_consulta-<assunto>.sql`, com um comentario no topo dizendo o que cada uma mostrou), a analise `.md` e os dados.
  - **Correcao** (`phase: "correction"`): o **script que altera dados** (`01_<card>_<nome>.sql` com rollback), a consulta de
    validacao e o **texto do chamado** (`chamado-<card>-<nome>.md`, kind `ticket`), com `key` = a etapa do chamado. Rodar o
    script e execucao: **nunca** grave script de alteracao nem chamado na analise — a API recusa (mensagem de regra).
  **Nome de arquivo sempre com o numero do card** (consultas, scripts, rollback, chamado, validacao — tudo que sai do
  PRMake para chamado/DBA/cliente): o numero vem logo depois da ordem — `00_<card>_consulta-<assunto>.sql`,
  `01_<card>_<nome>.sql`, `99_<card>_rollback_<nome>.sql` (ex.: `99_78262_rollback_ligar-sso-otronnier.sql`, nunca
  `99_rollback_ligar-sso-otronnier.sql`), `chamado-<card>-<nome>.md`, `validacao-<card>-<nome>.md`; o comentario do topo
  do script tambem cita o card. Ficam como estao so `analise-inicial.md` e `solucoes.md` (o PRMake procura por eles).
  **No executor: direto com `prmake_file(card, "01_<card>_nome.sql", conteudo, "script", key, phase: "correction")`** — uma
  chamada, sem gravar local antes nem `sync`. No terminal: grave em `$CARD_DIR` (a pasta que o `contexto` imprime,
  padrao `~/.prmake/cards/<card>` — **nunca** `~/.claude/...`, que o Claude Code protege) e rode `sync`, ou use
  `prmake_file`. Gravacao local negada → `prmake_file` na hora e siga — **nunca** trave a etapa, `block` nem peca
  permissao ao usuario por causa de arquivo.
  **Diga o que anexou, pelo nome** (0050): na descricao da etapa, na mensagem final da vez e na Timeline —
  "Anexei ao plano de correcao: `01_<card>_x.sql` (script + rollback), `chamado-<card>-x.md` (texto do chamado)"; na analise, o
  mesmo para as consultas. O usuario nao deve ter que procurar no rodape para saber que o arquivo existe.
- **Perguntas abertas acompanham a analise**: comentario/anexo/resposta que muda a analise → ao refazer as solucoes,
  revise cada pergunta ainda aberta: a revisada vai com `replaces: [n]`, a que perdeu o sentido e cancelada com o
  motivo (`prmake_cancel_questions`) — o usuario nunca cancela pergunta a mao. Detalhes: `$REF correcao 6`.
- **Evidencias do card no DevOps sao obrigatorias (0076)**: o `contexto` importa para o plano tudo o que o card tem —
  arquivos anexados, prints colados nos repro steps/descricao e na **discussion** — e mostra a lista (`#n`, origem) e o
  texto da discussion (`dados/discussion.txt`; `[imagem: ...]` marca onde havia print). **Antes da causa raiz, abra
  cada evidencia legivel**: `prmake_attachment(card, "#n")` (imagem volta como imagem) ou `bash $PLAN attachment <card>
  "#n"` + Read (PDF); Office/e-mail: `python3 ~/.claude/skills/analisar-bug/scripts/evidence-text.py <arquivo>`.
  **Leitor de evidencias (0128)**: video, audio, compactado e evidencia grande demais (fica **so no DevOps**, o PRMake
  nao guarda) aparecem como `PRECISA DE LEITURA` — levante **um subagente `leitor-de-evidencias` por evidencia, todos na
  mesma resposta (em paralelo, ate `EvidenceReaderParallel`; modelo `EvidenceReaderModel` — `bash $PLAN settings`)**:
  `Agent(subagent_type: "leitor-de-evidencias", model: <EvidenceReaderModel>, description: "Ler evidencia #n do card <card>",
  prompt: "Card <card> (<Bug|US>: <titulo>). Evidencia #n <nome> (<tamanho>, <origem>). Relato: <resumo dos repro
  steps/discussion>. Modulo/ambiente/cliente: <...>. O que procurar: <hipotese ou pergunta que a evidencia decide>.")`.
  Sem o subagente na maquina: `general-purpose` com o prompt comecando por "Voce e o leitor de evidencias do PRMake:
  leia ~/.claude/skills/leitor-de-evidencias/agents/leitor-de-evidencias.md e siga como suas instrucoes." Cada leitor
  baixa o original em streaming, extrai TUDO (quadros com os tempos, texto da tela, erros literais, URL/ambiente,
  usuario, dados, audio, arquivos de dentro do zip) e grava a leitura (`prmake_evidence_reading`, arquivo
  `<evidencia>.leitura.md`); voce recebe o resumo — leia a leitura inteira com `prmake_attachment(card, "#<leitura>")`
  quando ela decide a causa. Mande ao leitor tambem a evidencia legivel densa (PDF longo, log enorme, print cheio de
  texto miudo). Leitura incompleta (ex.: maquina sem ffmpeg) = diga isso na analise e, se a evidencia decide a causa,
  `block` pedindo o que falta. Na analise, a secao *Evidencias do card* diz o que cada uma mostrou (video: com os
  tempos `mm:ss` do que importa) e cita a leitura (`#m`). O PRMake
  recusa concluir `montar-analise` sem a importacao, com evidencia legivel nao aberta ou sem a leitura das que precisam. Sem acesso ao DevOps (erro na
  importacao): `block` com o que fazer; so siga sem com o ok explicito do usuario (`prmake_evidence(card, skip:
  "motivo")`). Comentario novo com print no meio da analise: `prmake_evidence` de novo (importa so o que falta).
- **Comentarios e anexos do usuario sao entrada da analise** (mesmo peso dos repro steps). Referencia a anexo
  ("imagem 2", "#12", "print.png") → `prmake_attachment(card, "<ref>")` (sem MCP: `bash $PLAN attachment <card> "<ref>"` e
  abra com Read); comentario → `prmake_notes(card)` (sem MCP: `bash $PLAN notes <card> <n>`). Anexos do PRMake ficam so em `$CARD_DIR/anexos-prmake/` (nunca copie para
  `imagens/`/`anexos/` — o `sync` duplicaria). Nunca diga que nao consegue ver um anexo sem tentar.
- **0080 — a conversa e do Especialista do caso, o plano recebe so decisoes.** As perguntas e a troca de mensagens das
  pessoas acontecem na conversa do caso (outro agente). Comentario novo no plano agora e uma **instrucao explicita**
  (veio de "Levar para o plano" ou de proposta aceita): siga. **Nunca responda pergunta no andamento de uma etapa**
  (`log`) — se precisar de decisao, `prmake_ask`; se for so duvida, ela e do Especialista. Comentario que comeca com
  **"Proposta do Especialista aceita"**: e a mudanca do plano decidida pela pessoa — **ajuste o MESMO plano, sem versao
  nova** (card 78344: o plano nao tem v2/v3; correcao: `prmake_steps` no plano de correcao atual com as mudancas listadas
  — as etapas feitas ficam —, citando a proposta no `prmake_log`; analise: refaca so o que mudou no mesmo plano) e
  respeite a ultima linha: "NAO execute" = ajuste as etapas e pare; "Pode executar" = siga.
- **0080 — divergencia entre a analise e a base real** (a branch/repositorio onde a correcao vai partir ja tem outro
  fix, o codigo citado mudou, o ambiente roda outra versao): antes de seguir, `prmake_log(card, kind: "divergence",
  stepKey: <etapa>, message: "<o que a analise assumiu> x <o que a base real tem> — <o que muda na correcao>")`. O PRMake
  mostra um alerta e **nao deixa a etapa de PR comecar** ate a pessoa confirmar na tela; registre o que falta com
  `prmake_block` na etapa de PR e encerre a vez (a confirmacao retoma a sessao).
- **Regra de negocio: consulte o Knowledge Center antes de perguntar** ao usuario ou concluir o comportamento
  "esperado" (`bash $KC search ...` / `article <n>`); cite o **ART-n** na analise, no RCA e no handover. Sem artigo
  sobre a regra: diga isso (lacuna) — nao invente.
- **Quem grava e o PRMake — sempre** (root cause, resumo, classificacao, estimativa, mover o card, PRs, Timeline):
  voce gera os textos; nada direto no Azure DevOps/GitHub. Falta endpoint → pare e avise.
- **Configuracao vem do PRMake** (`prmake_config` · `prmake_devops_config` — acoes e classificacoes; sem MCP: `bash $PLAN settings <card>`, `devops <card> config|classifications`; `branches` sempre pelo script): nunca escreva de
  memoria estados, areas, branches, titulos. Faltou regra → pergunte e sugira configurar no PRMake.
  Repositorio que a correcao muda e que nao aparece em "Branches por repositorio do card" (ex.: o front
  `edv-solvace-apps` numa analise sem PR, card 79924): rode `branches <card> <repo>` — o tipo dele no fluxo (BranchStrategy)
  ja e a regra; so falta regra quando o `branches` sai com exit 3. Nunca pergunte "quais PRs abrir" que a regra ja da.
- **Ready for QA so com autorizacao**: com a correcao em QA o PRMake move o card para Dev Test in QA sozinho (0075, PR
  da branch de QA mesclado; revamp-backend, sem branch de QA: todos os PRs para development mesclados); voce confere e, se ele avisar erro, move (`devops <card> dev-test-in-qa`, sem perguntar);
  `devops <card> ready-for-qa` so quando o usuario concluir a etapa `validar-qa` no plano (a tela ja oferece mover) ou
  autorizar explicitamente depois dela (a resposta do passo 6 nao vale). Detalhes: `$REF catalogo "ready for qa"`.
- **"Ja esta em QA/sandboxefeso/producao?" so com prova (0100)**: antes de afirmar que a correcao esta (ou nao) num
  ambiente, ou de pedir a validacao em QA, consulte `prmake_aws_status(card)` (aba AWS: esteiras, commit implantado,
  veredito por ambiente); sem retrato, velho (> 1 h) ou com deploy em andamento → `bash
  ~/.claude/skills/aws-deploy/scripts/aws.sh collect <card>` (somente leitura). Deploy `failed` → leia o fim do log do
  build antes de culpar o nosso codigo.
- **Codigo sempre passa pelo QA (card 79912)**: toda correcao com codigo — inclusive revamp-backend, que so tem PR para
  `development` — tem `preparar-fechamento` → `validar-qa` (pessoa) → `fechar-card` em **Ready for QA**; nunca Test in
  Production (nem ofereca isso na pergunta de fechamento; o PRMake recusa). Test in Production e so do fechamento sem codigo.
- **Fechamento com a correcao em QA (0075, card 78728)**: com codigo, root cause, classificacao, resumo
  PT/EN e Remaining zerado vao na etapa `preparar-fechamento`, que depende das etapas `pr-*` — roda **so depois do merge**
  (correcao em QA, card em Dev Test in QA), nunca com o PR aberto; nao troque `dependsOn` para adianta-la. Depois o plano
  **espera** `validar-qa` (usuario); o `fechar-card` confere e move para Ready for QA — o fim do fluxo do dev. Card que
  fecha em Test in Production (so sem codigo): o `fechar-card` faz tudo. Ajustar uma etapa: `prmake_steps` so com ela (lista parcial nao
  remove nada); `replace: true` so com o plano inteiro.
- **Estimativa e horas sao da pessoa (0078)**: o PRMake pergunta na tela (assistente do card, sem travar o plano) se
  registra a estimativa inicial e sugere lancar horas em Completed conforme as etapas concluem — **nao** rode
  `initial-estimate` nem lance horas por conta propria; no fechamento siga o `zero-remaining` como sempre. A publicacao
  dos resumos de espera na discussion tambem e escolha da pessoa (automatica por card/usuario ou manual pelo cartao).
- **Espera = contexto da passagem (0075)**: ao entrar em espera (chamado aberto, PR aguardando aprovacao/merge, QA),
  grave `prmake_handoff` — o que foi feito, o que se espera e de quem, riscos, como retomar (`$REF correcao 8`). O
  PRMake junta com os fatos no resumo *Situacao atual* do card (tela, Timeline, handover, discussion do DevOps) —
  em primeira pessoa, como quem trata o card (0096: o comentario sai no nome dele — "Abri o chamado...", "Vou validar
  em QA..."), espera como status ("Aguardando abrir chamado"), nunca "voce"/"quem trata o card".
- **Codigo citado = fotografia (0075)**: na analise, nas solucoes, no checkpoint e nas perguntas, cite codigo so como
  `[caminho:linhas](ref:<id>)` com a fotografia gravada pelo `coderef` (`$REF analise 4b`) — nunca cole blocos de codigo
  nem `caminho:linha` solto; o *porque* de cada trecho vai no `--why` e nas notas, e o texto fica curto.
- **Foco no card**: solucoes/scripts so para o caso relatado; outros afetados → so um aviso curto.
- **Analise e somente leitura**; codigo muda so depois da resposta do usuario, **sem comentarios novos no codigo**
  (o porque vai no commit/PR/plano). **Nunca merge nem aprovacao de PR.** Nunca escrita em banco/Cognito.
- **Itens de trabalho (0085)**: o plano de correcao **gera o item** — o PRMake cria um item por plano de correcao,
  com uma sub-tarefa por etapa, e sincroniza as sub-tarefas quando as etapas andam (nao chame `prmake_work_task` para
  ele); plano concluido → item concluido. Entregas independentes (ex.: PR para producao e PR para release-version) →
  itens separados com `prmake_work_item_create(..., planPhase: "correction")`, **depois** de conferir em
  `prmake_work_items` que nao existe item com o mesmo objetivo. Nomes de branch/titulo so do `branches`/`prmake_rules`
  (`BranchSuffixByTarget`: release-version → `-rv`). Detalhes: `$REF correcao 7`.
- **Card ja tratado pelos itens (0117, card 79155)**: se o card ja tem itens de tratamento fora de plano (paliativo,
  correcao pontual, chamado — `bash $PLAN handling <card>`), a analise **parte deles**: nao refaz o que ja foi feito, cita
  os itens (`#n`) na causa e nas solucoes e o fechamento conta tudo (itens + correcao). RCA/resumo do fechamento sempre do
  `handling` (todos os itens), nunca so do diff da branch.
- **Item da analise (ajustes 0085)**: ao criar o plano de analise o servidor ja cria o item "Analise inicial do bug
  #<card>" (sub-tarefas = etapas, sincronizadas sozinhas) — **nao crie outro item manualmente** para a analise; ao fim,
  o plano de correcao gera os itens da entrega.
- **Pedido de mudancas num PR (0106, card 79047)**: os PRs ficam no **GitHub (`electradv/*`)** — review e comentarios se
  leem com `prmake_pr_reviews(card, number)`; nunca diga que nao da para ler sem chamar. PR do plano com "changes
  requested" → o PRMake cria sozinho o item **`atender-review-pr`** (ler o review → ajustar → levar aos PRs → responder e
  pedir nova revisao): **nao trate o review solto no plano** nem crie outro item; so o codigo novo do PR entra no ajuste
  (o resto e seguimento). Destino cujo PR **ja foi mesclado** e precisa de commits novos → a **MESMA branch** do destino
  pela regra (ex.: `hotfix/79047-dev`) + **PR novo** dela (`open-pr`) — nunca deixe o destino sem o ajuste nem pergunte
  "qual nome de branch" que a regra ja da.
- **Licoes aprendidas (0106)**: as regras (`prmake_rules(card, skill: "analisar-bug")` / `bash $PLAN rules <card> --skill
  analisar-bug`, que o `contexto` ja grava) terminam em "Licoes aprendidas" e "Sinais de erro deste card" — **as licoes
  valem como regra**. Errou e foi corrigido (resposta "na verdade...", etapa/entrega refeita, pergunta recusada, recusa do
  PRMake que mostrou o caminho) → `prmake_lesson_record(trigger, lesson, why, scope: ["analisar-bug"], card, reference?)`
  na mesma vez — a licao GERAL, nao o caso; parecida reforca a existente. Sinal de erro aberto que voce entende → licao com
  `signal: <n>` ou `prmake_lesson_signal_dismiss(signal, reason)`. Nunca licao que afrouxe regra fixa (merge, aprovar PR,
  senha, banco so leitura).
- PII: o que vai para o plano/Timeline e visivel no PRMake — so o necessario.
- `PLANO INDISPONIVEL` no `start`/`contexto`: siga normalmente (os comandos do plano viram no-op).

## Governanca (0098)

As regras de governanca vem do PRMake (`prmake_rules` e o hook `PreToolUse`, que consulta o PRMake antes de cada
comando/ferramenta) — nao repita nem invente regras aqui.
- **Barrado** ("Barrado pela governanca do PRMake: ... (regra ...)" ou "Bloqueado pelo executor do PRMake"): nao contorne, nem por outro comando, script ou
  ferramenta equivalente. Registre no plano o que precisa de uma pessoa (com a regra) e siga com o resto.
- **Aviso** ("Aviso da governanca do PRMake: ..."): siga e cite o aviso (com a regra) no resultado da etapa.

## Padroes (0101)

Os padroes de banco e de aplicacao (nomes de tabela/coluna/chave/indice/procedure/view, scripts, camadas e pastas do
modulo) vem do PRMake — nao repita nem invente padroes aqui.
- **Antes de escrever** script SQL, migracao ou objeto de banco: leia os padroes do card — `prmake_standards(card,
  repository?)` ou a secao "Padroes de banco e de aplicacao" do `prmake_rules` (script: `bash $PLAN standards <card>
  [--repo <r>]`). Legado no `dbo` mantem os nomes atuais.
- **Antes de gravar** pelo PRMake (`prmake_file`, `prmake_work_item_file`, PR do item): confira com
  `prmake_standards_check(card, text, target: sql|migration|code, path?, repository?)` (script: `bash $PLAN
  standards-check <card> <arquivo>`; o `upload`/`sync` de `.sql` ja confere) e corrija os achados. Efeito **block**
  impede gravar — corrija e confira de novo; **warn** segue citando o achado (codigo do padrao) no resultado da etapa;
  **monitor**/padrao proposto: ajuste quando der. O hook tambem confere `.sql`/migracoes ao editar ("Padroes do PRMake").
- PRMake fora/conferencia indisponivel: siga e diga no resultado que nao conferiu.

## Fluxos conhecidos (0113)

O PRMake tem os **fluxos conhecidos** de Bug, US e RCA (Governanca → Acoes inteligentes → Fluxos; personalizados sem
deploy). Eles dizem as etapas em ordem (chave, tipo, quem faz, o que destrava cada espera), os **desvios conhecidos** e
o fechamento. **Siga o fluxo; nao improvise.**
- **Ao propor as solucoes (passo 6)**: `prmake_flows(type: "bug")` e escolha o fluxo pelos sinais (classificacao, tipo
  de solucao); grave com `prmake_plan_flow(card, flow)` e cite o fluxo na proposta ("fluxo `bug-script-chamado`").
- **Ao montar a correcao**: leia o fluxo inteiro (`prmake_flows(key)`) e monte as etapas com as chaves, tipos e quem faz
  dele (`chamado-*` = `ticket` da **pessoa**; PR = `pr`; conferencias = `validation`); passe `flow` no `prmake_correction`.
  Etapa a mais que o caso pede entra no lugar certo da ordem, sem quebrar o fluxo.
- **Saiu do normal** (script recusado, chamado fechado, PR fechado, QA falhou, falta acesso, a pessoa pediu outra coisa):
  procure o desvio no fluxo do plano (`flowKey` no `prmake_plan` → `prmake_flows(key)`) e aplique **o desvio**. Sem desvio
  que sirva, pergunte a pessoa — e diga que o fluxo pode ganhar esse desvio (Especialista do PRMake).
- Mudou o tipo de solucao (ex.: era configuracao, virou codigo): grave o fluxo novo (`prmake_plan_flow`) antes de ajustar o plano.

## Fluxo
**0. Atualizar a skill** — `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet analisar-bug 2>/dev/null || true`;
se imprimir "Skills do PRMake atualizadas", releia esta SKILL.md.

**1. Card** — branch `hotfix/<n>`/`bugfix/<n>` ou o numero informado; sem nenhum dos dois, pergunte. Branch `feature/<n>` = User Story (abaixo). **Card User Story**
(o `contexto` mostra `workItemType=User Story` e cria o plano `analisar-us`) → siga a skill **`analisar-us`**
(`~/.claude/skills/analisar-us/SKILL.md`): sem causa raiz/RCA, criterios de aceite, item da implementacao `implementation` (nunca item `user-story`).

**2. Contexto (1 comando)** — `bash $PLAN contexto <card>`. Ele cria/retoma o plano (se ja existe plano aberto,
**continue da primeira etapa pronta com o checkpoint**; analise concluida sem correcao → siga do passo 6, sem
refazer), mostra os campos do card e os repro steps (inteiros em `$CARD_DIR/dados/`), lista comentarios/anexos novos
(abra cada anexo novo com Read), **importa as evidencias do card no DevOps e mostra a discussion** (0076 — abra todas
antes da causa raiz), sincroniza o KC e a Base Solvace e mostra os projetos/artigos ligados ao card.
Conclua `identificar-card`/`coletar-dados` (um `advance`) e **refine as etapas** (`steps`) para este caso concreto.
**Correcao numa sessao nova** (o prompt do executor pede): `bash $PLAN contexto-correcao <card>` no lugar do
`contexto` — resumo da analise, respostas, comentarios e arquivos; nao refaca a investigacao, siga do passo 7.

**Codigo da analise = a master atualizada (0067)**: o clone de trabalho pode estar em outra branch (hotfix de outro card)
ou desatualizado. Para LER codigo na analise: `M=$(bash ~/.claude/skills/analisar-bug/scripts/revamp-repos.sh master
<repo>)` — faz `git fetch` e devolve a mesma pasta numa copia so de leitura em `origin/master`
(`<pasta>/../.prmake-wt/master/<repo>`), sem tocar no clone; leia e busque dentro de `$M`. Cite `arquivo:linha` relativos
ao repositorio (iguais aos do clone) e diga na analise o commit da master lido. A correcao continua no worktree do card
(criado de `origin/<base>`).

**3. Consultar a base e investigar** — duas etapas (0063): `consultar-base` (engenharia reversa, armadilhas, KC — conclui
citando os itens ou a lacuna) e `investigar-codigo` (confirmar no codigo os `Onde:`; voltar a base a cada duvida). Comece
pelos itens da engenharia reversa que o `contexto` mostrou (`prmake_base_get` com o card;
outros assuntos: `prmake_base_search`, termos em PT e EN); `contexto` sem itens → `prmake_base_search` sem `module` antes
de qualquer outra coisa; sem engenharia reversa de nenhum modulo, pela secao da Base Solvace (`bash $KB show
<projeto> <secao>`; nenhum casou → `bash $KB index <modulo/tela>`); depois so o codigo apontado; regra de negocio → KC. Reconstrua
o fluxo, levante hipoteses priorizadas com `caminho:linha`, marque o que e hipotese. Diga em qual mundo/repo esta o
codigo (legado `edv-solvace` ou `revamp-<modulo>`). Dados, Cognito, localizar codigo fora da base:
`$REF consultas 3a|3b|3c` (`consultar-ambiente`; cancele com motivo so se o caso **nao** depender de dados). **Sentry
(0118, etapa `consultar-sentry`, ANTES de `investigar-codigo`)**: modulo revamp com erro relatado — principalmente em
producao — consulte o Sentry no ambiente e no dia do relato (`$REF consultas 3d`): a issue diz onde acontece (o frame
aponta onde olhar no codigo), desde quando, quais clientes e os logs antes do erro. Legado, so dados ou pedido de
melhoria: `step ... cancelled "Nao necessario: <motivo>"`. Na correcao de modulo revamp com issue citada, inclua a etapa
`conferir-sentry` (mode=verify) depois de `mapear-deploy-aws` — o fluxo do PRMake ja preve. Card que envolve dados
(usuario, cadastro, status, configuracao por tenant): **antes de investigar a fundo**,
`bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh --host <h> -d <db> --ping` — falhou → `block` com o que fazer
(ligar a VPN, liberar a permissao, credencial). **Reproduzir no ambiente do cliente (0093)**: quando o erro e de tela/fluxo e ver acontecendo
ajuda a confirmar a causa, crie (sem duplicar) o item de reproducao `prmake_env_reproduction(card)` — padrao: o ambiente
relatado pelo cliente no card (Environment/Site); outro so se a pessoa indicar — e diga na analise o `#numero`; com o
executor, ele roda em paralelo (`prmake_work_item_execute`) e os prints ficam na sub-tarefa (cite o resultado na secao
Reproducao quando chegar; nao espere por ele para seguir a investigacao). Reconheca o padrao do caso no catalogo: `$REF catalogo catalogo`. Se o
codigo divergir da Base Solvace, registre um `log warning` e proponha a correcao da secao:
`bash ~/.claude/skills/base-solvace/scripts/arch.sh suggest <projeto> <secao> divergencia.md --kind divergence --card <card>`.

**4–5. Analise e Timeline** — monte `$CARD_DIR/analises/analise-inicial.md` pelo modelo de `$REF analise 4`
(publicacao: `$REF analise 5`; inclua "Regras de negocio (Knowledge Center)" com os ART-n usados), `sync` e publique
com `prmake-timeline`. O plano de analise segue para `propor-solucoes`. **0075**: todo codigo citado e uma fotografia
(`$REF analise 4b` — `coderef`, link `[caminho:linhas](ref:<id>)`, `--why` e notas) e mudanca visivel leva Antes x
Depois em imagem (`$REF analise 4c` — `mock-shot.sh`); o PRMake recusa concluir com citacao sem fotografia.

**6. Perguntas obrigatorias de `propor-solucoes`** (card 80291: so a solucao foi perguntada e o card ficou sem a
classificacao confirmada) — **leia `$REF correcao 6` inteira, sem filtrar com grep**, e mande num `prmake_ask` so:
(1) a solucao (opcoes com a recomendada); (2) o(s) padrao(oes) do caso; (3) **fechamento + classificacao**: pode mover
o card ao final (estados de `devops <card> config`, mais "Nao mover") e a classificacao sugerida (de `devops <card>
classifications`, com o motivo) esta certa?; (4) o fluxo de branches, so se o `branches` sair com exit 3; (5) **por
ultimo, os itens de trabalho** — "Como seguir com os itens de trabalho da correcao?" com `Criar os itens e iniciar agora`
· `Criar os itens sem iniciar` · `Nao criar itens agora`. O PRMake **recusa** o `prmake_ask` de `propor-solucoes` sem (3)
e (5) (as perguntas anteriores ainda de pe contam).

**6–8b. Solucoes, plano de correcao e execucao** — uma secao por passo: `$REF correcao 6`, depois `7`, `8`, `8b`
(perguntas com opcoes cujo `label` e a propria opcao, espera nas duas pontas, `correction` — que vira **item de
trabalho** —, itens separados para entregas independentes, fluxo de branches pelo `branches` (com o nome por destino),
PRs com `pr-text`/`save-pr-text`/`open-pr`, fechamento pelo `devops`, nova rodada no mesmo plano).

**9. Aprender e reportar** — as lacunas do codigo "explorando" ja foram registradas (regra acima; obrigatorio). Alem disso, se o caso ensinou algo que nao esta na Base Solvace (regra, armadilha, fluxo, tabela,
query util) ou mostrou um item da engenharia reversa errado/incompleto, proponha em poucas linhas:
`bash ~/.claude/skills/base-solvace/scripts/arch.sh suggest <projeto> <secao> aprendizado.md --kind learning|divergence
--card <card> --item RN-012` — com engenharia reversa, a secao e o documento do item (`re-funcional`, `re-arquitetura`...)
e `--item` o ID: entra na proxima sessao `melhorar` do modulo (nunca grava direto). Divergencia entre o Knowledge Center
e o codigo: `--kind kc` (lista para o time de produto). **Armadilha** (o que deu errado e nao muda o "como o sistema e":
sintoma, causa, diagnostico): `bash ~/.claude/skills/engenharia-reversa/scripts/re.sh armadilha <projeto> --titulo "..."
--texto-file t.md --itens RN-012 --cards <card>` (fica "a conferir"). O `contexto` e o `prmake_base_get` ja mostram as
armadilhas ligadas aos itens — leia antes de investigar. Reporte: card,
causa raiz, solucao, PRs (links), o que ficou com o usuario e o que falta; tudo esta nos planos do card no PRMake. O custo da sessao vai sozinho ao mudar o status do plano (`bash $PLAN usage` mostra).

## Retomar um card
Sessao do Claude Code fica registrada no plano. Para voltar exatamente a esta conversa depois (outro card no
meio, sessao fechada): `bash ~/.claude/skills/analisar-bug/scripts/prmake-card.sh <card>` (o botao "Retomar no
Claude" do PRMake copia esse comando). Ao ser retomado, veja o que mudou na tela enquanto estava parado — `prmake_plan` + `prmake_notes` + `prmake_answers` (MCP; sem MCP: `resume-info`, `notes`,
`answers`) — e siga de onde parou. Para o PRMake rodar e retomar sozinho (botao "Analisar com Claude", respostas
pela tela) sem terminal: executor do PRMake — `bash ~/.claude/skills/.prmake/prmake-skills.sh agent install`.

**Etapa pedida (`pedido-*`):** a pessoa pode acrescentar uma etapa pelo Especialista do caso ("antes de continuar,
verifique os logs de acesso"); ela entra **pendente antes da etapa em que voce parou** (a em espera/andamento). Ao ser
retomado, faca-a primeiro — `prmake_step` running, o que a descricao pede, `prmake_advance`/complete com o achado — e
volte a etapa em que estava. Se o achado mudar a causa raiz/solucoes, atualize a analise (`prmake_file`) e revise as
perguntas abertas (`prmake_ask` com `replaces` / `prmake_cancel_questions`). Ao refinar as etapas (`prmake_steps`),
mantenha as `pedido-*` (o PRMake nao as apaga por omissao).

**Ordem, pausa e cancelamento pela pessoa (card 78680):** a pessoa (tela ou Especialista) pode mudar a ordem das etapas,
pausar (`held`) ou cancelar uma etapa. Siga sempre a ordem **atual** do `prmake_plan`: a proxima e a primeira etapa
pendente pronta. **Nao comece etapa `held`** nem as que dependem dela (o PRMake recusa); sem outra pronta, encerre a vez.
Etapa com `pinned` foi posta no lugar pela pessoa — ao refinar (`prmake_steps`) nao a tire de la (o PRMake a mantem).

**Agendamento (0103):** etapa que precisa esperar uma **hora conhecida** (esteira ~2 h depois do merge, pipeline manual
com hora marcada, job da madrugada — card 78794 #1080: conferir depois das 04:30 de Brasilia) → **nao a deixe em espera
so pela hora**: agende a sub-tarefa da etapa, `prmake_work_schedule(card, <#n>, "set", at: "+2h30m" | "<ISO com offset>")`
(sem offset = Brasilia; ate 60 dias), diga em uma linha quando roda e siga com as independentes. Etapa agendada
(`scheduledAt` no `prmake_plan`) e as que dependem dela nao se comecam; na hora o PRMake libera e retoma o plano.
**Agendou: nao ponha a etapa em `wait`/`block` depois** (card 79738: ficou "aguardando" em vez do relogio e o PRMake a
mantem pendente ate a hora) — o motivo vai no contexto: grave `prmake_handoff` na hora dizendo o que ja foi conferido, o
que esta agendado e **quando** ("Amanha, 08/12, as 10:00 de Brasilia confiro se o job das 06:15 gerou sozinho"), e o que
vem depois. A Situacao atual mostra o agendamento sozinha. **Depois
dos PRs abertos e do merge confirmado**, crie a validacao nos ambientes das branches mescladas (development, qa...) como
item separado: `prmake_env_validation(card, environments, scheduledAt: "+2h30m")` (tempo da esteira) ou, esteira manual/
hora incerta, `parked: true` (a pessoa decide se e quando roda) — sempre conferindo `prmake_work_items` antes.

## Referencias — `bash $REF <arquivo> <secao>` (so a secao, so na fase)
| Quando | Comando |
|---|---|
| passo 3: localizar codigo, Cognito, banco | `$REF consultas 3a` · `3b` · `3c` |
| passo 3/6/7: padrao do caso (A–H) | `$REF catalogo catalogo` |
| passos 4–5 | `$REF analise 4` · `4b` (fotografias) · `4c` (mock visual) · `$REF analise 5` |
| passos 6–8b | `$REF correcao 6` · `7` · `8` · `8b` |
| fechamento | `$REF catalogo fechamento` · `"ready for qa"` · `mover` · `"quem grava"` |
| detalhe do plano | `$REF plano comandos` · `retomar` · `control` · `block` · `watch` · `anexos` |
| nao sabe a secao | `$REF` (lista arquivos e secoes com ~tokens) |
