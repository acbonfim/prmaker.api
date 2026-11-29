# Status 0110

- Branch: `feature/0110` (prform.api-0110 e prform-app-0110), a partir de origin/master (depois da 0108 e da 0109).
- Executor: **1.12.0** (repositórios gerenciados, credential helper, `github connect`, canal local `repos`).
- Migração: `SeedManagedRepos0110` (DefaultContext, só dados; snapshot sem mudança).
- Merge: autorizado previamente pelo usuário (back e front juntos).

| Fase | Estado | Notas |
|---|---|---|
| B1 — API | ✅ | `GET ExecutionWorker/repositories` (Owner/host do GitHub da pessoa, padrões do `BranchStrategy`, `ManagedRepositoriesPrefetch`; executor ou api-key, sem segredo); `POST ExecutionWorker/git-credential` (só a credencial do executor, token do DONO renovado se OAuth, `Cache-Control: no-store`, 404 sem GitHub conectado, log sem token); chave `ManagedRepositoriesPrefetch` (List csv, vazia = nenhum) + catálogo 0086 |
| E1 — executor | ✅ | `ManagedRepos`: clone parcial `--filter=blob:none` numa pasta temporária + rename em `~/.prmake/repos/<repo>`, trava por repositório entre processos, erro gravado para o processo que espera; mapa com `source: "managed"` nunca por cima de clone da pessoa (que exista) nem de ambíguo, tira dos "sem clone" o padrão atendido; adota pasta gerenciada que já exista; só nomes das regras/adiantados (forma curta `revamp-` como o `repos path`); fetch `--prune` + `merge --ff-only` se limpo, antes do trabalho de card (pulado se < 3 min, prazo 60 s; especialista/Base/épico não esperam); clones adiantados 30 s depois de ligar e a cada 6 h. Credencial: `ls-remote` com o git da pessoa; não alcançou → `-c credential.helper= -c credential.helper=!'…/prmake-agent' git-credential` só no comando e na config LOCAL do clone (gh da máquina → integração do PRMake; só https e o host do GitHub; store/erase não gravam). Nada no git global, nada no login do gh. CLI `repos ensure` (clone em processo à parte com `set -m`, espera até N s; 0/2/3/4), `repos clone/fetch/prefetch/list`, `github status/connect`, `git-credential`. `ReposLocal` no canal local. `--add-dir` da pasta dos gerenciados; pasta de trabalho só pelos clones da pessoa (quem tinha clones fica igual); doctor/report com gerenciados, último fetch e erro; `managedRepos: false` desliga. 1.11.0 → 1.12.0 |
| S1 — skills | ✅ | `install.sh`: Claude Code (instalador oficial, `~/.local/bin`) e gh (Homebrew ou binário oficial sem sudo) se faltarem (`PRMAKE_NO_DEPS=1` só avisa); `install.ps1`: winget `GitHub.cli` + `irm https://claude.ai/install.ps1 \| iex` num PowerShell à parte. `prmake-skills.sh install`: executor por padrão; `PRMAKE_AGENT=0` pula (dica de sempre); `=1` igual a antes (baixa/registra/liga/doctor, mesmo código de saída); sem a variável e executor registrado = "nada refeito"; oferta do GitHub só com /dev/tty e GitHub vazio (`POST GitHub/connection/check`), com confirmação, `prmake-agent github connect` (gh logado → token direto para a API; deslogado → `gh auth login --web` não interativo, código no terminal); `PRMAKE_GITHUB=0` pula; dica do login do Claude Code (`claude auth status`). `repos path`: fora do mapa → `repos ensure` do executor (motivo do erro na 1ª linha; 3/4 repassados; executor antigo/`PRMAKE_MANAGED_REPOS=0` = erro de sempre); gerenciado cuja pasta sumiu → clona de novo; busca nunca varre `~/.prmake/repos` nem usa os gerenciados como raiz; gerenciado fica enquanto a pasta existir e sai quando a busca acha o clone da pessoa; `repos clone/fetch`; `repos`/`summary`/doctor mostram os gerenciados (+ gh). `prmake-plan.sh` (pasta=CLONANDO) e `revamp-repos.sh where` entendem o 4 |
| F1 — front | ✅ | Meus executores → Repositórios: origem "meu clone (busca/fixado/variável)" × "gerenciado pelo executor", último fetch e erro; na máquina do executor (canal local `repos`): clonar agora (sugestões + nome livre), atualizar (fetch) o gerenciado, escolher entre dois clones (sem terminal), lista se atualiza enquanto clona; executor antigo / permissão de rede local explicados. Texto da instalação, Primeiros passos (Claude Code, skills, executor, "não precisa clonar") e Skills do Claude com o comando único |
| Q1 — unidade | ✅ | prform 777 (ManagedRepos0110Tests + catálogo 59) · executor 124 (22 novos com remote git bare local: clone parcial/promisor, mapa da pessoa vence, ambíguo, fora das regras, adoção, sem Owner, segundo plano, fetch ff-only e pulado se recente, adiantados, ordem da credencial sem `--global`, helper só github/https, pasta de trabalho inalterada, report, canal local list/clone/fetch/choose) · LocalChannel0108Tests na coleção "env" com `PRMAKE_AGENT_HOME` temporário (o log real não é mais tocado) · SkillTests 139 (16 novos, PRMake e executor falsos, pty para a oferta do GitHub) · specs do front 16 (4 novas) · `ng build --configuration development` ok |
| Q2 — e2e | ✅ | `.t0110/`: Postgres 18 isolado (55410) + auth falso + API; migração no banco novo (chave vazia), valor do admin preservado no up, down com valor não tira, down vazio tira, up 2x; `repositories` com api-key e com a credencial do executor (padrões do BranchStrategy semeado), `git-credential` 403 com api-key e 404 sem GitHub; executor 1.12.0 publicado (single-file, sem aviso de trimming novo) em HOME/PRMAKE_HOME/PRMAKE_AGENT_HOME temporários: register, `repos ensure` (clone começa num processo à parte e o erro "sem Owner" volta para quem espera), nome inválido recusado, `git-credential` sem token = nada, `repos path` das skills chamando o executor real |

