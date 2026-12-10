# Skills do PRMake para o Claude Code

Fonte única das skills (feature 0024). Cada deploy da API publica o conteúdo desta pasta em
`GET /api/v1/Skills` (a imagem copia `skills/` para `/app/skills`); `~/.claude/skills` de cada pessoa é só a instalação.

| Pasta | O que é |
|---|---|
| `analisar-bug/`, `gerar-prmake/`, `gerar-handover/`, `prmake-timeline/` | as skills (`SKILL.md`, `scripts/`, `skill.json` com requisitos e setup) |
| `analisar-us/` | 0085: analise de User Story no mesmo ciclo da `analisar-bug` (plano Kind `analisar-us`, sem causa raiz/RCA): criterios de aceite, Base Solvace, solucao, itens de trabalho `implementation` (plano de implementacao — nunca "correcao" na US). Usa os scripts da `analisar-bug` |
| `executar-item-de-trabalho/` | 0085: executa um item de trabalho (pedido `work-item` do executor ou `/executar-item-de-trabalho <card> <n>`): sub-tarefas na ordem, com resultado, saidas e "como desfazer" |
| `desfazer-item-de-trabalho/` | 0085: desfaz um item cancelado (pedido `work-item-undo`): sub-tarefas feitas em ordem reversa — fecha PR, apaga branch criada, reverte commit, volta o card — sempre pelo PRMake |
| `especialista-do-caso/`, `base-solvace/`, `engenharia-reversa/` | especialista do caso (0080), Base Solvace e engenharia reversa |
| `validar-ambiente/` | 0092: validacao em ambiente (sub-tarefa `env-validation`): `scripts/env.sh` acha ambiente/planta/admin (configuracao `ValidationEnvironments` + banco corporativo), abre o Chrome da maquina logado (`env_browser.py`, Playwright no venv; senha so em `~/.claude/solvace-env-credentials.json`, gravada pela pessoa em PRMake → Meus acessos (0109, pelo executor) ou por `prmake-skills.sh env-credentials`) e sobe os prints como evidencia da sub-tarefa; DEMO/producao com gravacoes bloqueadas |
| `especialista-de-gestao/` | 0099: especialista da **Mesa de gestao** — guardiao de um epico (chave `E<numero>`, mesma conversa/ferramentas `prmake_case_*` do `especialista-do-caso`, escolhido pela fila quando a chave e de epico): consulta, cria (checando duplicado), edita, move e comenta cards no DevOps pelo PRMake (`prmake_devops_*`), gere o epico (`prmake_epic*`), cria/executa itens de gestao sem duplicar; quebra em historias, triagem em lote, resumo semanal, cards parados. Confirma lote > 10 cards; nunca fecha/remove card sem a pessoa decidir |
| `especialista-do-prmake/` | 0112: **Especialista do PRMake** — a conversa da Governanca (chave `PRMAKE`, so administradores, mesma conversa/ferramentas `prmake_case_*`): conhece o PRMake (`references/prmake.md`), le skills/acoes/ferramentas (`prmake_gov_*`) e, a pedido, grava ajustes sem deploy (secoes e orientacoes das skills, prompts das acoes inteligentes, ferramentas e tipos de sub-tarefa) — sempre com previa e confirmacao, com motivo e revisao |
| `mako/` | 0123: **Mako** — assistente pessoal (chave `MAKO-<id>`, so da pessoa; mesma conversa/ferramentas `prmake_case_*` + `prmake_mako_*`): sessao nova por pedido com o pacote de contexto, tarefas agendadas/recorrentes, feed vivo, memoria, conectores da maquina (`references/conectores.md`), ideias por perfil; nao trata card, nunca aprova nem mescla |
| `tarefas-de-gestao/` | 0099: guia dos kinds de gestao que a `executar-item-de-trabalho` delega (`devops-query`, `devops-create`, `devops-update`, `devops-move`, `report`, `duplicates`, `understanding`, `rca-doc`, `pdf`); `scripts/gestao.sh` (→ `gestao.py`, so stdlib): consulta pelo PRMake gravada como arquivo do item, numeros do relatorio, grupos de duplicados, parados por coluna, `save`/`pull` de arquivos do item, PDF pelo servidor e `rca-check` (o `rca_check.py` da `gerar-prmake`) |
| `_tooling/install.sh` | instalador de um comando para macOS/Linux/Git Bash (servido em `/Skills/install.sh`); instala jq/unzip/python3, o Claude Code e o GitHub CLI (`gh`) que faltarem e o executor (0110) |
| `_tooling/install.ps1` | instalador do Windows no PowerShell (servido em `/Skills/install.ps1`): winget para Git/jq/Python/gh, o Claude Code pelo instalador oficial e roda o `install.sh` no Git Bash |
| `_tooling/prmake-skills.sh` | `install` · `update [--quiet] [--force]` · `status` · `doctor` · `repos` · `db-credentials` · `env-credentials` · `governance` (servido em `/Skills/tool`, instalado em `~/.claude/skills/.prmake/`) |
| `_tooling/prmake-governance.py` | 0098: hook único de governança do Claude Code (servido em `/Skills/tool/governance`, mesma versão da ferramenta) |

