---
name: analisar-us
description: Faz a analise de uma User Story (US) a partir do card no PRMake/Azure DevOps e do codigo — entende a US (descricao + criterios de aceite), consulta a Base Solvace (engenharia reversa + Knowledge Center) antes do codigo, mapeia onde a US entra, propoe a solucao perguntando ao usuario (responde no PRMake ou no Claude) e no fim gera os itens de trabalho (implementacao = tipo `implementation`; entregas com tipos proprios — nunca item `user-story`) com as sub-tarefas (plano de implementacao → item automatico; entregas separadas → itens proprios). Mesmo ciclo da analisar-bug (plano de execucao em tempo real, executor, retomada), sem causa raiz na analise; US de RCA ([RCA] no titulo) fecha depois da validacao em QA pela ferramenta fechamento-rca-us. So abre PRs, nunca faz merge. Use quando o card for User Story ou o usuario pedir "analisar US", "analisar a historia", "analise da user story", "levantar a solucao da US".
model: opus
---

# analisar-us

Leva uma **User Story** da analise aos itens de trabalho, em duas fases, cada uma com o seu plano no PRMake (Kind
`analisar-us` — o `prmake-plan.sh` escolhe sozinho quando o card e User Story):
1. **Analise** — descricao + criterios de aceite + discussion/anexos, Base Solvace, codigo, **solucao proposta como
   perguntas ao usuario**. Sem causa raiz, sem RCA, sem classificacao de bug.
2. **Implementacao** — com as respostas, o **plano de implementacao** (fase `correction`) que o PRMake transforma em
   **item de trabalho `implementation`** com uma sub-tarefa por etapa; entregas independentes viram itens proprios.
   A US e a historia do DevOps: **nunca crie item como `user-story`** (nem `bug`) — itens tem tipos proprios
   (`WorkItemTypes`: `implementation`, `pull-request`, `review`, `adjustment`, `closing`, `data`, `ticket`, `text`, `task`).

O servidor ja cria o item **"Analise inicial da US #<card>"** ao nascer o plano de analise (sub-tarefas = etapas,
sincronizadas sozinhas) — nao crie outro item manualmente para a analise; ao fim, o plano de implementacao gera os
itens da entrega.

Instalada e atualizada pelo PRMake (fonte: `skills/analisar-us`). Usa os scripts e as referencias da `analisar-bug`
(instalada junto) — mesmo plano, mesmos comandos. Token: env `PRMAKE_TOKEN` ou `~/.claude/prmake-token.txt`.

```bash
PLAN=~/.claude/skills/analisar-bug/scripts/prmake-plan.sh    # o mesmo da analisar-bug (contexto detecta a US)
REF=~/.claude/skills/analisar-bug/scripts/ref.sh              # referencias da analisar-bug por SECAO
KB=~/.claude/skills/base-solvace/scripts/kb.sh
KC=~/.claude/skills/base-solvace/scripts/kc.sh
MLG=~/.claude/skills/base-solvace/scripts/mlg.sh   # Multilingual (0107): search "<texto>" | exists "<termo>" | check --repo <wt>
```

## Vale tudo o que vale na analisar-bug
Economia de tokens (contexto num comando, referencias so por secao, saidas curtas), **MCP primeiro** (mesma tabela:
`$REF plano comandos` se precisar), modo executor (`PRMAKE_EXECUTOR=1`: nada de chat/`watch`; o que depende de alguem
vai para o plano e voce encerra a vez), **Base Solvace antes do codigo** (engenharia reversa do `contexto` →
`prmake_base_search`/`prmake_base_get` com o card, termos em PT e EN → codigo so para confirmar o `Onde:`; 0097: a linha
**"Pelo historico (cards parecidos …)"** desempata o modulo quando o campo Module e generico ou diverge — comece por ela; item
**"(codigo mudou desde a geracao — confirme no codigo)"** = abra o `Onde:` dele na master e confirme antes de citar), **lacunas
obrigatorias** (codigo lido sem item que o cite → `arch.sh suggest ... --kind gap --card`), evidencias do card abertas
antes de concluir a analise, arquivos de cada fase no plano certo, **codigo citado = fotografia** (`coderef`,
`[caminho:linhas](ref:<id>)`), Knowledge Center antes de perguntar regra de negocio (cite ART-n), repositorios pelo mapa
da maquina, codigo da analise na copia da master (`revamp-repos.sh master <repo>`), **toda gravacao pelo PRMake**,
**nunca merge**, configuracao (estados, branches, titulos) sempre do PRMake. Na duvida sobre uma dessas regras:
`$REF plano <assunto>` ou `$REF consultas <assunto>`.

