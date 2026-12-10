# 0124 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `PublishDraftAsync` + `POST ExecutionQueue/{id}/draft` (`ExecutionDraftRequest`); token da pessoa recusado (só a credencial do executor) |
| B2 | ✅ | Esperas: item concluído/cancelado/desfeito e card Closed/Done/Removed… fora (o aviso que estava no feed é resolvido); PRs: status ao vivo obrigatório (antes, sem GitHub, valia o "OPEN" velho do banco — PR mesclado ia para o feed), autores por tarefa, nome de quem abriu; consumo; conector ligado age; migração `Mako0124` |
| B3 | ✅ | Executor 1.18.0 (`ReplyDraft`, `SendDraftsAsync`); formato conferido com `claude -p --include-partial-messages` real (input_json_delta) |
| B4 | ✅ | `agenda.sh` + `agenda_dump.js` + `agenda_expand.py` + `agenda.ps1`; `mail.sh` + `mail_mac.js` + `mail.ps1`; SKILL.md com "Como você funciona" (a resposta "rodo no servidor / OAuth do conector" era inventada) |
| F1 | ✅ | `app-case-live` (keyframes `live-*` globais, conferidos no bundle otimizado) |
| F2 | ✅ | `cardRef` no markdown (`#card/N`), `CodeRefHostDirective.openCard` → `openDevOpsCardDialog` |
| F3 | ✅ | `open-mako.ts` (painel que cresce do botão), `MakoPageComponent` com `embedded`; `GovMakoComponent`; placeholder "Fale com o Mako…" |
| Q1 | ✅ | Unidade: executionplans 675, prform 992, executor 197, skills `test_mako_agenda_0124` 6; front 100 (case-chat, mako, markdown). e2e: `e2e.py` 45/45 (o da 0123, agora com GitHub falso: só o PR aberto, aprovar pelo GitHub) + `e2e_0124.py` 15/15 + `e2e/ui_0124.mjs` 18/18 (prints em `.t0124/shots/`) |

## Log
- 2026-12-10: pedido ("digitando" + 7 ajustes do Mako, depois PRs antigos/fechados, autor no compacto, de quem receber PRs, Outlook/e-mail nativo).
- 2026-12-10: B1–B4, F1–F3, Q1.
- E-mail nativo: macOS pelo app Mail (conta Exchange em Contas de Internet); Windows pelo Outlook clássico (o app "Email e Calendário" foi descontinuado e o novo Outlook não tem API local); iOS não dá (sem executor e sem API do Mail). Caminho único para todos = Microsoft Graph, que depende do consentimento do admin do Entra.
- Pendente (fora do código): primeira resposta real com o executor 1.18.0 (o "digitando" de verdade); a pessoa adicionar a conta da empresa no app Mail do Mac.
