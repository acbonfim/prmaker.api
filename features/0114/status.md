# 0114 — status

| Fase | Status | Notas |
|---|---|---|
| B1–B4 | ✅ | domínio, migração `WorkItemRecurrence0114` (ExecutionPlanContext), REST, tique, MCP, skills |
| F1 | ✅ | criar recorrente (à mão e Ferramentas), status laranja "Recorrente · próxima …", histórico de execuções (próxima com "Cancelar esta execução" e "Encerrar recorrência", em andamento, terminadas com o resultado de cada sub-tarefa), "Executar agora" sem mexer na próxima |
| Q1 — unidade | ✅ | executionplans 511 (WorkRecurrence0114Tests 22) · prform 822 · governance 96 · knowledge 244 · front work-items/specialist-tools 149 |
| Q2 — e2e | ✅ | `.t0114/` (banco `cime0114` no `cime-pg-0112`, API 5114, auth falso 55914, front 4214). `e2e.py` 30/30: criar recorrente, 409 sem runNow, agendamento comum recusado, < 5 min recusado, tique → execução 1 → histórico → recorrente, execução 2 com sub-tarefas limpas, ocorrência pulada com a anterior rodando, falha mantém a recorrência, executar agora mantém a próxima, cancelar a próxima, encerrar, Ferramenta recorrente, MCP recusa fora do épico / cria no épico / history / skip-next / stop. `e2e/ui.mjs` 12/12 + `e2e/tools.mjs` (Chrome headless, prints em `shots/`): laranja na lista, histórico, cancelar a próxima, celular sem rolagem lateral, encerrar, criar à mão com "Todo dia útil", Ferramentas com "A cada hora" ("Criar e iniciar" desabilitado). Migração down/up ok. Achado corrigido: "tirar agendamento" comum apagava a próxima execução do recorrente |

## Pendências
- Ver a primeira recorrência real em produção (tique depende de executor ligado, como na 0103).
- Conversa real do especialista de gestão criando item recorrente (no harness não há Claude de verdade).