**Instalar** (o comando com a api-key está na tela *Skills* do PRMake):

```bash
# macOS / Linux
curl -fsSL -H "x-api-key: <api-key>" https://api.softhouse.app.br/api/v1/Skills/install.sh | PRMAKE_TOKEN=<api-key> bash
```

```powershell
# Windows (PowerShell)
$env:PRMAKE_TOKEN='<api-key>'; irm -Headers @{'x-api-key'=$env:PRMAKE_TOKEN} https://api.softhouse.app.br/api/v1/Skills/install.ps1 | iex
```

**Um comando só (0110)**: o mesmo comando também instala o que faltar do **Claude Code** (instalador oficial:
`curl -fsSL https://claude.ai/install.sh | bash` / `irm https://claude.ai/install.ps1 | iex`) e do **GitHub CLI** (`gh`:
Homebrew ou o binário oficial em `~/.local/bin`; winget no Windows), instala e liga o **executor** por padrão
(`PRMAKE_AGENT=0` pula; quem já tem executor registrado não tem nada refeito — ele se atualiza sozinho; `PRMAKE_AGENT=1` é o
comando antigo, igual a antes) e, num terminal, quando o GitHub do PRMake está vazio, oferece conectá-lo pelo `gh` desta
máquina (com confirmação; `gh auth login --web` se não estiver logado — o token vai do executor direto para a API, caminho
B da 0108; `PRMAKE_GITHUB=0` pula). No fim orienta o login do Claude Code (`claude` → `/login`) se faltar. Nada já configurado
é refeito sem pedir: login do `gh`, hook, MCP e mapa de repositórios continuam como estão. `PRMAKE_NO_DEPS=1` não instala nada.

Windows (0035): as skills rodam no Git Bash (o shell do Claude Code). A ferramenta cria em `~/bin` os atalhos `python3`
(o da Microsoft Store não roda) e `jq` (sem CRLF), põe `~/bin` e `PYTHONUTF8=1` no `~/.bashrc`, usa `setup.windows` do
`skill.json` (venv em `.venv/Scripts`) e registra o hook com `"shell": "powershell"` chamando o Git Bash pelo caminho
absoluto. `rsync`/`unzip` são opcionais em todos os sistemas (fallback: cp/find e bsdtar ou `python3 -m zipfile`).