**Licoes aprendidas e pedido de mudancas (0106)**: como na `analisar-bug` (regras "Licoes aprendidas" e "Pedido de
mudancas num PR"), com a skill **`analisar-us`**: `prmake_rules(card, skill: "analisar-us")` / `bash $PLAN rules <card>
--skill analisar-us` (o `contexto` ja grava) traz as licoes — valem como regra; errou e foi corrigido →
`prmake_lesson_record(trigger, lesson, why, scope: ["analisar-us"], card)` na mesma vez (licao geral, nunca afrouxando
regra fixa); sinal de erro aberto → licao com `signal` ou `prmake_lesson_signal_dismiss`. PR da implementacao com
"changes requested" (PRs no GitHub, `prmake_pr_reviews`) → o PRMake cria o item `atender-review-pr`; **nao trate o review
solto no plano**. Destino com PR ja mesclado e commits novos → a **mesma** branch do destino pela regra
(`feature/<card>-dev`...) + PR novo.

**Logs da AWS: comeca curta, com teto (card 79158), e amplia em degraus (79047)**: como na `analisar-bug` (regra de mesmo nome) — janela de no
maximo 7 dias, um termo por busca com teto de 90 s (`perl -e 'alarm 90; exec @ARGV' aws ...`) e `--max-items 50` (ou Logs Insights com `limit`), `prmake_log`
antes de buscar e, sem resultado, amplie em degraus como na `analisar-bug` (Logs Insights 14 → 30 dias, varios termos,
outros grupos); "logs nao conclusivos" so depois dos degraus.

**Texto que o usuario final le = termo do Multilingual (0107, card 79047)**: como na `analisar-bug` (regra de mesmo
nome) — a US que cria ou muda mensagem, rotulo, aviso, e-mail ou texto de tela ja sai da analise com os **termos
existentes** sugeridos (`bash $MLG search "<o que a tela precisa dizer>"`, exatamente como cadastrados, com o EN), numa
tabela "Texto na tela → termo sugerido (EN)" e como opcoes na pergunta da solucao; nenhum cabe → texto novo para
**aprovacao do time do produto**; na implementacao, `bash $MLG check --repo "$WT" --base origin/<base>` antes do commit.
Sem acesso ao Multilingual: diga que nao conferiu (o grep do codigo nao prova o cadastro).

**Resultado de cada etapa (card 78505)**: como na `analisar-bug` (regra "Toda etapa conclui com RESULTADO"), toda
etapa conclui com `prmake_advance(..., result)` / `advance ... --result r.md` — o markdown rico que a pessoa ve na
sub-tarefa assim que a etapa termina (Base: tabela dos itens; dados: SQL + tabela; codigo: `ref:` fotografados; criterios
de aceite e onde a US entra). Nunca etapa concluida com resultado vazio.

**O que muda na US**: nada de `causa-raiz`, RCA, root cause no DevOps, classificacao (Resolution Type), catalogo de
padroes de bug (A–H) nem resumo PT/EN de fechamento de bug. O "porque" e o **objetivo da US**; a evidencia de pronto sao
os **criterios de aceite** (`CA-1`, `CA-2`...).

**US de RCA** (`[RCA]` no titulo / `Microsoft.VSTS.CMMI.RequirementType = RCA` no `contexto` — a US nasceu de uma analise
de causa raiz, card 78323): a analise e a implementacao seguem esta skill, mas o card **fecha como RCA**, pela ferramenta
**`fechamento-rca-us`** (o PRMake semeia): confere a validacao em QA e os CAs, RCA no Modelo do prompt de Bug como
comentario na discussion (a US nao tem campo de root cause), classificacao (preset, sem Bug Type), resumo PT/EN, Remaining
zerado e Ready for QA da US. Nesse card a palavra "RCA" pode aparecer no fechamento (e o tipo do card).

**Terminologia (obrigatoria em tudo o que a pessoa le** — titulos do plano e das etapas, Timeline, perguntas, checkpoint,
handoff, itens, PR, respostas): US = **plano de implementacao**, **implementar**, **implementacao**, **entrega**. Nunca
"correcao", "plano de correcao", "corrigir", "causa raiz", "RCA" nem "bug". A fase no servidor continua `correction`
(nome tecnico: `prmake_correction`, `contexto-correcao`, `phase: "correction"`) — so o nome da ferramenta. Onde as
referencias da `analisar-bug` (`$REF correcao ...`) dizem "correcao", leia "implementacao". Titulo do plano:
**"Implementacao <card>: <o que entrega>"** (o PRMake ajusta sozinho se vier "Correcao ...").

## Governanca (0098)

As regras de governanca vem do PRMake (`prmake_rules` e o hook `PreToolUse`, que consulta o PRMake antes de cada
comando/ferramenta) — nao repita nem invente regras aqui.
- **Barrado** ("Barrado pela governanca do PRMake: ... (regra ...)" ou "Bloqueado pelo executor do PRMake"): nao contorne, nem por outro comando, script ou
  ferramenta equivalente. Registre no plano o que precisa de uma pessoa (com a regra) e siga com o resto.
- **Aviso** ("Aviso da governanca do PRMake: ..."): siga e cite o aviso (com a regra) no resultado da etapa.

## Padroes (0101)

Igual a `analisar-bug` (secao "Padroes (0101)"): **antes de escrever** script SQL, migracao, objeto de banco ou codigo
em pasta nova da US, leia os padroes do card (`prmake_standards(card, repository?)` ou a secao "Padroes de banco e de
aplicacao" do `prmake_rules`; script: `bash $PLAN standards <card> [--repo <r>]`) e desenhe a solucao dentro deles (cite
os codigos dos padroes que a solucao segue); **antes de gravar** pelo PRMake (`prmake_file`, `prmake_work_item_file`, PR
do item) confira com `prmake_standards_check(card, text, target: sql|migration|code, path?, repository?)` (script: `bash
$PLAN standards-check <card> <arquivo>`) — **block** impede gravar (corrija e confira de novo), **warn** segue citando o
achado, **monitor**/proposto ajusta quando der. Legado no `dbo` mantem os nomes atuais. PRMake fora: siga e diga que nao
conferiu.

## Fluxos conhecidos (0113)

Igual a `analisar-bug` (secao "Fluxos conhecidos (0113)"), com `prmake_flows(type: "us")`: US de melhoria/novo
desenvolvimento = `us-desenvolvimento`; US de RCA (`[RCA]` no titulo ou Requirement Type RCA) = `rca-us`
(`prmake_flows(type: "rca")`). Grave o fluxo (`prmake_plan_flow`) ao propor, passe `flow` no `prmake_correction` e, fora
do normal, aplique o desvio do fluxo. Na US o fluxo pede: **especificar a US** (as 5 secoes no DevOps com
`prmake_devops_spec`, conferidas pela pessoa) antes de planejar, e **um item de trabalho por entrega** (cada entrega
prevista vira item proprio com as sub-tarefas dela — passo 7) — nunca so um texto "itens previstos".

## Fluxo
**0. Atualizar** — `bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet analisar-us analisar-bug 2>/dev/null || true`;
se atualizar, releia esta SKILL.md.

**1. Card** — numero informado ou da branch (`feature/<n>`, `us/<n>`). Card que **nao** e User Story →
use a `analisar-bug`. **Branch de User Story e `feature/<n>` (`BranchNamePatternUserStory`), nunca `hotfix/`** — o
`bash $PLAN branches <card> <repo>` e o `prmake_rules` ja devolvem o nome certo pelo tipo do card; nao monte nome na mao.

**2. Contexto (1 comando)** — `bash $PLAN contexto <card>`: campos, **descricao** e **criterios de aceite**
(`dados/criterios-aceite.txt`), plano `analisar-us` criado/retomado com as etapas da US, comentarios/anexos, evidencias,
engenharia reversa e Base Solvace. **Evidencias `PRECISA DE LEITURA`** (video do fluxo atual, gravacao de reuniao/
prototipo, audio, zip, arquivo grande que ficou so no DevOps): um subagente `leitor-de-evidencias` por evidencia, em
paralelo, como na analisar-bug (`$REF` nao precisa: prompt com card, `#n`, titulo, objetivo/criterios e **o que procurar**
— tela atual, regra mostrada, comportamento pedido); a leitura gravada entra em *Evidencias do card* da analise com os
tempos que importam. Conclua `identificar-card`/`coletar-dados` num `advance`. **Implementacao numa sessao
nova** (o executor pede): `bash $PLAN contexto-correcao <card>` e siga do passo 7 (ele ja lista os itens de trabalho do
card e grava as regras em `dados/regras.md`).

