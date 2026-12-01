# 0113 — status

| Parte | O que | PRs | Situação |
|---|---|---|---|
| Hotfix | Chamado do Claude esperando o chamado ganha "Marcar como resolvido" | front #169 | mesclado 2026-12-01 |
| 1 | Nenhum beco sem saída: chamado único, pular com substituta, falha (Tentar de novo/Pular), PR fechado sem merge, "Já resolvi" pelo `waitingOn`, menu do chamado na lista | back #261 · front #170 | mesclado 2026-12-01 |
| 2 | Fluxos conhecidos (Bug, US, RCA) na Governança → Ações inteligentes → Fluxos; `prmake_flows`, `prmake_gov_flow_save/reset`, `prmake_plan_flow`; plano com `FlowKey`; "onde estou no fluxo" na sessão do item | back + front `feature/0113-fluxos` | este PR |
| 3 | US/RCA: etapa "Especificar a US", `when.rca` no fechamento do RCA, `rca-pdf` na US, `abrir-chamado` da pessoa; skills seguem o fluxo e os desvios | junto da parte 2 | este PR |

## Notas de handoff
- O padrão dos fluxos está em `Solvace.Governance/.../Flows/KnownFlows.cs`; a personalização fica em
  `governance.GovernanceFlows` (histórico, voltar ao padrão). Mudou o fluxo de verdade no código/skill? Mude o padrão também.
- Etapa do fluxo casa a etapa do plano pela chave (`chamado-*` = prefixo). `pedido-*` (pedidos na conversa) não contam como
  "fora do fluxo".
- Ainda não feito: US com **um item de trabalho por entrega** gerado pelo servidor (hoje é a orientação do fluxo e da
  skill `analisar-us`; o plano continua 1 plano ↔ 1 item espelho). Requirement Type da US não chega ao contexto (RCA pelo
  título `[RCA]`).

## Harness
`prform.api-0113/.t0113` (não versionado): banco `cime0113` no container `cime-pg-0112` (55412), API 5113
(`startapi.sh`, `startapi.sh migrate`), front em 4213 (`serve.py`, dist apontando para a 5113), `scenario.py` (API + MCP,
card 90113) e `e2e/ui.mjs` (Chrome headless). Resultado: 10/10 da API e 16/16 da tela.

## Log
- 2026-12-01: revisão dos fluxos (3 agentes: Bug, US/RCA, esperas sem saída) → hotfix #169, parte 1 (#261/#170), partes 2+3.
