# 0135 — Plano

| Fase | O quê | Quem |
|---|---|---|
| B1 | `UsageSession.LastInputAt` (última interação real, enviada pela aba no lote); `last-seen`, sessões e "Por usuário" usam ela; usuários ativos/mapa de calor só com interação real (tela, clique, ação) | agente |
| B2 | Uso por fora: `prform.ExternalUsage` (hora × pessoa × canal × tipo de chave × área), `ExternalUsageMiddleware` classifica (chave de sessão/antiga + navegador = tela; o resto = executor, mcp, skills, api), `ExternalUsageMeter` soma em memória e grava 1×/min (upsert em lote), retenção 180 dias; `GET Usage/external`, `external` no detalhe do usuário, `lastExternalAt/Channel` no `last-seen` | agente |
| F1 | Presença: estado efetivo (sem interação há 5 min = ausente, mesmo "executando"); "Online agora" e "Só online" só com interação real; interceptor: chamada sem interação nos 15 s anteriores não marca "executando" nem vira ação/leitura lenta (erros seguem) | agente |
| F2 | Abas "Em tela" × "Por fora" na Análise de uso e no diálogo do usuário; "Por fora: Executor há 5 min" no cartão | agente |
| Q1 | Testes (classificação, área, soma/gravação, LastInputAt; estado efetivo e interceptor) + e2e local (tela não entra; script/executor/MCP nos canais; último acesso = interação real) + telas | Claude |

Canais: `executor` (chave do executor/tarefa/especialista/Base, ou `X-Execution-Client: agent`), `mcp` (`/mcp` ou login do
Claude Code), `skills` (`X-Execution-Client: skill`), `api` (chave pessoal/scripts). Área = controller + trecho sem ids
(`ExecutionPlan/logs`) ou `mcp:<ferramenta|método>`.