**3. Entender a US (`entender-us`)** — objetivo (o que muda para quem usa), atores, regras de negocio citadas, e os
criterios de aceite **numerados** (`CA-1`...; card sem criterios: derive da descricao, marque "derivado" e pergunte no
passo 6). Liste o que e duvida — duvida que decide a solucao vira pergunta no passo 6, nao suposicao.

**4. Base e codigo (`consultar-base`, `mapear-codigo`)** — como na analisar-bug (`$REF consultas 3a` para localizar
codigo): `consultar-base` conclui citando os itens (`modulo#RN-012`) ou `lacuna: ...` (o PRMake recusa sem isso).
`mapear-codigo`: para cada CA, onde a mudanca entra (tela, endpoint, servico, tabela, repositorio — legado `edv-solvace`
ou `revamp-<modulo>`), com fotografia de cada trecho citado. Dados so leitura (`sql-query.sh`, `$REF consultas 3c`).

**5. Desenhar a solucao (`desenhar-solucao`)** — `prmake_base_impact` em **cada ponto de alteracao** e 1 a 3 opcoes,
cada uma com: o que muda (tabela `# · Onde · Mudanca · CA atendido`, trechos como `[caminho:linhas](ref:<id>)` com a
proposta no `coderef`), impacto na base, riscos, esforco, **entregas** (o que vai em PR separado, em que repositorio e
para quais destinos do fluxo — nomes so do `bash $PLAN branches <card> <repo>`) e Antes x Depois quando visivel
(`$REF analise 4c`).