**Atualização automática**: o instalador coloca um hook `SessionStart` em `~/.claude/settings.json` que roda
`prmake-skills.sh update --quiet` a cada sessão do Claude Code (só baixa o que mudou; sem rede, não faz nada).
Arquivo alterado à mão numa skill instalada não é sobrescrito — `prmake-skills.sh status` mostra, `update --force <skill>` substitui.
Quando o update pula uma skill por isso, o hook imprime um `ATENCAO: skills do PRMake NAO atualizadas — ...` no stdout (o stderr do hook
SessionStart não chega ao Claude), e o Claude avisa o usuário na sessão em vez de seguir com a versão velha.

**Itens de trabalho (0085)**: o plano de correcao da `analisar-bug` (Bug) / de implementacao da `analisar-us` (US) vira **item de trabalho** no PRMake
(uma sub-tarefa por etapa, sincronizada pelo servidor); entregas independentes viram itens proprios
(`prmake_work_item_create`, sempre conferindo `prmake_work_items` antes). Itens avulsos (criados na tela ou pelo
especialista) rodam pela `executar-item-de-trabalho` e, cancelados com "desfazer", pela `desfazer-item-de-trabalho`.
Nomes de branch/titulo/commit vem das regras do PRMake para o card (`prmake_rules` / `prmake-plan.sh rules`, com
`BranchSuffixByTarget`: release-version → `-rv`). Subcomandos novos do `analisar-bug/scripts/prmake-plan.sh`: `rules`,
`work-items`, `work-task`, `close-pr`, `delete-branch`, `open-pr ... --item <n>`, `worktree ... --item <n>`; o
`branches` acrescenta `por-destino:`/`branches-por-destino:`; o `contexto` detecta User Story (plano `analisar-us`,
criterios de aceite em `dados/criterios-aceite.txt`).
Rodada 5: o `especialista-do-caso` **executa** as acoes que a pessoa pede (Timeline, horas, card no DevOps, `prmake_pr_open`,
criar/cancelar/executar item) com a integracao de quem pediu — nunca o plano; item com `sql-script` ganha sozinho as
sub-tarefas do chamado (o `executar-item-de-trabalho` grava o chamado completo com `prmake_work_item_file`, kind `ticket`).

**Itens recorrentes (0114)**: so na Mesa de gestao (especialista de gestao, card `E<n>`), pelas Ferramentas ou criando o
item a mao na Bancada — `recurrence {unit: minute|hour|day|week|month, every, days?, until?, maxRuns?}` no
`prmake_work_item_create`/`prmake_tool_run` (o MCP recusa fora do epico). Entre as execucoes o item fica `recurring`
(laranja); cada execucao recomeca as sub-tarefas e, ao terminar, vira uma linha do historico (`GET WorkItems/{n}/runs`,
`prmake_work_recurrence history`); `skip-next` cancela so a proxima, `stop` encerra. Ocorrencia com a anterior ainda rodando
fica pulada (sem rodar por cima); o tique e o mesmo do agendamento.

**Agendamento (0103)**: item ou sub-tarefa pode esperar uma hora (`prmake_work_schedule(card, number, set|park|clear|run-now,
at?)`; `at` ISO com offset — sem offset = Brasilia — ou `+2h30m`/`+1d`, ate 60 dias). Na hora o PRMake roda sozinho, na
maquina de quem agendou; sub-tarefa agendada segura so ela e as dependentes (vale no espelho do plano: `scheduledAt` na
etapa). `prmake_work_item_create`/`prmake_tool_run`/`prmake_env_validation` aceitam `scheduledAt`/`parked`;
`prmake_work_item_execute` recusa item agendado sem `runNow`. Regra das skills: espera de **hora conhecida** (esteira depois
do merge, job da madrugada) vira agendamento, nunca `wait`; validacao pos-merge nasce agendada (`+2h30m`) ou em espera sem
data (`parked`). O executor nunca comeca nem espera a agendada. Na Bancada: relogio lilas.

