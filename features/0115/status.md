# 0115 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `ExecutionCodeRef.FromConversation` + migração `CodeRefConversation0115`; promover/apagar fotografias do card; `DeleteFilesUpToAsync`; `EpicRepository.PurgeAsync` (transação com a estratégia de retry) |
| B2 | ✅ | `IGitHubService.GetFileAsync`/`SearchCodeAsync` (REST, commit da branch, cp1252→latin-1), `GitHubCodeMcpTools` (`prmake_github_search`/`_file`/`_code_ref`), `ActingTools`, guarda aceita PUT/PATCH `card/{card}/code-refs` do próprio caso, PUT pelo token do caso = da conversa; `prmake-plan.sh coderef` do especialista grava pelo card |
| B3 | ✅ | `CaseChatApplication.ReplyAsync` recusa citação sem fotografia (`CodeCitations.Check`); `CodeCitationGate` promove as refs citadas por item/plano/análise |
| B4 | ✅ | `/clear` apaga arquivos + fotografias da conversa; `DELETE Epics/{n}` (admin/management; 409 com item rodando/na fila; especialista 403; `epicsUpdated` action `deleted`) |
| B5 | ✅ | `DeskPersona` (management: GitHub do PRMake, ER primeiro), prompts do especialista (CodeRule), skills especialista-do-caso / de-gestao / do-prmake |
| F1 | ✅ | front `dbdef21`: "Excluir épico" no menu de status (digitar E<n>), texto do `/clear`, citação sem fotografia como código simples (sem popover, fora do Tab) |
| Q1 | ✅ | executionplans 526 · prform 842 · SkillTests standards 21 · front: specs de code-ref/case-chat/epics (101/102 — a falha `re-item-popover.component.spec.ts:100` é anterior, arquivo não mexido) · `ng build` ok |
| Q2 | ✅ | `.t0115/` (banco `cime0115` no `cime-pg-0112`, API 5115, auth falso 55915, GitHub falso 55916, front 4215). `e2e.py` 31/31: recusa da resposta, busca/arquivo/fotografia pelo GitHub com o token da integração (presa ao commit, foco ± 30), resposta passa com a fotografia, PUT do script no próprio caso (outro card 403), item promove a ref, arquivo da conversa, `/clear` apaga arquivos/conteúdo e só deixa a ref do item, excluir épico (especialista 403, user 403, item rodando 409, gestão exclui, nada sobra). `e2e/ui.mjs` 11/11 (Chrome headless): citação sem fotografia sem link/popover, com fotografia abre o popover, Excluir épico com confirmação e saída do épico |

## Achados no caminho
- O especialista NÃO conseguia gravar fotografia pelo `prmake-plan.sh coderef`: o guarda do caso negava todo REST de escrita fora da conversa (corrigido: PUT/PATCH do próprio caso).
- Octokit com `ApiBaseUrl` próprio usa o prefixo `/api/v3/` (GitHub Enterprise) — só afeta o GitHub falso do e2e.

## Pendências
- Ver uma conversa real do especialista de gestão (perfil management) lendo código pelo GitHub e citando com fotografia.
- Mensagens antigas (antes da 0115) continuam com citações sem fotografia — agora aparecem como código simples.

## Log
- 2026-12-01: spec + plano (conversa do E1092: código citado sem fotografia).
- 2026-12-01: B1–B5, F1, Q1, Q2.