**6. Analise, Timeline e perguntas (`montar-analise`, `publicar`, `propor-solucoes`)** — `$CARD_DIR/analises/analise-us.md`:
`> [!SUMMARY]` (o que a US pede e a solucao recomendada), **Entendimento**, **Criterios de aceite** (tabela `CA ·
criterio · como a solucao atende · como validar`), **Base Solvace** (itens usados, lacunas registradas), **Onde entra**,
**Solucoes** (secao por opcao, nome da solucao — nunca "Opcao 1"), **Entregas e itens de trabalho previstos**,
**Duvidas**. Arquivo no plano (`prmake_file(..., "analysis", "montar-analise")` no executor; `sync` no terminal),
publique na Timeline (`prmake_timeline`) e pergunte (`prmake_ask`, como em `$REF correcao 6`): qual solucao, as
duvidas que decidem o escopo, criterios derivados (confirma?), fluxo/base de branches quando o `branches` pedir (exit 3),
se ha script de dados (vai sempre por **chamado** — `TicketSystem` das regras) e, **por ultimo, os itens de trabalho**
(card 77988) — "Como seguir com os itens de trabalho da implementacao?" com exatamente estas opcoes (na `description`, o que
acontece neste card: repositorios, PRs e destinos do `branches`, chamado): `Criar os itens e iniciar agora` · `Criar os
itens sem iniciar` (plano e itens prontos, plano pausado; a pessoa inicia pelo Executar do item na Bancada) · `Nao criar
itens agora` (os itens saem depois pelo botao **Criar itens da analise** da Bancada ou pedindo ao Especialista do caso).
Nunca o sim/nao "posso seguir com a implementacao?" nem "so a analise" sem dizer como criar os itens depois
(`$REF correcao 6` tem o que fazer com cada resposta e com o pedido "Criar itens da analise", que vale por cima do "nao").
O PRMake **recusa** o `prmake_ask` de `propor-solucoes` sem a pergunta dos itens de trabalho (card 80291).
**Checkpoint obrigatorio** de `propor-solucoes` (ate ~3.000 caracteres,
autossuficiente: objetivo, CAs, solucao por opcao com refs, entregas, branches levantadas, riscos) — a implementacao
roda numa sessao nova que le so ele. Com as respostas, `status <card> completed "" .../analise-us.md` e siga pela
resposta dos itens: iniciar → passos 7 e 8; sem iniciar → passo 7 e `status <card> paused "Criado sem iniciar — use
Executar no item da Bancada"` (fase `correction`; nenhuma etapa executada); nao criar → pare aqui.

