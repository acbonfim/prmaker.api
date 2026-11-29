# Plano 0111 — Primeiros passos só com o necessário + IA da tela pelo executor

Branches `feature/0111` em `prform.api-0111` (back, executor) e `prform-app-0111` (front), a partir da origin/master (depois da 0108,
0109 e 0110).

## Decisões

- **Um provedor "executor" na mesma abstração de IA**: `IAIService` passa a ser o `RoutedAIService` (módulo Solvace.AI), que decide por
  pessoa entre o provedor (o `PluginAIService` de sempre, agora também `IProviderAIService`) e o executor (`IAIExecutorRunner`, do host).
  Nenhuma chamada de IA da tela mudou (AI/generate, promoção…). As ações administrativas da Base (guia, aprender, chat de seção) e o
  Pergunte pelo provedor injetam `IProviderAIService` — continuam no provedor.
- **Modo** `AiRunner` no "AI Configurations" (campo pessoal opcional, padrão global `auto`): `auto` = com a chave do provedor escolhido,
  provedor (quem já tinha tudo configurado não muda nada; nem o executor é consultado); sem chave e com executor, executor; sem os dois,
  provedor (o 403 de integração pessoal de sempre). `provider` / `executor` fixam. "AI Configurations" nunca preenchido também cai no
  executor quando a pessoa tem um. Fora de uma requisição autenticada: sempre provedor.
- **Pedido próprio na fila**: kind `ai-generate`, entidade `execution.AiGenerations` (prompt até o fim do pedido, texto da resposta),
  card = `AI-<12 hex>`, **pista das perguntas da Base** (2 por máquina, fora do limite das análises, alguém espera na tela), executor ≥
  **1.13.0**. Dono do pedido = quem pediu: só os executores dele pegam (card 78723 — nunca outra máquina). Sem executor online/ativo →
  409 `AI_EXECUTOR_UNAVAILABLE` com o motivo ("ligue o executor ou configure uma chave"), sem cair na chave de ninguém.
- **Claude enxuto, sem MCP nem token**: o texto volta no fim do pedido (`resultText` do finish, só o do executor que pegou). Prompt pela
  **entrada padrão** (os diffs do PR não cabem na linha de comando do Windows); `--tools ""`, `--strict-mcp-config` (sem `--mcp-config`),
  `--setting-sources project` + perfil sem hooks, `--disable-slash-commands`, `--system-prompt` curto, `ENABLE_TOOL_SEARCH=false`, pasta
  neutra, `--model`/`--effort` da "Skills Configurations" (`AiExecutorModel`=sonnet, `AiExecutorEffort`=low).
- **Síncrono para a tela, com espera máxima**: a requisição consulta o banco (o fim chega por qualquer instância) até
  `AiExecutorTimeoutSeconds` (padrão 180, 30–280; o Cloud Run corta em 300). Passou → cancela o pedido (o executor encerra o Claude no
  próximo sinal de vida) e responde 409 `AI_EXECUTOR_TIMEOUT` com mensagem clara. A tela fechou → cancela também. Falha não volta para a
  fila (alguém está esperando); limite da conta → a máquina espera, a geração falha já.
- **Consumo**: `AiUsageRecords` com provedor `Executor (Claude Code)`, modelo e tokens, custo nulo (assinatura, não API); "Meu consumo de
  IA" mostra a origem "executor".
- **Pergunte**: sem chave e com a IA da tela pelo executor, `ask/status` responde `runner = executor` (o pedido `base-ask` da 0102).
- **Primeiros passos**: obrigatório só o PAT do Azure DevOps (e integração desconhecida que o admin marcou obrigatória) + o executor
  pronto (Claude Code, login, skills, api-key — o resto do doctor é aviso). GitHub (3 caminhos), IA da tela, Teams e Meus acessos em
  "Quando precisar", com o motivo e "Configurar agora". `SETUP_GUIDE_VERSION` 2: abre de novo só para quem não está pronto.
- **Na hora do uso** ("configurar agora"): numa ação (POST/PUT/PATCH/DELETE) com 403 `PERSONAL_INTEGRATION_REQUIRED` o interceptor abre
  Minhas integrações só com a integração que falta (guia aberto, aviso "para X, configure Y") e, salva, **repete a requisição uma vez**;
  IA sem chave mostra também a alternativa do executor e fecha quando a IA da tela fica pronta. 409 `AI_EXECUTOR_*` → diálogo (Meus
  executores / Configurar uma chave / Tentar de novo). Leituras e recusas: o aviso de antes (recusou → não oferece de novo por 1 min).
  "Pedir aprovação" sem Teams: botão ativo, abre o passo a passo e segue com o pedido. Pendência de senha de banco/ambiente na
  sub-tarefa ("Meus acessos" no texto da skill) → botão "Abrir Meus acessos".

## Fases

| Fase | O que | Depende |
|---|---|---|
| B1 | Fila: kind `ai-generate` (pista base, gate 1.13.0, claim com o prompt, finish com `resultText`, falha sem retentativa, cancelar/terminar solta o prompt), `AiGeneration` + migração `AiGenerations0111` (ExecutionPlanContext), disponibilidade do executor | — |
| B2 | Solvace.AI: `AIRunner` (modo e decisão), `AIRunnerResolver`, `RoutedAIService`, `IProviderAIService`, `IAIExecutorRunner`, `ErrorCode` na resposta | — |
| B3 | Host: `ExecutorAIRunner` (pedido + espera com tempo máximo + cancelamento), `AI/generate` 409 com código, `GET AI/runner`, claim com modelo/esforço, consumo sem custo, Base admin no provedor, `ask/status` | B1, B2 |
| B4 | Configuração: migração `SeedAiRunner0111` (AiRunner pessoal em AI Configurations + AiExecutorModel/Effort/TimeoutSeconds em Skills) + catálogo 0086 | — |
| E1 | Executor 1.13.0: `ai-generate` na pista base, prompt pela entrada padrão (UTF-8), sem ferramentas/MCP, `resultText`, tempo máximo 5 min | B1 |
| F1 | Front: Primeiros passos (2 obrigatórias + Quando precisar), `AiRunnerService`, Minhas integrações (modo focado, IA da tela hoje) | B3 |
| F2 | Front: configurar agora (interceptor com repetição, `ConfigureNowService`, diálogo da IA pelo executor), Teams, Meus acessos na pendência, consumo com origem executor, rótulos dos pedidos | F1 |
| Q1 | Unidade: executionplans (AiGenerate0111Tests), prform (AiRunner0111Tests + catálogo), executor (AiGenerate0111Tests), specs do front | todas |
| Q2 | e2e `.t0111/`: Postgres 18 isolado, migração 2x, API + executor 1.13.0 em HOME temporário com claude FALSO; Chrome headless; 1 chamada real de verificação | Q1 |