**Licoes aprendidas e pedido de mudancas (0106)**: agente que erra e e corrigido grava a licao na hora
(`prmake_lesson_record`; parecida reforca a existente); o PRMake registra sozinho sinais de erro (item do especialista
cancelado logo depois, entrega refeita, item reaberto, "changes requested") que o proximo agente transforma em licao ou
descarta (`prmake_lesson_signal_dismiss`). As licoes ativas entram no fim do `prmake_rules(card, skill)` / `GET
Skills/rules?card=&skill=` e no `prmake_case_context` — os scripts pedem com a skill (`prmake-plan.sh rules <card> --skill
<nome>`, o `contexto` usa a do plano; `prmake-case.sh rules` usa a do especialista; cache `dados/regras.md` vale so para a
mesma skill, marca em `dados/regras.skill`). PR do card com "changes requested" → item automatico `atender-review-pr`
(ler o review no GitHub com `prmake_pr_reviews` → ajustar so o codigo novo do PR → `pr-update`: PR aberto se atualiza, PR
ja mesclado ganha PR novo da mesma branch → `review-reply`: responde cada comentario e pede nova revisao; nunca aprova nem
mescla). "Analise inicial" pelo especialista = `prmake_analysis_start`; revisao de PR so publica na Timeline com
`timeline: sim`.

**Mesa de gestao (0099)**: itens de trabalho de um **epico** usam a chave `E<numero>` como card (mesma numeracao `#n` de
itens e sub-tarefas). A `executar-item-de-trabalho` roda o item e, nos kinds de gestao, segue a `tarefas-de-gestao` (sem
branch/PR/estado de card no epico); a conversa da Mesa roda a `especialista-de-gestao`. Toda gravacao no DevOps passa pelo
PRMake (`prmake_devops_card_create/update/move`, integracao pessoal de quem age); relatorios/RCAs viram arquivos do item e
PDF gerado no servidor (`prmake_pdf` / `gestao.sh pdf`).

**Mudar uma skill** = mudar aqui e fazer o deploy da API. A versão de cada skill é o hash do conteúdo (muda sozinha).
**0112 — ajuste sem deploy:** na Governança (aba Skills, ou pedindo ao Especialista do PRMake) uma seção de um `.md` pode
ser substituída ou complementada, ou ganhar uma orientação nova (inclusive em várias skills). O ajuste fica no banco
(`governance.GovernanceSkillOverrides`, com revisões); o pacote servido sai com ele e a versão vira o hash do deploy + os
ajustes — o SessionStart e o executor instalam a nova. Sessões abertas recebem "Orientações da governança" no
`prmake_rules`/`Skills/rules?skill=`. Deploy que muda a seção não apaga o ajuste (seção sumida vira orientação no fim).
`skill.json`: `requires` (comandos necessários) e `setup` (`check`/`run`, ex.: o `.venv` do `python-tds` da `analisar-bug`).

**Executor e MCP (0039)**: `prmake-skills.sh agent install` baixa o executor (`prmake-agent`, binário publicado pela API em
`GET /api/v1/ExecutionWorker/agent/<rid>`), registra a máquina e liga o serviço do usuário — o PRMake passa a rodar a
`analisar-bug` pela tela ("Analisar com Claude", respostas, "Continuar") sem terminal. O instalador também registra no
Claude Code o MCP remoto do PRMake (`<api>/mcp`, header `x-api-key`); `prmake-skills.sh mcp` refaz, `mcp remove` tira.
Desde a 0110 o instalador já instala o executor (`PRMAKE_AGENT=0` pula; `PRMAKE_AGENT=1` continua valendo e refaz como
antes). Fonte do executor: `tools/Cime.ExecutionAgent`.