**6b. Especificacao da US no card (card 78525)** — a US de refinamento tem os campos de especificacao no DevOps
(secoes e campos configurados no PRMake: `prmake_devops_spec(card)` sem texto le as secoes e o que ja esta preenchido;
`prmake_card` mostra em `spec`). Com a solucao decidida, monte `$CARD_DIR/analises/especificacao.md` com **uma linha de
titulo por secao, exatamente com os nomes das secoes** (hoje: `1. High Level Business Specification (PM)` → objetivo,
problema, valor, escopo, fora do escopo, decisoes; `2. Detailed Business Specification (PO)` → situacao atual com os itens
da Base, regras de negocio, cenarios de uso, criterios de aceite; `3. Specification Main Highlights` → 5-8 pontos;
`4. Technical Specification (Tech Lead / Architect)` → estado atual no codigo com `caminho:linha`, mudancas propostas,
impacto, seguranca, esforco/ordem, pontos a confirmar; `5. Main Validation Scenarios (QA)` → cenarios de validacao
DADO/QUANDO/ENTAO, um por criterio de aceite + regressao do impacto) e grave com `prmake_devops_spec(card, document)`
(script: `bash $PLAN devops <card> spec especificacao.md [--files-from <card>]`). O PRMake separa as secoes, converte o
markdown e grava cada uma no seu campo (secao vazia nao apaga o campo); registra na Timeline. Itens da Base como
`modulo#ID` no texto. **Imagens** (prototipo, prints): grave o arquivo antes (`prmake_work_item_file`/`prmake_file`) e cite
`![legenda](anexo:<nome-do-arquivo>)` — o PRMake acha pelo nome, sobe como anexo do DevOps e aponta para ele; arquivo
gravado em outro card (ex.: a analise rodou no card do bug) → `filesFrom: ["<card>"]`. Nunca caminho local nem `ref:` no
campo do DevOps. Criterios de aceite como `- [ ] ...` viram ☐ no card.

**7. Plano de implementacao → item de trabalho** — `prmake_correction(card, "Implementacao <card>: <resumo>", steps)`
(script: `bash $PLAN correction <card> "Implementacao <card>: <resumo>" -`): o PRMake cria **um item `implementation`** ligado ao plano, com **uma sub-tarefa por
etapa** (`stepKey`), e sincroniza as sub-tarefas conforme as etapas andam (voce **nao** chama `prmake_work_task` para
esse item). Etapas tipicas (adapte ao caso; nomes e descricoes concretos):

