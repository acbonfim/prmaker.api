# 0117 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `CardHandling` (+ `CardHandlingOrigin`, `CardHandlingRules`), `ExecutionSuggestion.PlanId` opcional + tipo `closing`, `CardSituation.BuildFromItems`, `CardHandlingResponse`/`CardHandlingText`, migração `CardHandling0117` (Down apaga as sugestões sem plano antes) |
| B2 | ✅ | `ExecutionPlanApplication.Handling`: `GetHandlingAsync`, `StartHandlingAsync`, `OnWorkItemChangedAsync` (gancho no `WorkItemApplication.NotifyAsync`, menos activity/related/request), leitura preguiçosa nas sugestões (10 min por card), sugestões do começo (mesmas do plano de análise, refatoradas), horas por item (`log-hours:item-n`), fechamento (`closing`, só Bug com pendência no DevOps), situação/auto-post/publicar sem plano pelo `CardHandlings`; o 1º plano do card reaproveita o comentário da situação |
| B3 | ✅ | REST `GET card/{c}/handling`, `POST card/{c}/handling/start`; MCP `prmake_handling` (leitura) e `prmake_handling_start` (ActingTools); `IExecutionCardDevOps.GetClosingPendenciesAsync`; `CardHandlingClosing` (ferramenta + executar); migração `SeedHandlingClosing0117` (`fechamento-tratamento`); `prmake-plan.sh handling` e `save-pr-text` sem plano |
| B4 | ✅ | Skills: especialista-do-caso (regra 12b), executar-item-de-trabalho (`research scope=handling`, `pr-text source=handling`, contexto do tratamento no rootcause/summary, classify vazio = pela evidência), gerar-prmake (`## Tratamento do card` no `{context}`), analisar-bug (card já tratado pelos itens); fluxo `bug-tratamento-pelos-itens` |
| F1 | ✅ | `isHandlingItem`/`cardHandledByItems`; "Analisar bug" e o aviso somem com item de tratamento ("Em tratamento pelos itens"); aba Execução sem plano explica e não oferece a análise; ícone da sugestão `closing` |
| Q1 | ✅ | executionplans 574 (+26) · governance 118 · knowledge 244 · prform 853 (+2) · front 41/41 (analysis-overview, work-task-resolve, card-assistant, card-situation service) · `ng build` ok. `card-situation.component.spec.ts` já quebrado na master (HomeCard sem `updatedAt`/`workItems`) — fora desta rodada |
| Q2 | ✅ | `.t0117/` (banco `cime0117` no `cime-pg-0112`, API 5117). `e2e.py` 21/21: registro no 1º item, contexto (REST/MCP), sugestão sem plano no banco, situação pelos itens (chamado por abrir → chamado anexado), auto-post do card sem plano, horas do item concluído, começo manual (MCP), épico recusado, sugestão de fechamento monta o `fechamento-tratamento` (6 sub-tarefas) e não roda duas vezes. Migração Down/Up ok |

## Log
- 2026-12-02: spec, plano, B1–B4, F1, Q1, Q2.
