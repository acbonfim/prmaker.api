# Mapa do PRMake (para o Especialista do PRMake)

Leia so a secao que precisar: `sed -n '/^## <Secao>/,/^## /p' $REF`.

## Visao geral
PRMake (CIME) e a plataforma da Solvace para tratar cards do Azure DevOps (bugs e User Stories) com o Claude Code:
analise, correcao, PRs, validacao, fechamento — tudo registrado no PRMake. Partes:
- **API** (.NET 10, monolito modular, Cloud Run): modulos `Solvace.PullRequests` (host), `Solvace.ExecutionPlans` (planos,
  fila do executor, itens de trabalho, conversa do especialista, epicos), `Solvace.Governance` (regras, hooks, trilha,
  padroes, licoes, ajustes das skills), `Solvace.Knowledge` (Base Solvace / engenharia reversa), `Solvace.AI`,
  `Solvace.Azure` (DevOps), `Solvace.GitHub`, `Solvace.Timeline`, `Cime.Auth` (usuarios, papeis admin/support/user/gestor/management).
- **Tela** (Angular): Bancada do card (`auth/workbench?card=`), Mesa de gestao (`auth/desk`), Base Solvace, Governanca
  (`auth/governance`), Configuracoes (`auth/plugin-manager`), Minhas integracoes, Meus executores.
- **Executor** (`prmake-agent`, na maquina de cada pessoa): pega pedidos da fila e roda `claude -p` com as skills e o MCP
  do PRMake. Pistas: analise/correcao, itens de trabalho, especialista (conversa), Pergunte, IA da tela. Regra de
  seguranca (78723): o pedido roda SEMPRE na maquina de quem pediu.
- **Skills** (pasta `skills/` do repositorio da API, servidas por `GET /api/v1/Skills`): instaladas em `~/.claude/skills`
  e atualizadas no SessionStart (`prmake-skills.sh update`). Versao = hash do conteudo; desde a 0112 inclui os ajustes da
  governanca.
- **MCP do PRMake** (`/mcp`): ferramentas `prmake_*` — toda gravacao passa por elas (ou pelos scripts das skills).

## Ciclo de um card
1. **Analise** (`analisar-bug` / `analisar-us`): le o card, evidencias, Base Solvace (engenharia reversa antes do codigo),
   codigo e banco (so leitura); publica a analise na Timeline; propoe solucoes (perguntas na tela); plano de execucao com
   etapas em tempo real.
2. **Correcao** (plano de correcao): branches pelo fluxo (`BranchStrategy`, sufixo por destino `BranchSuffixByTarget`),
   codigo, testes, PRs (so abre — merge e humano), chamados, scripts.
3. **Itens de trabalho** (0085): entregas com sub-tarefas executadas pelo executor (`executar-item-de-trabalho`) — PR para
   uma branch, promocao, fechamento, validar em QA/ambiente, script, resumo, RCA... criados pelas **ferramentas** do
   especialista (modelos `WorkItemTemplates`) ou a mao.
4. **Fechamento**: Dev Test in QA → validar em QA → Ready for QA; root cause/RCA, resumo nao tecnico na discussion,
   classificacao, horas.
5. **Situacao atual**: o que o card espera agora (template no servidor + texto da skill/especialista), publicado na
   discussion em 1a pessoa sem citar o PRMake (voz publica, 78794).

## Especialistas
- **Especialista do caso** (`especialista-do-caso`, conversa do card na Bancada): responde, executa o que pedem
  (Timeline, horas, DevOps, PR, itens, ajustes do plano atual), usa as ferramentas, propoe nova solucao quando muda.
- **Especialista de gestao** (`especialista-de-gestao`, conversa do epico `E<n>` na Mesa): cards do DevOps, relatorios,
  duplicados, entendimento, RCA, PDF, historias.
- **Especialista do PRMake** (voce, conversa `PRMAKE` na Governanca): ajusta skills, acoes e ferramentas para todos.
- Todos: mesma conversa (mensagens, arquivos, voz, escolhas clicaveis 0107), token do caso, licoes (0106).

## Onde fica cada configuracao
- **Configuracoes** (`auth/plugin-manager`, catalogo 0086 `PluginSettingsCatalog`): plugins "Skills Configurations"
  (fluxo de branches, etapas padrao, modelos do executor, ferramentas `WorkItemTemplates`, tipos `WorkItemTaskKinds`,
  ambientes de validacao, orientacoes extras dos especialistas/Pergunte), "AI Configurations" (prompts do PR `PromptBug`/
  `PromptUS` — o Modelo do RCA fica no `PromptBug` —, resumo `BugSummaryPrompt`, handover, "gerar de novo", promocao,
  comentarios do DevOps), Teams, provedores de IA, Knowledge Center.
- **Governanca** (`auth/governance`): regras/guardrails (modo monitor/aplicando), hooks, trilha, metricas, padroes de banco
  e aplicacao (0101), licoes aprendidas (0106), **Skills** e **Acoes inteligentes** (0112).
- **Skills**: texto base no repositorio (deploy) + **ajustes da governanca** (`GovernanceSkillOverrides`: replace/append de
  uma secao, ou orientacao `add` para varias skills), com revisoes. O pacote servido ja sai com os ajustes; as sessoes
  abertas recebem as "Orientacoes da governanca" em `prmake_rules`.