| Etapa | kind | executor | Observacao |
|---|---|---|---|
| `impacto-na-base` | `task` | claude | `prmake_base_impact` em cada ponto; vira o roteiro de regressao |
| `implementar-<repo>` (uma por repositorio) | `code` | claude | `dependsOn: impacto-na-base`; worktree e commits pelo `branches`; sem comentarios no codigo; testes so do que mudou (`$REF correcao 8`); no fim, `bash $PLAN deliver-code <card> <repo> --step implementar-<repo>` (0091: branch + diff na sub-tarefa) |
| `validar` | `validation` | claude | build/testes; CA verificaveis localmente |
| `pr-<repo>` | `pr` | claude | **descricao obrigatoria antes de abrir** (sem ela o PRMake recusa o PR): descricao pelo `pr-text` + prompt de **User Story** (sem `<RCA>`), `save-pr-text` sem rca, `open-pr` nas linhas do `branches`; comece a etapa antes de abrir e, aberto o ultimo PR dela, conclua com `prmake_advance` (a etapa termina com os PRs **abertos**) — nunca mescle |
| `aprovacao-teams-<destino>` | `task` (`taskKind: teams-message`) | claude | **o PRMake poe sozinho** depois de cada `pr-*` (envio automatico ligado em Configuracoes → Teams) e envia o pedido de aprovacao do PR ao grupo assim que o PR abre — nao crie, nao tire, nao execute; no `prmake_advance` da etapa de PR, `to` = a etapa seguinte (o advance pula as do PRMake) |
| `aguardar-merge-<repo>` | `task` (`taskKind: pr-merge`) | claude | card 80291: **o PRMake poe sozinho** depois do pedido de aprovacao, fica aguardando enquanto ha PR aberto e conclui quando todos mesclam — nao crie, nao tire, nao execute, nao conclua (o PRMake recusa); o que vem depois so comeca com o merge. Sem outra etapa pronta, encerre a vez |
| `preparar-script-<nome>` (so com script de dados) | `task` | claude | escreve o `.sql` com rollback e a consulta de validacao e o **chamado completo**; **antes** de concluir, grava no plano com `key` = a etapa do chamado: `prmake_file(card, "01_<card>_<nome>.sql", ..., "script", "chamado-<nome>", phase: "correction")` e `prmake_file(card, "chamado-<card>-<nome>.md", ..., "ticket", "chamado-<nome>", phase: "correction")` (1a linha = titulo; corpo: link do card, cliente, ambiente, banco, o que o script faz e por que — pelo objetivo da US —, rollback, consulta de validacao). O PRMake recusa a etapa do chamado com o usuario sem os dois arquivos |
| `chamado-<nome>` | `ticket` | **user** | `dependsOn: preparar-script-<nome>`; descricao cita os arquivos ("Abra o chamado no `TicketSystem` com o texto de `chamado-<card>-<nome>.md` e anexe `01_<card>_<nome>.sql`; depois use **Anexar chamado** nesta etapa/sub-tarefa com o link"); a etapa fica aguardando o chamado e **conclui sozinha** quando a pessoa marca o chamado como resolvido — nunca peca para clicar em *Concluir* nem ponha a validacao na descricao desta etapa |
| `validar-chamado-<nome>` | `validation` (`taskKind: sql-query`) | claude | `dependsOn: chamado-<nome>`; com o chamado resolvido, roda a **consulta de validacao** do script (somente leitura, `sql-query.sh` no host/banco do cliente) e confirma que os dados mudaram como o script previa; grava o resultado (consulta + linhas) como evidencia: `prmake_file(card, "validacao-<card>-<nome>.md", ..., "analysis", "validar-chamado-<nome>", phase: "correction")` + resumo na Timeline. Divergencia → `fail` dizendo o que ficou diferente (o chamado volta para a pessoa). As etapas seguintes que dependem dos dados (ex.: `validar-qa` com CA de dados, `fechar-card`) dependem desta |
| `validar-qa` | `validation` | **user** | a pessoa valida os CAs em QA (roteiro na descricao: CA → passo → esperado) quando algum PR do `branches` tem destino QA. **O card nunca fecha so com o PR mesclado** (card 78323): repositorio sem destino QA no fluxo (ex.: revamp-backend, so `development`) nao ganha esta etapa, mas ganha o **item de validacao em ambiente `qa`** (`prmake_env_validation`, abaixo) e o fechamento depende dele |
| `fechar-card` | `task` | claude | ultima etapa: confere PRs e CAs e **nao move nem preenche o card** — cria (sem iniciar, sem duplicar) o item de fechamento: **US de RCA** → `prmake_tool_run(card, "fechamento-rca-us", {classification})` (preset pelo que a implementacao fez: codigo → `code-fix`); outra US → so mover com a acao configurada (`devops <card> config`) e autorizada nas respostas. O fechamento roda depois da validacao em QA aprovada |

**Categoria na Bancada (`taskKind`)** — cada etapa vira uma sub-tarefa do item de trabalho e a categoria dela aparece
na Bancada. Informe `taskKind` (catalogo `WorkItemTaskKinds`) em toda etapa que nao for codigo: `research` (analise/consulta
sem alterar nada — `impacto-na-base`, levantamentos), `sql-query` (consulta SQL so leitura), `sql-script` (`preparar-script-*`),
`ticket` (`chamado-*`), `sql-query` (`validar-chamado-*`), `pr` (`pr-*`), `devops-action` (`preparar-fechamento`, `fechar-card`, mover o card, root cause,
classificacao), `notify` (Timeline), `teams-message` (mensagem num grupo do Teams — o PRMake envia; so a pedido, com o grupo que a pessoa escolher), `comment`, `pr-text`, `decision` (decidir com a pessoa), `manual` (tarefa
da pessoa sem tipo proprio) ou `task` (o que nao cabe em nenhuma); `code` **so** em etapa que altera codigo. Sem `taskKind`
o PRMake deduz pela chave e pelo titulo (nunca mais "Alterar codigo" para etapa `task`), entao use as chaves desta tabela.