**Repositórios da máquina (0048)**: cada pessoa clona onde quer — nada de caminho fixo. A ferramenta monta o mapa
`~/.prmake/repos.json` (nome do repositório pelo `remote origin` → pasta) procurando clones de trabalho dos repositórios
que casam com `BranchStrategy.repositories` (Skills Configurations) nas pastas comuns (`~/repos`, `~/source`, `~/dev`,
`~/projects`, `~/code`, `~/git`, `~/workspace`, `~/work`, `~/Documents` fora do macOS, `C:/repos`… no Windows) até 4
níveis, mais a própria home (1 nível). Ignora worktrees, ocultas, `node_modules`/`bin`/`obj`/`dist`/`packages`,
`.prmake-wt` e `kb-mirror`. Dois clones do mesmo repositório = ambíguo (ninguém escolhe sozinho).

```bash
bash ~/.claude/skills/.prmake/prmake-skills.sh repos                  # mostra o mapa, ambíguos e padrões sem clone
bash ~/.claude/skills/.prmake/prmake-skills.sh repos scan             # procura de novo (no terminal: confirma/corrige)
bash ~/.claude/skills/.prmake/prmake-skills.sh repos set <repo> <pasta>   # fixa à mão (valida o remote); a busca não mexe mais
bash ~/.claude/skills/.prmake/prmake-skills.sh repos path <repo>      # pasta (exit 2 = fora do mapa, 3 = ambíguo)
```

- `install` e `agent install` procuram e (com terminal) perguntam; quem já tinha instalado ganha o mapa no próximo
  `update` do hook, em segundo plano (marca `.repos-v1`), com um aviso de uma linha quando há pendência.
- `PRMAKE_REPOS_ROOTS` (pastas separadas por `:`) troca as raízes da busca; `PRMAKE_REPOS_SCAN_TIMEOUT` (60 s) o tempo
  máximo; `PRMAKE_HOME` a pasta do mapa. `EDV_SOLVACE_DIR`/`REVAMP_DIR` valem por cima do mapa.
- macOS: `Documents`/`Desktop`/`Downloads` ficam fora da busca padrão (pedem permissão do sistema, inclusive ao serviço
  do executor) — repositórios lá: `repos set` ou `PRMAKE_REPOS_ROOTS`.
- Usam o mapa: `revamp-repos.sh` (`list`/`where`/`grep`), `prmake-plan.sh branches`/`worktree`, `arch.sh stale` e o
  executor (pasta onde abre o Claude, `--add-dir` dos repositórios fora dela, "Meus executores" e o doctor).

**Repositórios gerenciados (0110)**: a pessoa não precisa clonar nada. Quando o `repos path` não acha o repositório no
mapa, o executor (1.12.0+) clona sozinho em `~/.prmake/repos/<repo>` com **clone parcial** (`--filter=blob:none`) e põe no
mapa como `source: "managed"` (gerenciado); antes de cada trabalho de card ele faz `fetch` dos gerenciados (e avança a
branch limpa). Só clona o que casa com `BranchStrategy.repositories` ou com `ManagedRepositoriesPrefetch` (Skills
Configurations — clones adiantados em segundo plano depois da instalação; vazio = nenhum).

- **O mapa da pessoa manda**: clone próprio (busca, `repos set`, variável) sempre vence — a busca troca o gerenciado pelo
  clone da pessoa quando acha um; dois clones dela = ambíguo (ela escolhe, nada é clonado). Os gerenciados nunca entram na
  busca nem mudam a pasta de trabalho de quem já tinha clones.
- **Credencial**: primeiro o git da pessoa como está; se não alcançar, só naquele comando o credential helper do executor
  (`prmake-agent git-credential`: token do `gh` desta máquina ou, sem ele, o do GitHub conectado no PRMake via
  `ExecutionWorker/git-credential`) — nunca a configuração global do git nem o login do `gh`. Clone feito assim guarda o
  helper só na configuração local do clone gerenciado (o clone parcial busca arquivos depois).
- `repos path`: exit 4 = o executor está clonando (tente de novo em alguns minutos); `PRMAKE_MANAGED_REPOS=0` desliga o
  clone pela ferramenta; `managedRepos: false` no `~/.prmake-agent/config.json` desliga no executor.