## Decisões

- Credencial do clone por **credential helper do próprio executor** (no lugar de askpass): vale para o comando (`-c`) e, quando o
  git da pessoa não alcança, fica na config **local** do clone gerenciado — o clone parcial baixa arquivos depois (worktree,
  `log -p`) e precisaria da credencial de novo. O token nunca vai para disco nem para log; a cada uso o helper pega do gh ou da API.
- O que falta no mapa é clonado quando o `repos path` não acha (é o ponto em que um trabalho "precisa" do repositório) — a fila
  não sabe de antemão o repositório do card. Clone longo não prende a sessão do Claude: segue em processo à parte e o
  `repos path` devolve 4 ("clonando, tente de novo").
- Só clona o que casa com `BranchStrategy.repositories` (ou está nos adiantados): nada de repositório arbitrário.
- `install` sem `PRMAKE_AGENT` não mexe em executor já registrado (nem reinicia o serviço); `PRMAKE_AGENT=1` continua refazendo como antes.
- O doctor só mostra o gh quando existe (sem gh nada falta — não vira "problema" no diagnóstico de quem não tem).

## Pendências (fora do código)

- Primeiro uso real numa máquina sem clones (executor 1.12.0 pela autoatualização): clone de um repositório da electradv pelo
  gh/git da pessoa e, sem eles, pelo token da integração — não testável aqui sem tocar o gh/git reais.
- `ManagedRepositoriesPrefetch` está vazia: o admin escolhe (Configurações → Executor) quais repositórios clonar adiantado.
- O Windows (install.ps1 com Claude Code/gh e o helper com caminho `C:/…`) não foi executado aqui.

## Log

- 2026-11-29 — feature implementada e testada (unidade + SkillTests + e2e local + telas). PRs abertos e mesclados (back e front juntos).