Script de dados **sempre** vai com o trio `preparar-script-*` + `chamado-*` + `validar-chamado-*` (nunca script sem
chamado, chamado sem o arquivo do chamado completo, nem chamado sem a conferencia depois) — igual ao Bug (`$REF correcao
7`, linha do chamado).

**Entregas independentes** (ex.: um PR para producao e outro para `release-version`; uma parte do back que pode ir antes
do front; um script de dados que vai depois): alem do plano, crie **itens proprios** (item com sub-tarefa `sql-script`
ganha sozinho as sub-tarefas do chamado — gerar o chamado completo + a pessoa abre no sistema de chamados e anexa o
link + conferir os dados depois do chamado; nao duplique):
1. `prmake_work_items(card)` (script: `bash $PLAN work-items <card>`) — ja existe item com o mesmo objetivo
   (titulo/sub-tarefas/fingerprint, status nao cancelado)? Nao crie outro; cite o existente.
2. `prmake_rules(card, skill: "analisar-us")` (ou `dados/regras.md`) para os nomes: branch por destino (`release-version` → `<branch>-rv`),
   titulo, commit — nunca invente.
3. Ferramenta pronta que serve (`prmake_tools(card)`: PR para uma branch, promocao, ajuste pos-QA...) →
   `prmake_tool_run(card, key, answers)`. Senao `prmake_work_item_create(card, title, description, tasks, type,
   planPhase: "correction")` com `type` do item (`implementation` para codigo da US, `pull-request` para so levar PRs,
   `data` para script com chamado (ferramenta `script-com-chamado`),
   `data`, `ticket`... — nunca `user-story`), cada sub-tarefa com `kind` do catalogo (`branch, cherry-pick, code, pr,
   devops-state, devops-action, pr-text, sql-query, sql-script, validation, comment, manual, ticket, notify, research,
   decision, task` — `code` so quando altera codigo), `executor` e `params` reais (`repository`, `branch`, `from`, `target`...). Resposta `duplicate` → nao
   insista; `allowDuplicate` + motivo so se for de fato outro trabalho. Esses itens rodam pelo
   `executar-item-de-trabalho` quando a pessoa clicar "Executar".

**Item de validacao em ambiente (0092)** — toda implementacao que altera algo e precisa ser validada ganha (sem duplicar)
o item de validacao, uma sub-tarefa por ambiente: `prmake_env_validation(card, environments, plant?, scenario?,
expected?)` — padrao: `dev` e `qa` quando ha PR para eles, `sandboxefeso`/`sandboxrt` quando o fluxo leva para a
homologacao, e o **cliente especifico** da US (producao ou sandbox do cliente, com a planta, quando a US e de um
cliente — `bash ~/.claude/skills/validar-ambiente/scripts/env.sh resolve <cliente>`); ambiente pedido pela pessoa entra
tambem. `scenario` = os criterios de aceite como roteiro (CA → passo → esperado). Fica pendente: roda quando a
implementacao estiver no ambiente (skill `validar-ambiente`: login, prints e evidencias na sub-tarefa). Criado depois do
merge (0103): `scheduledAt: "+2h30m"` (o tempo da esteira) para rodar sozinho, ou `parked: true` quando a esteira e
manual/hora incerta (a pessoa decide se e quando).

**8. Executar** — como a analisar-bug (`$REF correcao 8`): `control` entre etapas, worktree do card, PRs com
`open-pr`, espera com `prmake_handoff` (primeira pessoa, como quem trata o card; espera como status: "Aguardando abrir chamado"), nova rodada no mesmo plano se a validacao falhar (`$REF correcao 8b`). Plano
concluido → o PRMake conclui o item.

**9. Aprender e reportar** — lacunas ja registradas; regra nova ou item da base errado → `arch.sh suggest ... --kind
learning|divergence --card <card>`. Reporte: card, solucao, itens de trabalho (numeros), PRs, o que ficou com quem.