- `repos clone <repo>` / `repos fetch [repo]` fazem na hora; `repos` e o `doctor` mostram os gerenciados; a tela
  **Meus executores → Repositórios** (canal local, propósito `repos`) mostra origem/pasta/último fetch, clona agora e
  escolhe entre dois clones.

**Governança (0098)**: o `install`/`update` baixa `prmake-governance.py` para `~/.claude/skills/.prmake/` e registra o
mesmo comando nos hooks `SessionStart`, `UserPromptSubmit`, `PreToolUse`, `PostToolUse` e `Stop` do
`~/.claude/settings.json` (idempotente; os hooks de terceiros e o `SessionStart` de atualização ficam como estão). As
regras e os hooks ativos vêm do PRMake (`GET Governance/hooks/config`, cache em `~/.prmake/governance.json` por
`cacheSeconds`): no `PreToolUse` a ferramenta que casa com as regras é avaliada (`POST Governance/evaluate`) — barrada,
o Claude recebe "Barrado pela governança do PRMake: <motivo> (regra <key>)"; aviso, segue com o aviso no contexto. Os
demais eventos vão em lote para `POST Governance/hooks/events` (fila `~/.prmake/governance-queue.jsonl`; nunca o texto
do pedido, só o tamanho). Sem rede ou passou de `timeoutMs`: vale o `failOpen` (padrão: deixa passar); erros em
`~/.prmake/governance.log`. O executor (1.7.0) põe o mesmo hook no settings dele (`--from-executor`) e mantém o
`prmake-agent guard` como rede de segurança sem rede, que também reporta o bloqueio (`rules: ["executor-guard"]`).

```bash
bash ~/.claude/skills/.prmake/prmake-skills.sh governance            # status: hooks instalados, versão e modo da config, fila
bash ~/.claude/skills/.prmake/prmake-skills.sh governance test "git push --force"   # o que as regras decidem (não executa)
bash ~/.claude/skills/.prmake/prmake-skills.sh governance off        # remove só os nossos hooks (o update não reinstala)
bash ~/.claude/skills/.prmake/prmake-skills.sh governance on         # religa
```

**Padrões de banco e de aplicação (0101)**: os padrões (nomes de tabela/chave/índice/procedure/view, scripts, camadas e
pastas — carga da wiki "Data Nomenclature and Rules" e da engenharia reversa) ficam na governança do PRMake; nada fixo
nas skills. As skills que escrevem SQL/migração/código (`analisar-bug`, `analisar-us`, `executar-item-de-trabalho`,
`gerar-prmake`, `especialista-do-caso`) leem os padrões do card antes (`prmake_standards` / seção do `prmake_rules` /
`prmake-plan.sh standards <card> [--repo r]`) e conferem antes de gravar (`prmake_standards_check` /
`prmake-plan.sh standards-check <card> <arquivo> [--target sql|migration|code] [--repo r]`, exit 3 = block); o
`upload`/`sync` do `prmake-plan.sh` e o `upload` do `prmake-case.sh` conferem `.sql` sozinhos (block não envia; PRMake
fora segue com aviso). O hook de governança, só com o hook `evaluate` ativo: no `PostToolUse` de Write/Edit/MultiEdit em
`.sql` ou migração (pasta `migrations`/`Migrations`, sem `*.Designer.cs`/`*ModelSnapshot.cs`) lê o arquivo (até 200 KB),
chama `POST Governance/standards/check` (repositório pelo remote origin, card pela branch, caminho relativo à raiz) e
devolve até 10 achados ao Claude ("Padrões do PRMake (0101) em <arquivo>: ..."); no `PreToolUse` de Write de `.sql`
com decisão block, nega com os achados (a conferência do Pre vale para o Post — não grava o achado duas vezes). PRMake
fora ou sem o recurso: deixa passar sempre (404 não pergunta de novo por 10 min); `"standards": false` na config dos
hooks desliga só esta parte.
