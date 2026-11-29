# Status 0111

- Branch: `feature/0111` (prform.api-0111 e prform-app-0111), a partir de origin/master (depois da 0108, 0109 e 0110).
- Executor: **1.13.0** (pedido `ai-generate`).
- Migrações: `AiGenerations0111` (ExecutionPlanContext — tabela `execution.AiGenerations`) e `SeedAiRunner0111` (DefaultContext, só
  dados; snapshot sem mudança).
- Merge: autorizado previamente pelo usuário (back e front juntos).

| Fase | Estado | Notas |
|---|---|---|
| B1 — fila | ✅ | kind `ai-generate` (source `ai`), `AiGeneration` (prompt solto no fim, texto até 400 mil caracteres), pista base com gate 1.13.0 (`SupportsAiGenerate`), claim com o prompt, finish com `resultText` só do executor que pegou, falha sem retentativa (limite da conta: a máquina espera, a geração falha), cancelar/terminar/cancelar pela tela de máquinas solta o prompt, `RetryAsync` recusa (refazer na tela), `SideKinds`/contagem da pista base no repositório |
| B2 — Solvace.AI | ✅ | `AIRunner` (auto/provider/executor, `Decide` puro), `AIRunnerResolver` (não lança; com chave no automático nem consulta o executor), `RoutedAIService` = `IAIService`; `PluginAIService` = `IProviderAIService`; `IAIExecutorRunner`; `AIGenerateResponse.ErrorCode` |
| B3 — host | ✅ | `ExecutorAIRunner` (consulta a cada 0,4→1,5 s, `AiExecutorTimeoutSeconds` 30–280, cancela no tempo esgotado e quando a tela desiste), `AI/generate` → 409 com `code`, `GET AI/runner`, claim com `AiExecutorModel/Effort`, consumo com provedor `Executor (Claude Code)` e custo nulo, Base admin (guia/aprender/chat) e Pergunte pelo provedor injetam `IProviderAIService`, `ask/status` vai ao executor sem chave |
| B4 — configuração | ✅ | `AiRunner` (campo pessoal opcional, padrão `auto`, acrescentado ao `PersonalFields` existente) + `AiExecutorModel`/`AiExecutorEffort`/`AiExecutorTimeoutSeconds` (sonnet, low, 180); catálogo 0086 (lista de escolha em Minhas integrações) |
| E1 — executor | ✅ | 1.12.0 → 1.13.0: `IsAiGenerate`, `AiGenerateArgs` (`--tools ""`, `--strict-mcp-config`, `--setting-sources project`, perfil sem hooks, `--disable-slash-commands`, `--system-prompt`), prompt pela entrada padrão em UTF-8 (sem positional), pasta neutra, `ENABLE_TOOL_SEARCH=false`, `resultText` (sem texto = falha), tempo máximo 5 min, conta na pista base |
| F1 — Primeiros passos / Minhas integrações | ✅ | 2 obrigatórias (Azure DevOps, executor com o essencial do doctor) + "Quando precisar" (GitHub com @login/caminho, IA da tela pelo `AI/runner`, Teams, Meus acessos) com "Configurar agora"; versão 2 do guia; Minhas integrações em modo focado (`only`, `reason`, `closeWhenConfigured`, alternativa do executor) e a linha "IA da tela hoje" |
| F2 — configurar agora | ✅ | interceptor: ação com 403 de integração → passo a passo focado → repete 1 vez; 409 `AI_EXECUTOR_*` → diálogo (Meus executores / chave / Tentar de novo); GET e recusa = aviso de antes (1 min sem nova oferta); "Pedir aprovação" sem Teams abre o passo a passo e segue; pendência com "Meus acessos" → botão; consumo com selo "executor"; rótulos dos pedidos em Meus executores |
| Q1 — unidade | ✅ | prform 804 (AiRunner0111Tests: roteamento × chave × executor, recusa sem executor, sempre o usuário da requisição, fora de requisição = provedor, anexos; catálogo 62) · executionplans 490 (AiGenerate0111Tests: máquina de quem pediu, nunca a de outra pessoa, sem executor online = recusa sem pedido, executor antigo espera "atualizando", não espera a análise, texto/prompt, sem texto = falha, falha não volta à fila, texto de outro executor ignorado, cancelar) · executor 128 (AiGenerate0111Tests) · governance 86 · knowledge 244 · specs do front 20 (configure-now.logic, setup-steps.logic + setup-profile) · `ng build --configuration development` ok |
| Q2 — e2e | ✅ | `.t0111/`: Postgres 18 isolado (55411), auth falso, API (5111), migração `SeedAiRunner0111` down/up 2x (acrescenta `AiRunner` ao `PersonalFields` do admin e volta), executor 1.13.0 em HOME/PRMAKE_HOME/PRMAKE_AGENT_HOME temporários (porta local 47711) com claude FALSO: `scenarios.py` A–F 0 falhas (sem chave → executor em ~2 s com prompt de 78 mil caracteres pela entrada padrão, sem ferramentas/MCP, sonnet/low, consumo "Executor (Claude Code)" sem custo; Bia sem executor → 403 de sempre e nunca a máquina do Alex; executor escolhido sem ter → 409 claro; pausado → 409; com chave → provedor e nada na fila; escolheu executor com chave → executor; espera de 30 s → 409 TIMEOUT e o executor encerra o Claude); Chrome headless (`e2e/ui.mjs`, `shots/`): guia com 2 obrigatórias e "Quando precisar", Teams configurado na hora fecha sozinho, IA indisponível → "Tentar de novo" continua pelo executor, IA sem chave abre a IA com a alternativa do executor, salvar a chave fecha e repete a ação. 1 chamada real (Claude Code 2.1.289, sonnet/low, `--no-session-persistence`, sem PRMAKE_*): prompt pela entrada padrão, `tools=[]`, `mcp=[]`, 1 turno |

## Pendências (fora do código)

- O executor 1.13.0 se autoatualiza nas máquinas depois do deploy; até lá, quem não tem chave e pede uma ação de IA espera
  "precisa da versão 1.13.0" e, passada a espera máxima, recebe a mensagem de tempo esgotado.
- Primeira ação de IA real pelo executor de alguém em produção (tempo com o relay de verdade: o executor é acordado pelo relay).

## Log

- 2026-11-29 — feature implementada e testada (unidade + e2e local + telas). PRs abertos e mesclados (back e front juntos).