**Etapa pedida (`pedido-*`)** — acrescentada pela pessoa via Especialista do caso ("antes de continuar, confira X"):
entra pendente antes da etapa em que voce parou. Ao ser retomado, faca-a primeiro e volte; se o achado mudar a
solucao, atualize a analise e as perguntas abertas. Ao refinar as etapas, mantenha as `pedido-*`.
**Ordem, pausa e cancelamento pela pessoa (card 78680):** siga a ordem **atual** do `prmake_plan` (a proxima e a primeira
etapa pronta); nao comece etapa `held` (pausada) nem as que dependem dela; etapa `pinned` fica onde a pessoa pos.
**Agendamento (0103):** etapa que espera uma **hora conhecida** (esteira ~2 h depois do merge, job da madrugada) → nao a
deixe em espera so pela hora: `prmake_work_schedule(card, <#n da sub-tarefa>, "set", at: "+2h30m" | "<ISO com offset>")`
(sem offset = Brasilia), diga quando roda e siga com as independentes; etapa agendada (`scheduledAt` no `prmake_plan`) e as
dependentes nao se comecam — na hora o PRMake retoma. Depois do merge confirmado, o item de validacao dos ambientes das
branches mescladas nasce com `scheduledAt` (tempo da esteira) ou `parked: true` (esteira manual/hora incerta).

## Referencias da analisar-bug — `bash $REF <arquivo> <secao>` (so a secao, so na hora)
| Quando | Comando |
|---|---|
| localizar codigo, Cognito, banco | `$REF consultas 3a` · `3b` · `3c` |
| fotografias do codigo · mock visual | `$REF analise 4b` · `4c` |
| perguntas, espera nas duas pontas | `$REF correcao 6` |
| fluxo de branches, PRs, execucao, nova rodada | `$REF correcao 7` (parte de branches) · `8` · `8b` |
| plano (retomar, control, block, watch) | `$REF plano <secao>` |

### Itens de trabalho ricos (0087) — a pessoa entende tudo sem abrir o codigo

Quem abre o item (ou a sub-tarefa) na Bancada deve entender, **de forma clara e objetiva, o que sera feito, cada passo e
cada alteracao**. Por isso, ao montar o plano de implementacao e os itens, **antes** de chamar `prmake_correction` /
`prmake_work_item_create` / `prmake_tool_run`:
1. **Fotografe todo codigo que muda ou que explica a mudanca** (`prmake_code_ref`/`$PLAN coderef <card> <ref> --repo <repo> --file <caminho> --lines A-B`,
   com `--change alterar|criar|remover`, `--why` e `--after` quando muda). O link `[caminho:linhas](ref:<ref>)` abre o popover com o codigo
   atual e o diff — o mesmo da analise. Reaproveite as fotografias da analise (mesmo id).
2. **Descricao do item** (markdown): *O que sera feito* (2–4 frases), *Por que* (causa/criterio), *Onde* (lista `[caminho:linhas](ref:id)` — **Alterar/Criar/Remover**),
   *Regras da Base Solvace* (`modulo#RN-012`, `UC-003`: viram link para o item da engenharia reversa), *Como validar*.
3. **Cada sub-tarefa/etapa de codigo (`kind=code`)**: descricao com o arquivo e a linha (`[caminho:linhas](ref:id)`), o que muda **nessa** linha, o porque e a regra da
   Base que ela cumpre. O PRMake **recusa** etapa/sub-tarefa `code` sem nenhuma citacao e citacao sem fotografia — corrija e crie de novo.
   Sub-tarefa nao-codigo (PR, chamado, script, validacao): diga exatamente o que entregar (branch/destino, titulo, arquivo, criterio).
4. **Arquivos, imagens e textos entram no item**: o que ajuda a entender ou executar — analise (`.md`), mock Antes x Depois, script `.sql`, chamado, dados.
   Texto: `prmake_work_item_file(card, number, name, content, kind, taskNumber?)` (vincule a sub-tarefa com `taskNumber`). Imagem/binario: grave no
   **plano** (`bash $PLAN upload <card> <arquivo> ...` ou `prmake_file`) — o item ligado ao plano mostra os arquivos do plano na aba Arquivos; item avulso,
   so texto. **Cite cada arquivo na descricao** (nome do arquivo) para a pessoa saber o que abrir.
   **Nome de arquivo sempre com o numero do card**: `00_<card>_consulta-<assunto>.sql`, `01_<card>_<nome>.sql`,
   `99_<card>_rollback_<nome>.sql` (ex.: `99_78262_rollback_ligar-sso-otronnier.sql`), `chamado-<card>-<nome>.md`,
   `validacao-<card>-<nome>.md`; so `analise-inicial.md` e `solucoes.md` ficam sem (o PRMake procura por eles).
5. Nada de "ver analise": a descricao se basta. Texto curto, em pt-BR, sem jargao desnecessario.