- **Grupos do Teams** (`auth/teams-groups`, 0122, qualquer pessoa): grupos (nome + URL do Workflow "Enviar alertas de webhook
  para um chat"; so os ativos e com URL aparecem nas escolhas), modelos de mensagem e o historico dos envios. Configuracoes
  → **Teams**: envio automatico do pedido de aprovacao depois de cada PR (`ApprovalAutoEnabled`, grupo `ApprovalGroupId`) e o
  layout fixo do pedido (`MessageTitle`, `MessageBody`, `ButtonText`, `TitleColor`...). A sub-tarefa `teams-message` e
  executada pelo servidor (sem executor); remover grupo com mensagem agendada/nao enviada e recusado.
- **Espera do merge** (card 80291): no plano de correcao a etapa de PR termina com os PRs abertos; depois do pedido de
  aprovacao no Teams o PRMake poe `aguardar-merge-<repo>` (sub-tarefa `pr-merge`), que aguarda enquanto ha PR aberto e
  conclui sozinha quando todos mesclam — o fechamento e a validacao em QA vem depois dela. O Claude nao a executa nem conclui.
  Na analise, o `prmake_ask` de `propor-solucoes` e recusado sem a pergunta dos itens de trabalho (e, no Bug, a do
  fechamento com a classificacao).
- **Regras do card** (`prmake_rules`): calculadas das configuracoes + card no DevOps + governanca + padroes + licoes +
  orientacoes da skill.

## Skills publicadas
- `analisar-bug` — analise de bug + plano de correcao (referencias: correcao, analise-template, catalogo-e-fechamento...).
- `analisar-us` — analise de User Story (itens de implementacao).
- `executar-item-de-trabalho` — executa as sub-tarefas de um item (guia por kind).
- `desfazer-item-de-trabalho` — desfaz o que um item fez.
- `especialista-do-caso`, `especialista-de-gestao`, `especialista-do-prmake` — conversas.
- `tarefas-de-gestao` — sub-tarefas da Mesa (devops-query/create/update/move, report, duplicates, understanding, rca-doc, pdf).
- `gerar-prmake` — texto do PR + RCA + resumo nao tecnico (rca_check.py confere o Modelo do RCA).
- `gerar-handover` — passagem de conhecimento.
- `validar-ambiente` — validar/reproduzir no ambiente com prints (senha so na maquina).
- `base-solvace` — Base Solvace (engenharia reversa + Knowledge Center), termos do Multilingual.
- `engenharia-reversa` — gera/atualiza a engenharia reversa por modulo.
- `aws-deploy` — esteiras da AWS por ambiente (aba AWS).
- `prmake-timeline` — registra na Timeline.

## Acoes inteligentes (catalogo da Governanca)
PR, RCA, resumo nao tecnico, resumo do pedido, Situacao atual, textos da discussion, texto da analise, passagem de
conhecimento, "gerar de novo" dos Textos gerados, especialistas (caso, gestao, PRMake), Pergunte, analise de bug/US,
execucao dos itens, validacao em ambiente, leitura da promocao, aprovacao no Teams, instrucoes do provedor. Cada uma tem
pontos de configuracao: `setting:<plugin>:<chave>`, `section:<skill>:<arquivo>:<titulo>`, `orientation:<titulo>`,
`tool:<chave>`, `kind:<tipo>` e `ref:` (so leitura). `prmake_gov_actions` lista com o estado de cada ponto.

## Regras fixas (nenhum ajuste muda)
- Nunca mesclar nem aprovar PR (merge e humano).
- Toda gravacao pelo PRMake (MCP/scripts das skills); nada direto no GitHub/DevOps; banco e AWS so leitura.
- Senhas so na maquina da pessoa (nunca no PRMake nem na conversa).
- Pedido roda na maquina de quem pediu.
- Plano sem versoes: ajuste no plano atual; outra entrega = item novo.

## Features (historico, para explicar "desde quando")
- 0023/0024 skills pelo PRMake e plano de execucao · 0030 configuracao das skills · 0033/0038 Base Solvace
- 0039/0041 executor + MCP primeiro · 0047 modelos por fase · 0052–0056/0066/0097 engenharia reversa
- 0074 promocao em lote · 0075 analise legivel · 0076 evidencias · 0078 assistente e textos gerados
- 0080/0081/0090/0096 especialista do caso (guardiao) · 0085 itens de trabalho/Bancada · 0086 configuracoes por secao
- 0089 resumo do pedido · 0091 entregas · 0092/0093 validar/reproduzir no ambiente · 0094 relatado · 0095 tela ao vivo
- 0098 governanca · 0099 Mesa de gestao · 0100 aba AWS · 0101 padroes · 0102 Pergunte pelo executor · 0103 agendamento
- 0104 rascunhos de historias · 0105 SLA · 0106 licoes e review de PR · 0107 escolhas clicaveis
- 0108 GitHub em tres caminhos · 0109 Meus acessos · 0110 instalacao em um comando · 0111 IA da tela pelo executor
- 0112 Skills e acoes inteligentes na Governanca + Especialista do PRMake
- 0113 fluxos conhecidos · 0114 recorrencia · 0118 Sentry · 0119/0120 tradutor · 0121 VPN · 0122 grupos do Teams e mensagens por sub-tarefa
